using System.Globalization;
using System.Numerics;
using System.Text;
using Alchemist.UI;
using Cast.NET;
using Cast.NET.Nodes;

namespace AlchemyStars.Engine;

public sealed record ShieldObbBox(string Bone, Vector3 Center, Quaternion Quat, Vector3 Half);

public sealed record ShieldSeqMeta(string Name, float Seconds, int Frames, bool Loop, float GroundSpeed, string HandBone);

public sealed record ShieldHandToJoint(string Bone, Matrix4x4 Rot, IReadOnlyList<Vector3> Positions, IReadOnlyList<Quaternion> Quats);

public sealed record ShieldRetargetResult(
    IReadOnlyList<string> QcPaths,
    string TppDataLuaPath,
    int ViewSeqCount,
    int BodySeqCount,
    Vector3 UnfoldedMin,
    Vector3 UnfoldedMax,
    Vector3 FoldedMin,
    Vector3 FoldedMax);

/// <summary>
/// Pure-C# IW7 retractable shield pipeline for Garry's Mod:
/// - 1P viewmodel (c_hands compatible via ValveBipedBones.qci, merged IW7 viewhands + shield skeleton, baked hand/shield tracks)
/// - 3P worldmodel (articulating fold/unfold/open sequences, tight convex box collision hull, per-bone OBB boxes)
/// - 3P wOS DynaBase Male (tpp_m.mdl) & Female (tpp_f.mdl) with absolute IW7 3P rotations, planted-foot stride speeds,
///   per-frame hand_to_joint (supporting R_Hand and L_Hand carrier switches), upper-body _ub weightlists, and spine4 back mount.
/// </summary>
public static class ShieldRetargeter
{
    private const float CmToInch = 1f / 2.54f;
    private const float TwoPi = MathF.PI * 2f;
    private const string ShieldRootRename = "j_shield_gun";

    // Maps CoD (+X forward, +Y left, +Z up) -> Source SMD (+X left, -Y forward, +Z up) via -90° around Z.
    private static readonly Quaternion RotCodToSmd = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2f);

    // Dummy identity root/spine curves inside IW7 vm_shields_*_rhand gesture overlays that must NOT clobber viewhands bind pose.
    private static readonly HashSet<string> ViewGestureSkipBones = new(StringComparer.OrdinalIgnoreCase)
    {
        "tag_sync", "tag_view", "tag_ads", "tag_torso",
        "j_mainroot", "j_spinelower", "j_spineupper", "j_spine4",
        "tag_cambone",
    };

    // Unused lower-body / decorative viewhands bones pruned from 1P viewmodel to stay safely under Source's 128-bone limit.
    private static readonly HashSet<string> PrunedViewBones = new(StringComparer.OrdinalIgnoreCase)
    {
        "tag_ik_foot_loc_le", "tag_ik_foot_loc_ri", "tag_player", "tag_playerhelmet",
        "tag_stowed_thigh", "tag_knife_attach2", "tag_accessory_left", "tag_accessory_right",
        "tag_weapon", "tag_weapon_right", "tag_weapon_left", "j_gun",
        "j_hip_le", "j_hip_ri", "j_hiptwist_le", "j_hiptwist_ri",
        "j_knee_le", "j_knee_ri", "j_ankle_le", "j_ankle_ri", "j_ball_le", "j_ball_ri",
        "j_hipholster_le", "j_hipholster_ri",
        "j_metaindex_le_1", "j_metamid_le_1", "j_metaring_le_1", "j_metapinky_le_1",
        "j_metaindex_ri_1", "j_metamid_ri_1", "j_metaring_ri_1", "j_metapinky_ri_1",
        "j_index_le_4", "j_mid_le_4", "j_ring_le_4", "j_pinky_le_4", "j_thumb_le_4",
        "j_index_ri_4", "j_mid_ri_4", "j_ring_ri_4", "j_pinky_ri_4", "j_thumb_ri_4",
        "j_index_le_end", "j_mid_le_end", "j_ring_le_end", "j_pinky_le_end", "j_thumb_le_end",
        "j_index_ri_end", "j_mid_ri_end", "j_ring_ri_end", "j_pinky_ri_end", "j_thumb_ri_end",
        "j_head", "j_head_end", "j_neck", "j_brow_le", "j_brow_ri", "j_jaw",
        "j_eyeball_le", "j_eyeball_ri", "j_cheek_le", "j_cheek_ri", "j_lip_top", "j_lip_bot",
        "j_shouldertwist_le", "j_shouldertwist_ri",
        "j_wristfronttwist1_le", "j_wristfronttwist1_ri", "j_wristbacktwist1_le", "j_wristbacktwist1_ri",
        "j_elbow_le_bulge", "j_elbow_ri_bulge", "j_shield_ri",
        "tag_reflector_arm_le", "tag_reflector_arm_ri",
        "j_helmet", "j_eyelid_top_le", "j_eyelid_bot_le", "j_eyelid_top_ri", "j_eyelid_bot_ri",
        "j_proc_shoulder_le", "j_proc_shoulder_ri",
        "j_shoulder_piston_le", "j_shoulder_piston_ri", "j_head_piston_le", "j_head_piston_ri",
    };

    private static readonly HashSet<string> SkippedViewMaterials = new(StringComparer.OrdinalIgnoreCase)
    {
        "stencil_outline",
    };

    private sealed class FloatTrack(float[] frames, float[] values, string mode)
    {
        public float[] Frames { get; } = frames;
        public float[] Values { get; } = values;
        public string Mode { get; } = mode;

        public float Sample(float frame)
        {
            if (Frames.Length == 0) return 0f;
            if (frame <= Frames[0]) return Values[0];
            var last = Frames.Length - 1;
            if (frame >= Frames[last]) return Values[last];
            var idx = Array.BinarySearch(Frames, frame);
            if (idx >= 0) return Values[idx];
            var hi = ~idx;
            var lo = hi - 1;
            var t = (frame - Frames[lo]) / MathF.Max(1e-6f, Frames[hi] - Frames[lo]);
            return Values[lo] + (Values[hi] - Values[lo]) * t;
        }
    }

    private sealed class QuatTrack(float[] frames, Quaternion[] values, string mode)
    {
        public float[] Frames { get; } = frames;
        public Quaternion[] Values { get; } = values;
        public string Mode { get; } = mode;

        public Quaternion Sample(float frame)
        {
            if (Frames.Length == 0) return Quaternion.Identity;
            if (frame <= Frames[0]) return Values[0];
            var last = Frames.Length - 1;
            if (frame >= Frames[last]) return Values[last];
            var idx = Array.BinarySearch(Frames, frame);
            if (idx >= 0) return Values[idx];
            var hi = ~idx;
            var lo = hi - 1;
            var t = (frame - Frames[lo]) / MathF.Max(1e-6f, Frames[hi] - Frames[lo]);
            return Quaternion.Slerp(Values[lo], Values[hi], t);
        }
    }

    private sealed class ParsedAnim
    {
        public float Framerate { get; init; } = 30f;
        public int FirstFrame { get; init; }
        public int LastFrame { get; init; }
        public Dictionary<string, FloatTrack> Tx { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, FloatTrack> Ty { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, FloatTrack> Tz { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, QuatTrack> Rq { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class BoneEntry(string name, int parent, Vector3 localPos, Quaternion localRot)
    {
        public string Name { get; } = name;
        public int Parent { get; set; } = parent;
        public Vector3 LocalPos { get; set; } = localPos;
        public Quaternion LocalRot { get; set; } = localRot;
    }

    private sealed class CastModelData(List<BoneEntry> bones, ModelNode model)
    {
        public List<BoneEntry> Bones { get; } = bones;
        public ModelNode Model { get; } = model;
        public Dictionary<string, int> NameToIndex { get; } = BuildIndex(bones);

        private static Dictionary<string, int> BuildIndex(List<BoneEntry> list)
        {
            var dict = new Dictionary<string, int>(list.Count, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < list.Count; i++) dict[list[i].Name] = i;
            return dict;
        }

        public (Vector3[] Wp, Quaternion[] Wr) ComputeWorld(Vector3[] lp, Quaternion[] lr)
        {
            var n = Bones.Count;
            var wp = new Vector3[n];
            var wr = new Quaternion[n];
            var done = new bool[n];

            void Eval(int idx)
            {
                if (done[idx]) return;
                var p = Bones[idx].Parent;
                if (p < 0 || p >= n)
                {
                    wp[idx] = lp[idx];
                    wr[idx] = lr[idx];
                }
                else
                {
                    Eval(p);
                    wp[idx] = wp[p] + Vector3.Transform(lp[idx], wr[p]);
                    wr[idx] = Quaternion.Normalize(wr[p] * lr[idx]);
                }
                done[idx] = true;
            }

            for (var i = 0; i < n; i++) Eval(i);
            return (wp, wr);
        }
    }

    private readonly record struct BoneMapEntry(
        string TargetBone,
        string SourceBone,
        string? TargetChild,
        string? SourceChild,
        Vector3 HintSrc,
        Vector3 HintTgt);

    public static ShieldRetargetResult BuildAll(Iw7ShieldPackRequest req, Action<string>? log = null)
    {
        Directory.CreateDirectory(req.WorkDir);
        var qcPaths = new List<string>();

        var viewQc = BuildViewModel(req, log);
        qcPaths.Add(viewQc.QcPath);

        var world = BuildWorldModel(req, log);
        qcPaths.Add(world.QcPath);

        var bodyRig = LoadCastModel(req.BodyCastPath);
        var maleSkel = TauntSkeleton.LoadFromMdl(req.MaleValveBipedMdlPath);
        var femaleSkel = TauntSkeleton.LoadFromMdl(req.FemaleValveBipedMdlPath);

        var male = BuildTppLibrary(req, bodyRig, maleSkel, "m", "iw7_bc_ref_m", "tpp_m", log);
        qcPaths.Add(male.QcPath);

        var female = BuildTppLibrary(req, bodyRig, femaleSkel, "f", "iw7_bc_ref_f", "tpp_f", log);
        qcPaths.Add(female.QcPath);

        var tppDataPath = Path.Combine(req.AddonOutputDir, "lua", req.ShieldId, "tpp_data.lua");
        Directory.CreateDirectory(Path.GetDirectoryName(tppDataPath)!);
        WriteTppDataLua(
            tppDataPath,
            world,
            male.HandToJoint,
            female.HandToJoint,
            male.BackOffsetSpine4,
            female.BackOffsetSpine4,
            male.Sequences);

        log?.Invoke($"[ShieldRetargeter] Built 1P ({viewQc.SeqCount} seq), WM (3 seq, {world.Boxes.Count} OBB), 3P M/F ({male.Sequences.Count} seq).");
        return new ShieldRetargetResult(
            qcPaths,
            tppDataPath,
            viewQc.SeqCount,
            male.Sequences.Count,
            world.UnfoldedMin,
            world.UnfoldedMax,
            world.FoldedMin,
            world.FoldedMax);
    }

    // =========================================================================
    // 1P ViewModel (IW7 viewhands + retractable shield, ValveBiped c_hands)
    // =========================================================================

    private static (string QcPath, int SeqCount) BuildViewModel(Iw7ShieldPackRequest req, Action<string>? log)
    {
        var vhFull = LoadCastModel(req.ViewHandsCastPath);
        var shFull = LoadCastModel(req.ViewShieldCastPath);
        var vmDir = Path.Combine(req.WorkDir, "vm");
        var animsDir = Path.Combine(vmDir, "anims");
        Directory.CreateDirectory(animsDir);

        // Compute rest-pose bone lists keeping only bones needed for arms/fingers/camera/shield mount.
        var vhKeep = ComputeViewKeepSet(vhFull, req.MountBone1p);
        var mergedBones = new List<BoneEntry>();
        var vhMap = new Dictionary<int, int>();
        var shMap = new Dictionary<int, int>();

        // Export ValveBipedBones.qci names so we ensure every parent bone referenced by $definebone exists!
        var valveBipedQci = LoadEmbeddedValveBipedQci();
        foreach (var line in valveBipedQci.Split('\n'))
        {
            var m = System.Text.RegularExpressions.Regex.Match(line, "\\$definebone\\s+\"[^\"]+\"\\s+\"([^\"]+)\"");
            if (m.Success)
            {
                var pName = m.Groups[1].Value;
                if (vhFull.NameToIndex.TryGetValue(pName, out var pIdx))
                    MarkAncestors(vhFull.Bones, pIdx, vhKeep);
            }
        }

        for (var i = 0; i < vhFull.Bones.Count; i++)
        {
            if (!vhKeep.Contains(i)) continue;
            var b = vhFull.Bones[i];
            var newParent = b.Parent >= 0 && vhMap.TryGetValue(b.Parent, out var mp) ? mp : -1;
            vhMap[i] = mergedBones.Count;
            mergedBones.Add(new BoneEntry(b.Name, newParent, b.LocalPos, b.LocalRot));
        }

        var mountIdxInFull = vhFull.NameToIndex.TryGetValue(req.MountBone1p, out var mi)
            ? mi
            : throw new InvalidDataException($"Mount bone '{req.MountBone1p}' not found in viewhands.");
        var mountIdxMerged = vhMap[mountIdxInFull];

        // Add shield bones under mount bone (renaming j_gun -> j_shield_gun to avoid collision with viewhands' right-hand j_gun).
        var shRootName = shFull.Bones[0].Name.Equals("tag_origin", StringComparison.OrdinalIgnoreCase) && shFull.Bones.Count > 1
            ? shFull.Bones[1].Name
            : shFull.Bones[0].Name;
        var shStart = shFull.Bones[0].Name.Equals("tag_origin", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        for (var i = shStart; i < shFull.Bones.Count; i++)
        {
            var b = shFull.Bones[i];
            var outName = b.Name.Equals("j_gun", StringComparison.OrdinalIgnoreCase) ? ShieldRootRename : b.Name;
            var parentMerged = i == shStart
                ? mountIdxMerged
                : (b.Parent >= shStart && shMap.TryGetValue(b.Parent, out var sp) ? sp : mountIdxMerged);
            var localPos = i == shStart ? Vector3.Zero : b.LocalPos;
            var localRot = i == shStart ? Quaternion.Identity : b.LocalRot;
            shMap[i] = mergedBones.Count;
            mergedBones.Add(new BoneEntry(outName, parentMerged, localPos, localRot));
        }

        log?.Invoke($"[1P VM] Merged bones: {mergedBones.Count} (viewhands kept={vhMap.Count}, shield={shMap.Count}), mount={req.MountBone1p}");

        // Compute world bind transforms of merged skeleton (in CoD cm) for transforming shield mesh vertices.
        var (vhBindWp, vhBindWr) = vhFull.ComputeWorld(
            vhFull.Bones.Select(b => b.LocalPos).ToArray(),
            vhFull.Bones.Select(b => b.LocalRot).ToArray());
        var mountWp = vhBindWp[mountIdxInFull];
        var mountWr = vhBindWr[mountIdxInFull];

        // Write reference mesh SMD in Source SMD space (inches, rotated -90° around Z).
        var refSmdPath = Path.Combine(vmDir, "v_mesh.smd");
        WriteViewMeshSmd(refSmdPath, mergedBones, shFull, shStart, shMap, mountWp, mountWr);

        // In QC $origin X Y Z -90, Source translates by -origin in the pre-rotated space (matching Cw25Pipeline.cs).
        var viewOriginInches = vhFull.NameToIndex.TryGetValue("tag_view", out var tvIdx2)
            ? vhBindWp[tvIdx2] * CmToInch
            : Vector3.Zero;

        // Bake every 1P sequence (combining viewhands *_ges + *_rhand + shield *_shield).
        var seqLines = new StringBuilder();
        var shIdleAnim = LoadAnim(req.ViewSequences[0].ShieldCastPath);

        foreach (var spec in req.ViewSequences)
        {
            var handsAnim = LoadAnim(spec.HandsCastPath);
            var rhandAnim = !string.IsNullOrWhiteSpace(spec.RightHandCastPath) && File.Exists(spec.RightHandCastPath)
                ? LoadAnim(spec.RightHandCastPath)
                : null;
            var shieldAnim = File.Exists(spec.ShieldCastPath) ? LoadAnim(spec.ShieldCastPath) : shIdleAnim;

            var maxFrame = Math.Max(handsAnim.LastFrame, Math.Max(rhandAnim?.LastFrame ?? 0, shieldAnim.LastFrame));
            var startF = spec.StartFrame ?? 0;
            var endF = spec.EndFrame ?? maxFrame;
            if (endF < startF) endF = startF;

            var frameCount = endF - startF + 1;
            var frames = new List<(Vector3 Pos, Quaternion Rot)[]>(frameCount);

            var vhLp = new Vector3[vhFull.Bones.Count];
            var vhLr = new Quaternion[vhFull.Bones.Count];
            var shLp = new Vector3[shFull.Bones.Count];
            var shLr = new Quaternion[shFull.Bones.Count];

            // Track shield bounds relative to tag_view for sanity logging.
            var minS = new Vector3(float.PositiveInfinity);
            var maxS = new Vector3(float.NegativeInfinity);

            for (var f = startF; f <= endF; f++)
            {
                ResetPose(vhFull, vhLp, vhLr);
                ApplyAnimOverlay(vhFull, handsAnim, Math.Min(f, handsAnim.LastFrame), forceAbsRot: false, ViewGestureSkipBones, vhLp, vhLr);
                if (rhandAnim is not null)
                    ApplyAnimOverlay(vhFull, rhandAnim, Math.Min(f, rhandAnim.LastFrame), forceAbsRot: false, ViewGestureSkipBones, vhLp, vhLr);

                ResetPose(shFull, shLp, shLr);
                ApplyAnimOverlay(shFull, shieldAnim, Math.Min(f, shieldAnim.LastFrame), forceAbsRot: false, null, shLp, shLr);

                var frameOut = new (Vector3 Pos, Quaternion Rot)[mergedBones.Count];
                for (var i = 0; i < vhFull.Bones.Count; i++)
                {
                    if (!vhMap.TryGetValue(i, out var dst)) continue;
                    var p = vhLp[i] * CmToInch;
                    var r = vhLr[i];
                    frameOut[dst] = (p, r);
                }

                for (var i = shStart; i < shFull.Bones.Count; i++)
                {
                    if (!shMap.TryGetValue(i, out var dst)) continue;
                    var p = (i == shStart ? Vector3.Zero : shLp[i]) * CmToInch;
                    var r = i == shStart ? Quaternion.Identity : shLr[i];
                    frameOut[dst] = (p, r);
                }

                frames.Add(frameOut);

                if (f == startF || f == endF || f == (startF + endF) / 2)
                {
                    var (vwp, vwr) = vhFull.ComputeWorld(vhLp, vhLr);
                    var (swp, _) = shFull.ComputeWorld(shLp, shLr);
                    var tv = vhFull.NameToIndex.TryGetValue("tag_view", out var tvi) ? vwp[tvi] : Vector3.Zero;
                    var mp = vwp[mountIdxInFull];
                    var mr = vwr[mountIdxInFull];
                    foreach (var probe in new[] { "j_shield1", "j_shield_bottom", "j_shield_topleft", "j_shield_topright" })
                    {
                        if (!shFull.NameToIndex.TryGetValue(probe, out var pi)) continue;
                        var pWorld = mp + Vector3.Transform(swp[pi], mr) - tv;
                        minS = Vector3.Min(minS, pWorld);
                        maxS = Vector3.Max(maxS, pWorld);
                    }
                }
            }

            var smdFile = $"anims/{spec.Name}.smd";
            WriteMergedSmd(Path.Combine(vmDir, smdFile), mergedBones, frames);
            var loopStr = spec.Loop ? " loop" : " snap";
            seqLines.AppendLine(string.Create(CultureInfo.InvariantCulture, $"$sequence \"{spec.Name}\" \"{smdFile}\" fps {handsAnim.Framerate:0.##}{loopStr}"));
            log?.Invoke($"[1P seq] {spec.Name,-12} frames={frameCount,2} shieldRelViewCm=({minS.X:F1}..{maxS.X:F1}, {minS.Y:F1}..{maxS.Y:F1}, {minS.Z:F1}..{maxS.Z:F1})");
        }

        // Emit bones.qci (full merged skeleton locked with $definebone) and bones_chands.qci (ValveBiped c_hands + $bonemerge).
        var bonesQciSb = new StringBuilder();
        foreach (var b in mergedBones)
        {
            var p = b.LocalPos * CmToInch + (b.Parent < 0 ? -viewOriginInches : Vector3.Zero);
            var e = SmdAnimationExporter.ToEulerXyz(b.LocalRot) * (180f / MathF.PI);
            var parentName = b.Parent >= 0 ? mergedBones[b.Parent].Name : "";
            bonesQciSb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"$definebone \"{b.Name}\" \"{parentName}\" {p.X:0.######} {p.Y:0.######} {p.Z:0.######} {e.Y:0.######} {e.Z:0.######} {e.X:0.######} 0 0 0 0 0 0"));
        }
        var bonesQciPath = Path.Combine(vmDir, "bones.qci");
        File.WriteAllText(bonesQciPath, bonesQciSb.ToString(), new UTF8Encoding(false));

        var chandsBmSb = new StringBuilder();
        foreach (var rawLine in valveBipedQci.Split('\n'))
        {
            var trimmed = rawLine.Trim();
            if (!trimmed.StartsWith("$definebone \"", StringComparison.Ordinal)) continue;
            var endQ = trimmed.IndexOf('"', 13);
            if (endQ > 13)
                chandsBmSb.AppendLine($"$bonemerge \"{trimmed[13..endQ]}\"");
        }
        var chandsQciPath = Path.Combine(vmDir, "bones_chands.qci");
        File.WriteAllText(chandsQciPath, valveBipedQci.TrimEnd() + "\n\n" + chandsBmSb.ToString(), new UTF8Encoding(false));

        var qcPath = Path.Combine(vmDir, "v_iw7_bullcharge.qc");
        var qc = new StringBuilder();
        qc.AppendLine($"$modelname \"{req.ModelFolder}/v_{req.ShieldId}.mdl\"");
        qc.AppendLine(string.Create(CultureInfo.InvariantCulture, $"$origin {viewOriginInches.X:0.######} {viewOriginInches.Y:0.######} {viewOriginInches.Z:0.######} -90"));
        qc.AppendLine("$bodygroup \"shield\" {");
        qc.AppendLine("    studio \"v_mesh.smd\"");
        qc.AppendLine("}");
        qc.AppendLine("$include \"bones.qci\"");
        qc.AppendLine("$include \"bones_chands.qci\"");
        qc.AppendLine("$surfaceprop \"weapon\"");
        qc.AppendLine("$contents \"solid\"");
        qc.AppendLine("$illumposition 0 0 0");
        qc.AppendLine("$mostlyopaque");
        qc.AppendLine($"$cdmaterials \"models/{req.ModelFolder}/\"");
        qc.AppendLine();
        if (vhMap.ContainsKey(vhFull.NameToIndex.GetValueOrDefault("tag_camera", -1)))
            qc.AppendLine("$attachment \"attach_camera\" \"tag_camera\" 0 0 0");
        qc.AppendLine();
        qc.AppendLine("// Keep active bones uncollapsed for c_hands and attachments");
        foreach (var b in mergedBones)
        {
            if (b.Name.StartsWith("ValveBiped.", StringComparison.OrdinalIgnoreCase)
                || b.Name.Equals("j_shield_le", StringComparison.OrdinalIgnoreCase)
                || b.Name.Equals("tag_camera", StringComparison.OrdinalIgnoreCase)
                || b.Name.Equals("tag_flicker", StringComparison.OrdinalIgnoreCase)
                || b.Name.Equals("tag_screen_fast", StringComparison.OrdinalIgnoreCase))
            {
                qc.AppendLine($"$bonemerge \"{b.Name}\"");
            }
        }
        qc.AppendLine();
        qc.Append(seqLines);

        File.WriteAllText(qcPath, qc.ToString(), new UTF8Encoding(false));
        return (qcPath, req.ViewSequences.Count);
    }

    private static HashSet<int> ComputeViewKeepSet(CastModelData vh, string mountBone)
    {
        var keep = new HashSet<int>();
        for (var i = 0; i < vh.Bones.Count; i++)
        {
            var n = vh.Bones[i].Name;
            if (PrunedViewBones.Contains(n)) continue;
            // Only keep tag_view, tag_ads, tag_torso, j_mainroot, spine, clavicles, arms, fingers, tag_camera, mountBone.
            var isCore = n.Equals(mountBone, StringComparison.OrdinalIgnoreCase)
                || n.Equals("tag_origin", StringComparison.OrdinalIgnoreCase)
                || n.Equals("tag_view", StringComparison.OrdinalIgnoreCase)
                || n.Equals("tag_ads", StringComparison.OrdinalIgnoreCase)
                || n.Equals("tag_torso", StringComparison.OrdinalIgnoreCase)
                || n.Equals("tag_cambone", StringComparison.OrdinalIgnoreCase)
                || n.Equals("tag_camera", StringComparison.OrdinalIgnoreCase)
                || n.Equals("j_mainroot", StringComparison.OrdinalIgnoreCase)
                || n.Equals("j_spinelower", StringComparison.OrdinalIgnoreCase)
                || n.Equals("j_spineupper", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("j_clavicle_", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("j_shoulder_", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("j_elbow_", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("j_wrist_", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("j_thumb_", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("j_index_", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("j_mid_", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("j_ring_", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("j_pinky_", StringComparison.OrdinalIgnoreCase);
            if (isCore) MarkAncestors(vh.Bones, i, keep);
        }
        return keep;
    }

    private static void MarkAncestors(List<BoneEntry> bones, int idx, HashSet<int> keep)
    {
        var cur = idx;
        while (cur >= 0 && keep.Add(cur))
            cur = bones[cur].Parent;
    }

    private static void WriteViewMeshSmd(
        string outputPath,
        List<BoneEntry> mergedBones,
        CastModelData shFull,
        int shStart,
        Dictionary<int, int> shMap,
        Vector3 mountWp,
        Quaternion mountWr)
    {
        // Build reference frame in unrotated CoD inches (QC $origin ... -90 rotates into Source space).
        var refFrame = new (Vector3 Pos, Quaternion Rot)[mergedBones.Count];
        for (var i = 0; i < mergedBones.Count; i++)
        {
            var p = mergedBones[i].LocalPos * CmToInch;
            var r = mergedBones[i].LocalRot;
            refFrame[i] = (p, r);
        }

        using var writer = new StreamWriter(outputPath, false, new UTF8Encoding(false)) { NewLine = "\n" };
        WriteSmdHeader(writer, mergedBones, [refFrame]);
        writer.WriteLine("triangles");

        var fallbackBone = shMap.TryGetValue(shStart, out var fb) ? fb : 0;
        foreach (var mesh in shFull.Model.Meshes)
        {
            var matName = string.IsNullOrWhiteSpace(mesh.Material?.Name) ? "material" : mesh.Material.Name!;
            if (SkippedViewMaterials.Contains(matName)) continue;

            var positions = mesh.VertexPositionBuffer.Values;
            var normals = mesh.VertexNormalBuffer?.Values;
            var uv = (mesh.GetUVLayer(0) as CastArrayProperty<Vector2>)?.Values;
            var indices = ReadIntBuffer(mesh.FaceBuffer);
            var weightBones = mesh.VertexWeightBoneBuffer is { } wb ? ReadIntBuffer(wb) : [];
            var weightVals = mesh.VertexWeightValueBuffer?.Values;

            for (var t = 0; t + 2 < indices.Length; t += 3)
            {
                writer.WriteLine(matName);
                var p0 = positions[indices[t]];
                var p1 = positions[indices[t + 1]];
                var p2 = positions[indices[t + 2]];
                var fn = Vector3.Cross(p1 - p0, p2 - p0);
                fn = fn.LengthSquared() > 1e-12f ? Vector3.Normalize(fn) : Vector3.UnitX;

                for (var c = 0; c < 3; c++)
                {
                    var v = indices[t + c];
                    var posCod = mountWp + Vector3.Transform(positions[v], mountWr);
                    var nrmCod = Vector3.Transform(normals is not null ? normals[v] : fn, mountWr);
                    if (nrmCod.LengthSquared() > 1e-12f) nrmCod = Vector3.Normalize(nrmCod);

                    var posSmd = posCod * CmToInch;
                    var nrmSmd = nrmCod;
                    var tex = uv is not null ? new Vector2(uv[v].X, 1f - uv[v].Y) : Vector2.Zero;

                    var links = new Dictionary<int, float>();
                    for (var inf = 0; inf < mesh.MaximumWeightInfluence; inf++)
                    {
                        var wi = v * mesh.MaximumWeightInfluence + inf;
                        if (weightVals is null || wi >= weightVals.Count || weightVals[wi] <= 0f) continue;
                        var srcBone = weightBones[wi];
                        var dstBone = shMap.TryGetValue(srcBone, out var mapped) ? mapped : fallbackBone;
                        links[dstBone] = links.GetValueOrDefault(dstBone) + weightVals[wi];
                    }
                    if (links.Count == 0) links[fallbackBone] = 1f;
                    var total = links.Values.Sum();
                    var primary = links.MaxBy(kv => kv.Value).Key;

                    writer.Write(string.Create(
                        CultureInfo.InvariantCulture,
                        $"  {primary} {posSmd.X:0.######} {posSmd.Y:0.######} {posSmd.Z:0.######} {nrmSmd.X:0.######} {nrmSmd.Y:0.######} {nrmSmd.Z:0.######} {tex.X:0.######} {tex.Y:0.######} {links.Count}"));
                    foreach (var (bIdx, w) in links)
                        writer.Write(string.Create(CultureInfo.InvariantCulture, $" {bIdx} {w / total:0.######}"));
                    writer.WriteLine();
                }
            }
        }

        writer.WriteLine("end");
    }

    // =========================================================================
    // 3P WorldModel (weapon_retract_shield_wm + fold/unfold/open + OBB boxes)
    // =========================================================================

    private sealed record WorldModelBuildResult(
        string QcPath,
        List<string> BoneNames,
        Dictionary<string, int> Parents,
        Dictionary<string, Matrix4x4> RestLocals,
        Dictionary<string, Matrix4x4> HoldLocals,
        List<Dictionary<string, Matrix4x4>> UnfoldFrames,
        List<ShieldObbBox> Boxes,
        Vector3 FoldedMin,
        Vector3 FoldedMax,
        Vector3 UnfoldedMin,
        Vector3 UnfoldedMax);

    private static WorldModelBuildResult BuildWorldModel(Iw7ShieldPackRequest req, Action<string>? log)
    {
        var wm = LoadCastModel(req.WorldShieldCastPath);
        var wmDir = Path.Combine(req.WorkDir, "wm");
        var animsDir = Path.Combine(wmDir, "anims");
        Directory.CreateDirectory(animsDir);

        // Keep root tag_origin at identity (0,0,0,I); rotate direct children by RotCodToSmd so compiled MDL matches tpp_data.lua 1:1.
        var refSmd = Path.Combine(wmDir, "w_mesh.smd");
        var refFrame = wm.Bones.Select((b, i) =>
        {
            if (b.Parent < 0)
                return (Vector3.Zero, Quaternion.Identity);
            var p = b.LocalPos * CmToInch;
            var r = b.LocalRot;
            if (b.Parent == 0)
            {
                p = Vector3.Transform(p, RotCodToSmd);
                r = Quaternion.Normalize(RotCodToSmd * r);
            }
            return (p, r);
        }).ToArray();

        using (var writer = new StreamWriter(refSmd, false, new UTF8Encoding(false)) { NewLine = "\n" })
        {
            WriteSmdHeader(writer, wm.Bones, [refFrame]);
            writer.WriteLine("triangles");
            foreach (var mesh in wm.Model.Meshes)
            {
                var matName = string.IsNullOrWhiteSpace(mesh.Material?.Name) ? "material" : mesh.Material.Name!;
                var positions = mesh.VertexPositionBuffer.Values;
                var normals = mesh.VertexNormalBuffer?.Values;
                var uv = (mesh.GetUVLayer(0) as CastArrayProperty<Vector2>)?.Values;
                var indices = ReadIntBuffer(mesh.FaceBuffer);
                var wBones = mesh.VertexWeightBoneBuffer is { } wb ? ReadIntBuffer(wb) : [];
                var wVals = mesh.VertexWeightValueBuffer?.Values;

                for (var t = 0; t + 2 < indices.Length; t += 3)
                {
                    writer.WriteLine(matName);
                    var p0 = positions[indices[t]];
                    var p1 = positions[indices[t + 1]];
                    var p2 = positions[indices[t + 2]];
                    var fn = Vector3.Cross(p1 - p0, p2 - p0);
                    fn = fn.LengthSquared() > 1e-12f ? Vector3.Normalize(fn) : Vector3.UnitY;
                    for (var c = 0; c < 3; c++)
                    {
                        var v = indices[t + c];
                        var ps = Vector3.Transform(positions[v] * CmToInch, RotCodToSmd);
                        var ns = Vector3.Transform(Vector3.Normalize(normals is not null && normals[v].LengthSquared() > 1e-12f ? normals[v] : fn), RotCodToSmd);
                        var tx = uv is not null ? new Vector2(uv[v].X, 1f - uv[v].Y) : Vector2.Zero;
                        var links = new Dictionary<int, float>();
                        for (var inf = 0; inf < mesh.MaximumWeightInfluence; inf++)
                        {
                            var wi = v * mesh.MaximumWeightInfluence + inf;
                            if (wVals is null || wi >= wVals.Count || wVals[wi] <= 0f) continue;
                            links[Math.Clamp(wBones[wi], 0, wm.Bones.Count - 1)] = links.GetValueOrDefault(Math.Clamp(wBones[wi], 0, wm.Bones.Count - 1)) + wVals[wi];
                        }
                        if (links.Count == 0) links[0] = 1f;
                        var sum = links.Values.Sum();
                        var primary = links.MaxBy(kv => kv.Value).Key;
                        writer.Write(string.Create(CultureInfo.InvariantCulture,
                            $"  {primary} {ps.X:0.######} {ps.Y:0.######} {ps.Z:0.######} {ns.X:0.######} {ns.Y:0.######} {ns.Z:0.######} {tx.X:0.######} {tx.Y:0.######} {links.Count}"));
                        foreach (var (bi, bw) in links)
                            writer.Write(string.Create(CultureInfo.InvariantCulture, $" {bi} {bw / sum:0.######}"));
                        writer.WriteLine();
                    }
                }
            }
            writer.WriteLine("end");
        }

        // Compute tight per-bone OBB boxes directly from mesh vertices in bone local space (clamped >= 2.0 HU half-thickness).
        var (wmBindWp, wmBindWr) = wm.ComputeWorld(
            wm.Bones.Select(b => b.LocalPos).ToArray(),
            wm.Bones.Select(b => b.LocalRot).ToArray());

        var perBoneMin = new Vector3[wm.Bones.Count];
        var perBoneMax = new Vector3[wm.Bones.Count];
        var perBoneHas = new bool[wm.Bones.Count];
        for (var i = 0; i < wm.Bones.Count; i++)
        {
            perBoneMin[i] = new Vector3(float.PositiveInfinity);
            perBoneMax[i] = new Vector3(float.NegativeInfinity);
        }

        var unfoldedMin = new Vector3(float.PositiveInfinity);
        var unfoldedMax = new Vector3(float.NegativeInfinity);

        foreach (var mesh in wm.Model.Meshes)
        {
            var positions = mesh.VertexPositionBuffer.Values;
            var wBones = mesh.VertexWeightBoneBuffer is { } wb ? ReadIntBuffer(wb) : [];
            var wVals = mesh.VertexWeightValueBuffer?.Values;
            for (var v = 0; v < positions.Count; v++)
            {
                var pSmd = Vector3.Transform(positions[v] * CmToInch, RotCodToSmd);
                unfoldedMin = Vector3.Min(unfoldedMin, pSmd);
                unfoldedMax = Vector3.Max(unfoldedMax, pSmd);

                var bestB = 0;
                var bestW = -1f;
                for (var inf = 0; inf < mesh.MaximumWeightInfluence; inf++)
                {
                    var wi = v * mesh.MaximumWeightInfluence + inf;
                    if (wVals is null || wi >= wVals.Count) continue;
                    if (wVals[wi] > bestW) { bestW = wVals[wi]; bestB = Math.Clamp(wBones[wi], 0, wm.Bones.Count - 1); }
                }

                // Express vertex in bone's SMD local frame (tag_origin is identity-rooted).
                Vector3 bwSmdP;
                Quaternion bwSmdR;
                if (bestB == 0)
                {
                    bwSmdP = Vector3.Zero;
                    bwSmdR = Quaternion.Identity;
                }
                else
                {
                    bwSmdP = Vector3.Transform(wmBindWp[bestB] * CmToInch, RotCodToSmd);
                    bwSmdR = Quaternion.Normalize(RotCodToSmd * wmBindWr[bestB]);
                }
                var localV = Vector3.Transform(pSmd - bwSmdP, Quaternion.Conjugate(bwSmdR));
                perBoneMin[bestB] = Vector3.Min(perBoneMin[bestB], localV);
                perBoneMax[bestB] = Vector3.Max(perBoneMax[bestB], localV);
                perBoneHas[bestB] = true;
            }
        }

        var boxes = new List<ShieldObbBox>();
        for (var i = 0; i < wm.Bones.Count; i++)
        {
            if (!perBoneHas[i]) continue;
            var lo = perBoneMin[i];
            var hi = perBoneMax[i];
            var center = (lo + hi) * 0.5f;
            var half = (hi - lo) * 0.5f;
            if (half.X < 0.5f && half.Y < 0.5f && half.Z < 0.5f) continue;
            // Enforce minimum 2.0 HU half-thickness on the thinnest axis to prevent fast projectile tunneling.
            if (half.X <= half.Y && half.X <= half.Z) half.X = MathF.Max(half.X, 2.0f);
            else if (half.Y <= half.X && half.Y <= half.Z) half.Y = MathF.Max(half.Y, 2.0f);
            else half.Z = MathF.Max(half.Z, 2.0f);
            boxes.Add(new ShieldObbBox(wm.Bones[i].Name, center, Quaternion.Identity, half));
        }

        // Write simple convex box collision SMD for dropped worldmodel.
        var phySmd = Path.Combine(wmDir, "w_phy.smd");
        WriteBoxPhySmd(phySmd, unfoldedMin, unfoldedMax);

        // Build fold/unfold/open animation sequences for retracting plates (matching vm_shields_up_shield timing: 23 frames).
        var unfoldCount = 23;
        var unfoldAnim = File.Exists(req.UnfoldAnimCastPath) ? LoadAnim(req.UnfoldAnimCastPath) : null;
        if (unfoldAnim is not null) unfoldCount = Math.Clamp(unfoldAnim.LastFrame + 1, 15, 31);

        var openFrame = refFrame.ToArray();
        var unfoldSmdFrames = new List<(Vector3 Pos, Quaternion Rot)[]>(unfoldCount);
        var unfoldLocalMats = new List<Dictionary<string, Matrix4x4>>(unfoldCount);

        for (var f = 0; f < unfoldCount; f++)
        {
            // Smoothstep unfold factor: 0 = compactly folded behind center plate, 1 = fully deployed open shield.
            var rawT = unfoldCount > 1 ? (float)f / (unfoldCount - 1) : 1f;
            var ease = rawT * rawT * (3f - 2f * rawT);
            var frame = new (Vector3 Pos, Quaternion Rot)[wm.Bones.Count];
            var matDict = new Dictionary<string, Matrix4x4>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < wm.Bones.Count; i++)
            {
                var bn = wm.Bones[i].Name;
                Vector3 lp;
                Quaternion lr;

                if (wm.Bones[i].Parent < 0)
                {
                    lp = Vector3.Zero;
                    lr = Quaternion.Identity;
                }
                else
                {
                    lp = wm.Bones[i].LocalPos * CmToInch;
                    lr = wm.Bones[i].LocalRot;

                    // Retract lower plate upward and top wings slightly inward when folded (CoD space before RotCodToSmd).
                    if (bn.Equals("j_shield_bottom", StringComparison.OrdinalIgnoreCase))
                        lp = new Vector3(lp.X, lp.Y, lp.Z * (0.55f + 0.45f * ease));
                    else if (bn.Equals("j_shield_topleft", StringComparison.OrdinalIgnoreCase))
                        lp = new Vector3(lp.X * (0.65f + 0.35f * ease), lp.Y, lp.Z * (0.75f + 0.25f * ease));
                    else if (bn.Equals("j_shield_topright", StringComparison.OrdinalIgnoreCase))
                        lp = new Vector3(lp.X * (0.65f + 0.35f * ease), lp.Y, lp.Z * (0.75f + 0.25f * ease));

                    if (wm.Bones[i].Parent == 0)
                    {
                        lp = Vector3.Transform(lp, RotCodToSmd);
                        lr = Quaternion.Normalize(RotCodToSmd * lr);
                    }
                }

                frame[i] = (lp, lr);
                matDict[bn] = Matrix4x4.CreateFromQuaternion(lr) with { M41 = lp.X, M42 = lp.Y, M43 = lp.Z };
            }

            unfoldSmdFrames.Add(frame);
            unfoldLocalMats.Add(matDict);
        }

        WriteMergedSmd(Path.Combine(animsDir, "open.smd"), wm.Bones, [openFrame]);
        WriteMergedSmd(Path.Combine(animsDir, "folded.smd"), wm.Bones, [unfoldSmdFrames[0]]);
        WriteMergedSmd(Path.Combine(animsDir, "unfold.smd"), wm.Bones, unfoldSmdFrames);

        // Compute folded bounds estimate
        var foldedMin = new Vector3(unfoldedMin.X, unfoldedMin.Y * 0.55f, unfoldedMin.Z * 0.45f);
        var foldedMax = new Vector3(unfoldedMax.X, unfoldedMax.Y * 0.55f, unfoldedMax.Z * 0.65f);

        var parents = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var parentNames = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var restLocals = unfoldLocalMats[0];
        var holdLocals = unfoldLocalMats[^1];
        var bNames = wm.Bones.Select(b => b.Name).ToList();
        for (var i = 0; i < wm.Bones.Count; i++)
            parentNames[wm.Bones[i].Name] = wm.Bones[i].Parent;

        var qcPath = Path.Combine(wmDir, "w_iw7_bullcharge.qc");
        var qc = new StringBuilder();
        qc.AppendLine($"$modelname \"{req.ModelFolder}/w_{req.ShieldId}.mdl\"");
        qc.AppendLine("$origin 0 0 0 -90");
        qc.AppendLine("$bodygroup \"shield\" {");
        qc.AppendLine("    studio \"w_mesh.smd\"");
        qc.AppendLine("}");
        qc.AppendLine("$surfaceprop \"metal\"");
        qc.AppendLine("$contents \"solid\"");
        qc.AppendLine("$illumposition 0 0 0");
        qc.AppendLine("$mostlyopaque");
        qc.AppendLine($"$cdmaterials \"models/{req.ModelFolder}/\"");
        for (var i = 0; i < wm.Bones.Count; i++)
        {
            var b = wm.Bones[i];
            var (p, r) = refFrame[i];
            var e = SmdAnimationExporter.ToEulerXyz(r) * (180f / MathF.PI);
            var parentName = b.Parent >= 0 ? wm.Bones[b.Parent].Name : "";
            qc.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"$definebone \"{b.Name}\" \"{parentName}\" {p.X:0.######} {p.Y:0.######} {p.Z:0.######} {e.Y:0.######} {e.Z:0.######} {e.X:0.######} 0 0 0 0 0 0"));
        }
        qc.AppendLine("$collisionmodel \"w_phy.smd\" {");
        qc.AppendLine("    $mass 22.0");
        qc.AppendLine("}");
        qc.AppendLine("$sequence \"open\" \"anims/open.smd\" fps 30");
        qc.AppendLine("$sequence \"folded\" \"anims/folded.smd\" fps 30");
        qc.AppendLine("$sequence \"unfold\" \"anims/unfold.smd\" fps 30");
        File.WriteAllText(qcPath, qc.ToString(), new UTF8Encoding(false));

        log?.Invoke($"[WM] Built {boxes.Count} OBB boxes, unfolded size={unfoldedMax - unfoldedMin:F1} HU");
        return new WorldModelBuildResult(qcPath, bNames, parentNames, restLocals, holdLocals, unfoldLocalMats, boxes, foldedMin, foldedMax, unfoldedMin, unfoldedMax);
    }

    private static void WriteBoxPhySmd(string path, Vector3 lo, Vector3 hi)
    {
        var c = new[]
        {
            new Vector3(lo.X, lo.Y, lo.Z), new Vector3(hi.X, lo.Y, lo.Z),
            new Vector3(hi.X, hi.Y, lo.Z), new Vector3(lo.X, hi.Y, lo.Z),
            new Vector3(lo.X, lo.Y, hi.Z), new Vector3(hi.X, lo.Y, hi.Z),
            new Vector3(hi.X, hi.Y, hi.Z), new Vector3(lo.X, hi.Y, hi.Z),
        };
        int[][] tris =
        [
            [0, 2, 1], [0, 3, 2], [4, 5, 6], [4, 6, 7],
            [0, 1, 5], [0, 5, 4], [2, 3, 7], [2, 7, 6],
            [0, 4, 7], [0, 7, 3], [1, 2, 6], [1, 6, 5],
        ];
        using var w = new StreamWriter(path, false, new UTF8Encoding(false)) { NewLine = "\n" };
        w.WriteLine("version 1\nnodes\n  0 \"static_prop\" -1\nend\nskeleton\n  time 0\n    0 0 0 0 0 0 0\nend\ntriangles");
        foreach (var tri in tris)
        {
            w.WriteLine("phy");
            var n = Vector3.Normalize(Vector3.Cross(c[tri[1]] - c[tri[0]], c[tri[2]] - c[tri[0]]));
            foreach (var vi in tri)
            {
                var p = c[vi];
                w.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  0 {p.X:0.######} {p.Y:0.######} {p.Z:0.######} {n.X:0.######} {n.Y:0.######} {n.Z:0.######} 0 0"));
            }
        }
        w.WriteLine("end");
    }

    // =========================================================================
    // 3P wOS DynaBase Male & Female Retargeting (mp_shield_*, abs_rot = true!)
    // =========================================================================

    private sealed record TppLibraryResult(
        string QcPath,
        Dictionary<string, ShieldHandToJoint> HandToJoint,
        Matrix4x4 BackOffsetSpine4,
        List<ShieldSeqMeta> Sequences);

    private static TppLibraryResult BuildTppLibrary(
        Iw7ShieldPackRequest req,
        CastModelData bodyRig,
        TauntSkeleton tgtSkel,
        string libTag,
        string refSeqName,
        string mdlStem,
        Action<string>? log)
    {
        var tppDir = Path.Combine(req.WorkDir, $"tpp_{libTag}");
        Directory.CreateDirectory(tppDir);

        // Compute rest world transforms of IW7 3P body in SMD space.
        var (srcRestWp, srcRestWr) = bodyRig.ComputeWorld(
            bodyRig.Bones.Select(b => b.LocalPos).ToArray(),
            bodyRig.Bones.Select(b => b.LocalRot).ToArray());

        var srcSmdPos = new Dictionary<string, Vector3>(bodyRig.Bones.Count, StringComparer.OrdinalIgnoreCase);
        var srcSmdRot = new Dictionary<string, Quaternion>(bodyRig.Bones.Count, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < bodyRig.Bones.Count; i++)
        {
            srcSmdPos[bodyRig.Bones[i].Name] = Vector3.Transform(srcRestWp[i] * CmToInch, RotCodToSmd);
            srcSmdRot[bodyRig.Bones[i].Name] = Quaternion.Normalize(RotCodToSmd * srcRestWr[i]);
        }

        var tgtPos = new Dictionary<string, Vector3>(tgtSkel.Nodes.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var n in tgtSkel.Nodes) tgtPos[n.Name] = tgtSkel.WorldPos[n.Index];

        var mapping = BuildBodyMapping(srcSmdPos, tgtPos);
        var offsets = ComputeBoneOffsets(bodyRig, srcSmdPos, srcSmdRot, tgtSkel, mapping);

        var pelvisIdx = tgtSkel.NameToIndex["ValveBiped.Bip01_Pelvis"];
        var spine4Idx = tgtSkel.NameToIndex["ValveBiped.Bip01_Spine4"];
        var rHandIdx = tgtSkel.NameToIndex["ValveBiped.Bip01_R_Hand"];
        var lHandIdx = tgtSkel.NameToIndex["ValveBiped.Bip01_L_Hand"];
        var srcPelvisZ = srcSmdPos["j_mainroot"].Z;
        var tgtPelvisZ = tgtSkel.WorldPos[pelvisIdx].Z;
        var heightScale = srcPelvisZ > 1f ? tgtPelvisZ / srcPelvisZ : 1f;

        // Write hidden 1-frame library identifier sequence SMD (so TPP.Lib(ply) identifies male vs female).
        var bindFrame = tgtSkel.Nodes.Select(n => (tgtSkel.LocalPos[n.Index], tgtSkel.LocalRot[n.Index])).ToArray();
        tgtSkel.WriteSmd(Path.Combine(tppDir, $"{refSeqName}.smd"), [bindFrame]);

        // Precompute back_offset_spine4 so folded shield sits vertically behind ValveBiped.Bip01_Spine4 facing backward.
        // In Source SMD model space, character forward = -Y, left = +X, up = +Z; WM front face = +X in SMD (after RotCodToSmd * +Y_cod).
        // So rotating WM by +90° around Z turns its front face (+X_smd) toward +Y_smd (directly backward away from player!).
        var backWorldRot = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f);
        var backWorldPos = tgtSkel.WorldPos[spine4Idx] + new Vector3(0f, libTag == "m" ? 8.5f : 7.5f, -5.0f);
        var spine4InvRot = Quaternion.Conjugate(tgtSkel.WorldRot[spine4Idx]);
        var backRelPos = Vector3.Transform(backWorldPos - tgtSkel.WorldPos[spine4Idx], spine4InvRot);
        var backRelRot = Quaternion.Normalize(spine4InvRot * backWorldRot);
        var backOffsetSpine4 = Matrix4x4.CreateFromQuaternion(backRelRot) with { M41 = backRelPos.X, M42 = backRelPos.Y, M43 = backRelPos.Z };

        // Rotations aligning weapon_retract_shield_wm (+Y_cod front) onto CoD tag_weapon_right (+X_cod front) vs tag_weapon_left (+Y_cod front).
        var wmFixRight = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2f);
        var wmFixLeft = Quaternion.Identity;

        var handToJoint = new Dictionary<string, ShieldHandToJoint>(StringComparer.OrdinalIgnoreCase);
        var seqMetas = new List<ShieldSeqMeta>();
        var qcSeqs = new StringBuilder();
        qcSeqs.AppendLine($"$sequence \"{refSeqName}\" \"{refSeqName}.smd\" fps 30 hidden");

        var srcLp = new Vector3[bodyRig.Bones.Count];
        var srcLr = new Quaternion[bodyRig.Bones.Count];

        foreach (var spec in req.BodySequences)
        {
            if (!File.Exists(spec.CastAnimPath))
            {
                log?.Invoke($"[3P {libTag}] SKIP missing: {spec.Name} ({spec.CastAnimPath})");
                continue;
            }

            var anim = LoadAnim(spec.CastAnimPath);
            var startF = spec.SingleFrame ? Math.Clamp(spec.FrameIndex, anim.FirstFrame, anim.LastFrame) : anim.FirstFrame;
            var endF = spec.SingleFrame ? startF : anim.LastFrame;
            var frameCount = Math.Max(1, endF - startF + 1);
            var frames = new List<(Vector3 Pos, Quaternion Rot)[]>(frameCount);

            var carrierBoneName = spec.UseLeftHand ? "ValveBiped.Bip01_L_Hand" : "ValveBiped.Bip01_R_Hand";
            var carrierTgtIdx = spec.UseLeftHand ? lHandIdx : rHandIdx;
            var carrierSrcName = spec.UseLeftHand ? "tag_weapon_left" : "tag_weapon_right";
            var carrierSrcIdx = bodyRig.NameToIndex[carrierSrcName];
            var wmFix = spec.UseLeftHand ? wmFixLeft : wmFixRight;

            var h2jPosList = new List<Vector3>(frameCount);
            var h2jQuatList = new List<Quaternion>(frameCount);
            Vector3? anchorXY = null;
            var plantedSpeeds = new List<float>();
            Vector3 prevBallL = Vector3.Zero, prevBallR = Vector3.Zero;
            var hasPrevBall = false;
            var ballLIdx = bodyRig.NameToIndex.GetValueOrDefault("j_ball_le", -1);
            var ballRIdx = bodyRig.NameToIndex.GetValueOrDefault("j_ball_ri", -1);

            for (var f = startF; f <= endF; f++)
            {
                ResetPose(bodyRig, srcLp, srcLr);
                // Critical verified IW7 3P rule: ALL rotation curves are absolute parent-local quaternions!
                ApplyAnimOverlay(bodyRig, anim, f, forceAbsRot: true, null, srcLp, srcLr);
                var (wp, wr) = bodyRig.ComputeWorld(srcLp, srcLr);

                // Measure planted foot slide speed in HU/s.
                if (spec.MeasureStrideSpeed && ballLIdx >= 0 && ballRIdx >= 0)
                {
                    var bl = wp[ballLIdx];
                    var br = wp[ballRIdx];
                    if (hasPrevBall)
                    {
                        var d = bl.Z < br.Z ? bl - prevBallL : br - prevBallR;
                        plantedSpeeds.Add(MathF.Sqrt(d.X * d.X + d.Y * d.Y) * anim.Framerate * CmToInch);
                    }
                    prevBallL = bl;
                    prevBallR = br;
                    hasPrevBall = true;
                }

                var desiredRot = new Dictionary<int, Quaternion>();
                var desiredPos = new Dictionary<int, Vector3>();

                foreach (var (tIdx, (sIdx, rOff)) in offsets)
                {
                    var rSmd = Quaternion.Normalize(RotCodToSmd * wr[sIdx]);
                    desiredRot[tIdx] = Quaternion.Normalize(rSmd * rOff);
                    if (tIdx == pelvisIdx)
                    {
                        var pSmd = Vector3.Transform(wp[sIdx] * CmToInch, RotCodToSmd) * heightScale;
                        if (anchorXY is null) anchorXY = pSmd;
                        // Strip any horizontal root drift while preserving natural vertical bob & lateral sway.
                        desiredPos[tIdx] = new Vector3(pSmd.X - anchorXY.Value.X, pSmd.Y - anchorXY.Value.Y, pSmd.Z);
                    }
                }

                ApplyWristTwist(tgtSkel, desiredRot);
                var localPose = SolveFrameLocalPose(tgtSkel, desiredRot, desiredPos, out var solvedWp, out var solvedWr);
                frames.Add(localPose);

                // Compute hand_to_joint matrix directly from solved carrier hand bone to IW7 shield joint in SMD space!
                var jointCodP = wp[carrierSrcIdx];
                var jointCodR = Quaternion.Normalize(wr[carrierSrcIdx] * wmFix);
                var jointSmdP = Vector3.Transform(jointCodP * CmToInch, RotCodToSmd) * heightScale;
                if (anchorXY is not null)
                    jointSmdP = new Vector3(jointSmdP.X - anchorXY.Value.X, jointSmdP.Y - anchorXY.Value.Y, jointSmdP.Z);
                var jointSmdR = Quaternion.Normalize(RotCodToSmd * jointCodR * Quaternion.Conjugate(RotCodToSmd));

                var handWp = solvedWp[carrierTgtIdx];
                var handWrInv = Quaternion.Conjugate(solvedWr[carrierTgtIdx]);
                var relP = Vector3.Transform(jointSmdP - handWp, handWrInv);
                var relR = Quaternion.Normalize(handWrInv * jointSmdR);
                h2jPosList.Add(relP);
                h2jQuatList.Add(relR);
            }

            var groundSpeed = 0f;
            if (plantedSpeeds.Count > 0)
            {
                plantedSpeeds.Sort();
                groundSpeed = plantedSpeeds[plantedSpeeds.Count / 2];
            }

            var seconds = frameCount <= 1 ? 1f / anim.Framerate : (frameCount - 1) / anim.Framerate;
            tgtSkel.WriteSmd(Path.Combine(tppDir, $"{spec.Name}.smd"), frames);

            var loopFlag = spec.Loop ? " loop" : "";
            qcSeqs.AppendLine(string.Create(CultureInfo.InvariantCulture, $"$sequence \"{spec.Name}\" \"{spec.Name}.smd\" fps {anim.Framerate:0.##}{loopFlag}"));
            if (spec.UpperBodyCopy)
                qcSeqs.AppendLine(string.Create(CultureInfo.InvariantCulture, $"$sequence \"{spec.Name}_ub\" \"{spec.Name}.smd\" fps {anim.Framerate:0.##} weightlist \"upperbody\""));

            var baseRotMat = Matrix4x4.CreateFromQuaternion(h2jQuatList[0]);
            handToJoint[spec.Name] = new ShieldHandToJoint(carrierBoneName, baseRotMat, h2jPosList, h2jQuatList);
            seqMetas.Add(new ShieldSeqMeta(spec.Name, seconds, frameCount, spec.Loop, groundSpeed, carrierBoneName));
            if (libTag == "m")
                log?.Invoke($"[3P m] {spec.Name,-22} f={frameCount,3} dur={seconds:F2}s spd={groundSpeed,5:F1} hand={carrierBoneName}");
        }

        // Write QC with wOS upperbody weightlist.
        var qcPath = Path.Combine(tppDir, $"{mdlStem}.qc");
        var qc = new StringBuilder();
        qc.AppendLine($"$modelname \"{req.ModelFolder}/{mdlStem}.mdl\"");
        qc.AppendLine("$cdmaterials \"\"");
        qc.AppendLine();
        foreach (var n in tgtSkel.Nodes)
            qc.AppendLine($"$bonemerge \"{n.Name}\"");
        qc.AppendLine();
        qc.AppendLine("$weightlist \"upperbody\" {");
        qc.AppendLine("    \"ValveBiped.Bip01_Pelvis\" 0.0");
        qc.AppendLine("    \"ValveBiped.Bip01_Spine\" 1.0");
        qc.AppendLine("    \"ValveBiped.Bip01_L_Thigh\" 0.0");
        qc.AppendLine("    \"ValveBiped.Bip01_R_Thigh\" 0.0");
        qc.AppendLine("}");
        qc.AppendLine();
        qc.Append(qcSeqs);
        File.WriteAllText(qcPath, qc.ToString(), new UTF8Encoding(false));

        return new TppLibraryResult(qcPath, handToJoint, backOffsetSpine4, seqMetas);
    }

    private static List<BoneMapEntry> BuildBodyMapping(Dictionary<string, Vector3> srcPos, Dictionary<string, Vector3> tgtPos)
    {
        var hipSideSrc = Vector3.Normalize(srcPos["j_hip_le"] - srcPos["j_hip_ri"]);
        var hipSideTgt = Vector3.Normalize(tgtPos["ValveBiped.Bip01_L_Thigh"] - tgtPos["ValveBiped.Bip01_R_Thigh"]);
        var up = Vector3.UnitZ;

        var list = new List<BoneMapEntry>
        {
            new("ValveBiped.Bip01_Pelvis", "j_mainroot", null, null, hipSideSrc, hipSideTgt),
            new("ValveBiped.Bip01_Spine", "j_spinelower", null, null, hipSideSrc, hipSideTgt),
            new("ValveBiped.Bip01_Spine1", "j_spineupper", null, null, hipSideSrc, hipSideTgt),
            new("ValveBiped.Bip01_Spine2", "j_spineupper", null, null, hipSideSrc, hipSideTgt),
            new("ValveBiped.Bip01_Spine4", "j_spine4", null, null, hipSideSrc, hipSideTgt),
            new("ValveBiped.Bip01_Neck1", "j_neck", null, null, hipSideSrc, hipSideTgt),
            new("ValveBiped.Bip01_Head1", "j_head", null, null, hipSideSrc, hipSideTgt),
            new("ValveBiped.Bip01_L_Thigh", "j_hip_le", "ValveBiped.Bip01_L_Calf", "j_knee_le", hipSideSrc, hipSideTgt),
            new("ValveBiped.Bip01_L_Calf", "j_knee_le", "ValveBiped.Bip01_L_Foot", "j_ankle_le", hipSideSrc, hipSideTgt),
            new("ValveBiped.Bip01_L_Foot", "j_ankle_le", "ValveBiped.Bip01_L_Toe0", "j_ball_le", up, up),
            new("ValveBiped.Bip01_L_Toe0", "j_ball_le", null, null, up, up),
            new("ValveBiped.Bip01_R_Thigh", "j_hip_ri", "ValveBiped.Bip01_R_Calf", "j_knee_ri", hipSideSrc, hipSideTgt),
            new("ValveBiped.Bip01_R_Calf", "j_knee_ri", "ValveBiped.Bip01_R_Foot", "j_ankle_ri", hipSideSrc, hipSideTgt),
            new("ValveBiped.Bip01_R_Foot", "j_ankle_ri", "ValveBiped.Bip01_R_Toe0", "j_ball_ri", up, up),
            new("ValveBiped.Bip01_R_Toe0", "j_ball_ri", null, null, up, up),
        };
        list.AddRange(BuildArmMapping(srcPos, tgtPos, "L"));
        list.AddRange(BuildArmMapping(srcPos, tgtPos, "R"));
        return list;
    }

    private static List<BoneMapEntry> BuildArmMapping(Dictionary<string, Vector3> srcPos, Dictionary<string, Vector3> tgtPos, string side)
    {
        var cs = side == "L" ? "le" : "ri";
        var up = Vector3.UnitZ;
        var hasPalmSrc = srcPos.ContainsKey($"j_wrist_{cs}") && srcPos.ContainsKey($"j_index_{cs}_1")
            && srcPos.ContainsKey($"j_mid_{cs}_1") && srcPos.ContainsKey($"j_pinky_{cs}_1");
        var hasPalmTgt = tgtPos.ContainsKey($"ValveBiped.Bip01_{side}_Hand") && tgtPos.ContainsKey($"ValveBiped.Bip01_{side}_Finger1")
            && tgtPos.ContainsKey($"ValveBiped.Bip01_{side}_Finger2") && tgtPos.ContainsKey($"ValveBiped.Bip01_{side}_Finger4");

        var palmSrc = hasPalmSrc ? ComputePalmNormal(srcPos, $"j_wrist_{cs}", $"j_index_{cs}_1", $"j_mid_{cs}_1", $"j_pinky_{cs}_1") : up;
        var palmTgt = hasPalmTgt ? ComputePalmNormal(tgtPos, $"ValveBiped.Bip01_{side}_Hand", $"ValveBiped.Bip01_{side}_Finger1", $"ValveBiped.Bip01_{side}_Finger2", $"ValveBiped.Bip01_{side}_Finger4") : up;

        return
        [
            new($"ValveBiped.Bip01_{side}_Clavicle", $"j_clavicle_{cs}", $"ValveBiped.Bip01_{side}_UpperArm", $"j_shoulder_{cs}", up, up),
            new($"ValveBiped.Bip01_{side}_UpperArm", $"j_shoulder_{cs}", $"ValveBiped.Bip01_{side}_Forearm", $"j_elbow_{cs}", up, up),
            new($"ValveBiped.Bip01_{side}_Forearm", $"j_elbow_{cs}", $"ValveBiped.Bip01_{side}_Hand", $"j_wrist_{cs}", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{side}_Hand", $"j_wrist_{cs}", $"ValveBiped.Bip01_{side}_Finger2", $"j_mid_{cs}_1", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{side}_Finger0", $"j_thumb_{cs}_1", $"ValveBiped.Bip01_{side}_Finger01", $"j_thumb_{cs}_2", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{side}_Finger01", $"j_thumb_{cs}_2", $"ValveBiped.Bip01_{side}_Finger02", $"j_thumb_{cs}_3", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{side}_Finger02", $"j_thumb_{cs}_3", null, null, palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{side}_Finger1", $"j_index_{cs}_1", $"ValveBiped.Bip01_{side}_Finger11", $"j_index_{cs}_2", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{side}_Finger11", $"j_index_{cs}_2", $"ValveBiped.Bip01_{side}_Finger12", $"j_index_{cs}_3", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{side}_Finger12", $"j_index_{cs}_3", null, null, palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{side}_Finger2", $"j_mid_{cs}_1", $"ValveBiped.Bip01_{side}_Finger21", $"j_mid_{cs}_2", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{side}_Finger21", $"j_mid_{cs}_2", $"ValveBiped.Bip01_{side}_Finger22", $"j_mid_{cs}_3", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{side}_Finger22", $"j_mid_{cs}_3", null, null, palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{side}_Finger3", $"j_ring_{cs}_1", $"ValveBiped.Bip01_{side}_Finger31", $"j_ring_{cs}_2", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{side}_Finger31", $"j_ring_{cs}_2", $"ValveBiped.Bip01_{side}_Finger32", $"j_ring_{cs}_3", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{side}_Finger32", $"j_ring_{cs}_3", null, null, palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{side}_Finger4", $"j_pinky_{cs}_1", $"ValveBiped.Bip01_{side}_Finger41", $"j_pinky_{cs}_2", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{side}_Finger41", $"j_pinky_{cs}_2", $"ValveBiped.Bip01_{side}_Finger42", $"j_pinky_{cs}_3", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{side}_Finger42", $"j_pinky_{cs}_3", null, null, palmSrc, palmTgt),
        ];
    }

    private static Dictionary<int, (int SrcIdx, Quaternion Offset)> ComputeBoneOffsets(
        CastModelData bodyRig,
        Dictionary<string, Vector3> srcPos,
        Dictionary<string, Quaternion> srcRot,
        TauntSkeleton tgtSkel,
        List<BoneMapEntry> mapping)
    {
        var res = new Dictionary<int, (int, Quaternion)>();
        var alignCache = new Dictionary<int, Quaternion>();
        foreach (var e in mapping)
        {
            if (!tgtSkel.NameToIndex.TryGetValue(e.TargetBone, out var tIdx)) continue;
            if (!bodyRig.NameToIndex.TryGetValue(e.SourceBone, out var sIdx)) continue;
            if (!srcRot.TryGetValue(e.SourceBone, out var rSrcRest)) continue;

            var rTgtRest = tgtSkel.WorldRot[tIdx];
            Quaternion? align = null;
            if (e.TargetChild is not null && e.SourceChild is not null
                && tgtSkel.NameToIndex.TryGetValue(e.TargetChild, out var tcIdx)
                && srcPos.TryGetValue(e.SourceChild, out var scPos)
                && srcPos.TryGetValue(e.SourceBone, out var sPos))
            {
                var vt = tgtSkel.WorldPos[tcIdx] - tgtSkel.WorldPos[tIdx];
                var vs = scPos - sPos;
                if (vt.LengthSquared() > 1e-8f && vs.LengthSquared() > 1e-8f)
                    align = Quaternion.Normalize(OrthoFrame(vs, e.HintSrc) * Quaternion.Conjugate(OrthoFrame(vt, e.HintTgt)));
            }
            if (align is null)
            {
                var p = tgtSkel.Nodes[tIdx].ParentIndex;
                if (p >= 0 && alignCache.TryGetValue(p, out var pa)) align = pa;
            }
            var finalAlign = align ?? Quaternion.Identity;
            alignCache[tIdx] = finalAlign;
            res[tIdx] = (sIdx, Quaternion.Normalize(Quaternion.Conjugate(rSrcRest) * finalAlign * rTgtRest));
        }
        return res;
    }

    private static Quaternion OrthoFrame(Vector3 primary, Vector3 hint)
    {
        var x = Vector3.Normalize(primary);
        var h = Vector3.Normalize(hint);
        if (MathF.Abs(Vector3.Dot(x, h)) > 0.98f)
            h = MathF.Abs(x.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX;
        var z = Vector3.Normalize(Vector3.Cross(x, h));
        var y = Vector3.Normalize(Vector3.Cross(z, x));
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
            x.X, x.Y, x.Z, 0f, y.X, y.Y, y.Z, 0f, z.X, z.Y, z.Z, 0f, 0f, 0f, 0f, 1f)));
    }

    private static Vector3 ComputePalmNormal(Dictionary<string, Vector3> p, string hand, string idx1, string mid1, string pnk1) =>
        Vector3.Normalize(Vector3.Cross(Vector3.Normalize(p[mid1] - p[hand]), Vector3.Normalize(p[idx1] - p[pnk1])));

    private static void ApplyWristTwist(TauntSkeleton tgtSkel, Dictionary<int, Quaternion> desiredRot)
    {
        foreach (var side in new[] { "L", "R" })
        {
            if (!tgtSkel.NameToIndex.TryGetValue($"ValveBiped.Bip01_{side}_Forearm", out var faIdx)) continue;
            if (!tgtSkel.NameToIndex.TryGetValue($"ValveBiped.Bip01_{side}_Hand", out var haIdx)) continue;
            if (!desiredRot.TryGetValue(faIdx, out var qFa) || !desiredRot.TryGetValue(haIdx, out var qHa)) continue;

            var restFa = tgtSkel.WorldRot[faIdx];
            var restHa = tgtSkel.WorldRot[haIdx];
            var qHaAligned = Quaternion.Normalize(qHa * Quaternion.Normalize(Quaternion.Conjugate(restHa) * restFa));
            if (Quaternion.Dot(qFa, qHaAligned) < 0f) qHaAligned = -qHaAligned;

            foreach (var (helper, factor) in new[] { ($"ValveBiped.Bip01_{side}_Ulna", 0.5f), ($"ValveBiped.Bip01_{side}_Wrist", 0.75f) })
            {
                if (!tgtSkel.NameToIndex.TryGetValue(helper, out var hIdx)) continue;
                var hOff = Quaternion.Normalize(Quaternion.Conjugate(restFa) * tgtSkel.WorldRot[hIdx]);
                desiredRot[hIdx] = Quaternion.Normalize(Quaternion.Slerp(qFa, qHaAligned, factor) * hOff);
            }
        }
    }

    private static (Vector3 Pos, Quaternion Rot)[] SolveFrameLocalPose(
        TauntSkeleton tgtSkel,
        Dictionary<int, Quaternion> desiredRot,
        Dictionary<int, Vector3> desiredPos,
        out Vector3[] solvedWp,
        out Quaternion[] solvedWr)
    {
        var n = tgtSkel.Nodes.Count;
        solvedWp = new Vector3[n];
        solvedWr = new Quaternion[n];
        var outLocal = new (Vector3, Quaternion)[n];
        for (var i = 0; i < n; i++)
        {
            var p = tgtSkel.Nodes[i].ParentIndex;
            if (p < 0)
            {
                var wp = desiredPos.TryGetValue(i, out var dp) ? dp : tgtSkel.WorldPos[i];
                var wr = desiredRot.TryGetValue(i, out var dr) ? dr : tgtSkel.WorldRot[i];
                solvedWp[i] = wp;
                solvedWr[i] = wr;
                outLocal[i] = (wp, wr);
            }
            else
            {
                var pp = solvedWp[p];
                var pr = solvedWr[p];
                var prInv = Quaternion.Conjugate(pr);
                var lp = desiredPos.TryGetValue(i, out var dp) ? Vector3.Transform(dp - pp, prInv) : tgtSkel.LocalPos[i];
                var wp = desiredPos.TryGetValue(i, out var dp2) ? dp2 : pp + Vector3.Transform(lp, pr);
                var wr = desiredRot.TryGetValue(i, out var dr) ? dr : Quaternion.Normalize(pr * tgtSkel.LocalRot[i]);
                var lr = desiredRot.TryGetValue(i, out _) ? Quaternion.Normalize(prInv * wr) : tgtSkel.LocalRot[i];
                solvedWp[i] = wp;
                solvedWr[i] = wr;
                outLocal[i] = (lp, lr);
            }
        }
        return outLocal;
    }

    // =========================================================================
    // Lua Data Output (tpp_data.lua)
    // =========================================================================

    private static void WriteTppDataLua(
        string path,
        WorldModelBuildResult world,
        Dictionary<string, ShieldHandToJoint> h2jM,
        Dictionary<string, ShieldHandToJoint> h2jF,
        Matrix4x4 backM,
        Matrix4x4 backF,
        List<ShieldSeqMeta> seqs)
    {
        var sb = new StringBuilder();
        sb.AppendLine("-- GENERATED by AlchemyStars ShieldRetargeter. Do not edit by hand.");
        sb.AppendLine("return {");
        sb.AppendLine("    bones = { " + string.Join(", ", world.BoneNames.Select(b => $"\"{b}\"")) + " },");
        sb.AppendLine("    parents = {");
        foreach (var b in world.BoneNames)
        {
            var pi = world.Parents[b];
            if (pi >= 0) sb.AppendLine($"        {b} = \"{world.BoneNames[pi]}\",");
        }
        sb.AppendLine("    },");

        WriteMatrixTable(sb, "rest", world.RestLocals);
        WriteMatrixTable(sb, "hold", world.HoldLocals);
        sb.AppendLine("    unfold = {");
        foreach (var fr in world.UnfoldFrames)
        {
            sb.Append("        { ");
            foreach (var (bn, mat) in fr) sb.Append($"{bn} = {FormatMat4(mat)}, ");
            sb.AppendLine("},");
        }
        sb.AppendLine("    },");

        WriteHandToJointTable(sb, "hand_to_joint_m", h2jM);
        WriteHandToJointTable(sb, "hand_to_joint_f", h2jF);

        sb.AppendLine("    boxes = {");
        foreach (var bx in world.Boxes)
        {
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"        {{ bone = \"{bx.Bone}\", center = {{{bx.Center.X:0.#####},{bx.Center.Y:0.#####},{bx.Center.Z:0.#####}}}, quat = {{{bx.Quat.X:0.#####},{bx.Quat.Y:0.#####},{bx.Quat.Z:0.#####},{bx.Quat.W:0.#####}}}, half = {{{bx.Half.X:0.#####},{bx.Half.Y:0.#####},{bx.Half.Z:0.#####}}} }},"));
        }
        sb.AppendLine("    },");

        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"    folded_bounds = {{ lo = {{{world.FoldedMin.X:0.####},{world.FoldedMin.Y:0.####},{world.FoldedMin.Z:0.####}}}, hi = {{{world.FoldedMax.X:0.####},{world.FoldedMax.Y:0.####},{world.FoldedMax.Z:0.####}}} }},"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"    unfolded_bounds = {{ lo = {{{world.UnfoldedMin.X:0.####},{world.UnfoldedMin.Y:0.####},{world.UnfoldedMin.Z:0.####}}}, hi = {{{world.UnfoldedMax.X:0.####},{world.UnfoldedMax.Y:0.####},{world.UnfoldedMax.Z:0.####}}} }},"));
        sb.AppendLine("    back_bone = \"ValveBiped.Bip01_Spine4\",");
        sb.AppendLine($"    back_offset_spine4_m = {FormatMat4(backM)},");
        sb.AppendLine($"    back_offset_spine4_f = {FormatMat4(backF)},");

        sb.AppendLine("    sequences = {");
        foreach (var s in seqs)
        {
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"        {s.Name} = {{ seconds = {s.Seconds:0.#####}, frames = {s.Frames}, loop = {(s.Loop ? "true" : "false")}, ground_speed = {s.GroundSpeed:0.####}, bone = \"{s.HandBone}\" }},"));
        }
        sb.AppendLine("    },");
        sb.AppendLine("}");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    private static void WriteMatrixTable(StringBuilder sb, string key, Dictionary<string, Matrix4x4> map)
    {
        sb.AppendLine($"    {key} = {{");
        foreach (var (bn, mat) in map) sb.AppendLine($"        {bn} = {FormatMat4(mat)},");
        sb.AppendLine("    },");
    }

    private static void WriteHandToJointTable(StringBuilder sb, string key, Dictionary<string, ShieldHandToJoint> map)
    {
        sb.AppendLine($"    {key} = {{");
        foreach (var (seq, info) in map)
        {
            sb.Append($"        {seq} = {{ bone = \"{info.Bone}\", rot = {FormatMat4(info.Rot)}, pos = {{");
            sb.Append(string.Join(",", info.Positions.Select(p => string.Create(CultureInfo.InvariantCulture, $"{{{p.X:0.####},{p.Y:0.####},{p.Z:0.####}}}"))));
            sb.Append("}, quat = {");
            sb.Append(string.Join(",", info.Quats.Select(q => string.Create(CultureInfo.InvariantCulture, $"{{{q.X:0.#####},{q.Y:0.#####},{q.Z:0.#####},{q.W:0.#####}}}"))));
            sb.AppendLine("} },");
        }
        sb.AppendLine("    },");
    }

    // Source GMod Matrix() expects row-major basis rows with translation in column 4!
    private static string FormatMat4(Matrix4x4 m) => string.Create(CultureInfo.InvariantCulture,
        $"{{{{{m.M11:0.#####},{m.M21:0.#####},{m.M31:0.#####},{m.M41:0.#####}}},{{{m.M12:0.#####},{m.M22:0.#####},{m.M32:0.#####},{m.M42:0.#####}}},{{{m.M13:0.#####},{m.M23:0.#####},{m.M33:0.#####},{m.M43:0.#####}}},{{0,0,0,1}}}}");

    // =========================================================================
    // CAST & SMD Low-Level Helpers
    // =========================================================================

    private static CastModelData LoadCastModel(string path)
    {
        var cast = CastReader.Load(path);
        var model = cast.RootNodes.SelectMany(DescendantsAndSelf).OfType<ModelNode>().First();
        var rawBones = model.Skeleton?.Children?.OfType<BoneNode>().ToArray() ?? [];
        var list = rawBones.Select(b => new BoneEntry(b.Name ?? "bone", b.ParentIndex, b.LocalPosition, NormQ(b.LocalRotation))).ToList();
        return new CastModelData(list, model);
    }

    private static ParsedAnim LoadAnim(string path)
    {
        var cast = CastReader.Load(path);
        var anim = cast.RootNodes.SelectMany(DescendantsAndSelf).OfType<AnimationNode>().First();
        var fps = float.IsFinite(anim.Framerate) && anim.Framerate > 0 ? anim.Framerate : 30f;
        var minF = float.PositiveInfinity;
        var maxF = float.NegativeInfinity;
        var temp = new ParsedAnim { Framerate = fps };

        foreach (var cv in anim.EnumerateCurves())
        {
            var nm = cv.NodeName;
            var prop = cv.KeyPropertyName;
            if (string.IsNullOrEmpty(nm) || string.IsNullOrEmpty(prop)) continue;
            var frames = cv.EnumerateKeyFrames().ToArray();
            if (frames.Length == 0) continue;
            minF = MathF.Min(minF, frames[0]);
            maxF = MathF.Max(maxF, frames[^1]);
            var mode = (cv.Mode ?? "relative").ToLowerInvariant();

            if (prop is "tx" or "ty" or "tz" && cv.KeyValueBuffer is CastArrayProperty<float> fb)
            {
                var cnt = Math.Min(frames.Length, fb.Values.Count);
                if (cnt == 0) continue;
                var vals = new float[cnt];
                for (var i = 0; i < cnt; i++) vals[i] = fb.Values[i];
                var tr = new FloatTrack(cnt == frames.Length ? frames : frames[..cnt], vals, mode);
                if (prop == "tx") temp.Tx[nm] = tr;
                else if (prop == "ty") temp.Ty[nm] = tr;
                else temp.Tz[nm] = tr;
            }
            else if (prop == "rq" && cv.KeyValueBuffer is CastArrayProperty<Vector4> vb)
            {
                var cnt = Math.Min(frames.Length, vb.Values.Count);
                if (cnt == 0) continue;
                var qs = new Quaternion[cnt];
                for (var i = 0; i < cnt; i++)
                {
                    var v = vb.Values[i];
                    qs[i] = NormQ(new Quaternion(v.X, v.Y, v.Z, v.W));
                }
                temp.Rq[nm] = new QuatTrack(cnt == frames.Length ? frames : frames[..cnt], qs, mode);
            }
        }

        var first = float.IsFinite(minF) ? (int)MathF.Floor(minF) : 0;
        var last = float.IsFinite(maxF) ? (int)MathF.Ceiling(maxF) : 0;
        var res = new ParsedAnim { Framerate = fps, FirstFrame = first, LastFrame = Math.Max(first, last) };
        foreach (var kv in temp.Tx) res.Tx[kv.Key] = kv.Value;
        foreach (var kv in temp.Ty) res.Ty[kv.Key] = kv.Value;
        foreach (var kv in temp.Tz) res.Tz[kv.Key] = kv.Value;
        foreach (var kv in temp.Rq) res.Rq[kv.Key] = kv.Value;
        return res;
    }

    private static void ResetPose(CastModelData rig, Vector3[] lp, Quaternion[] lr)
    {
        for (var i = 0; i < rig.Bones.Count; i++)
        {
            lp[i] = rig.Bones[i].LocalPos;
            lr[i] = rig.Bones[i].LocalRot;
        }
    }

    private static void ApplyAnimOverlay(
        CastModelData rig,
        ParsedAnim anim,
        float frame,
        bool forceAbsRot,
        HashSet<string>? skip,
        Vector3[] lp,
        Quaternion[] lr)
    {
        for (var i = 0; i < rig.Bones.Count; i++)
        {
            var nm = rig.Bones[i].Name;
            if (skip is not null && skip.Contains(nm)) continue;

            if (anim.Tx.TryGetValue(nm, out var tx))
                lp[i].X = tx.Mode == "absolute" ? tx.Sample(frame) : rig.Bones[i].LocalPos.X + tx.Sample(frame);
            if (anim.Ty.TryGetValue(nm, out var ty))
                lp[i].Y = ty.Mode == "absolute" ? ty.Sample(frame) : rig.Bones[i].LocalPos.Y + ty.Sample(frame);
            if (anim.Tz.TryGetValue(nm, out var tz))
                lp[i].Z = tz.Mode == "absolute" ? tz.Sample(frame) : rig.Bones[i].LocalPos.Z + tz.Sample(frame);
            if (anim.Rq.TryGetValue(nm, out var rq))
            {
                var q = rq.Sample(frame);
                lr[i] = (forceAbsRot || rq.Mode == "absolute") ? q : Quaternion.Normalize(rig.Bones[i].LocalRot * q);
            }
        }
    }

    private static void WriteMergedSmd(string path, List<BoneEntry> bones, IReadOnlyList<(Vector3 Pos, Quaternion Rot)[]> frames)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false)) { NewLine = "\n" };
        WriteSmdHeader(writer, bones, frames);
    }

    private static void WriteSmdHeader(StreamWriter writer, List<BoneEntry> bones, IReadOnlyList<(Vector3 Pos, Quaternion Rot)[]> frames)
    {
        writer.WriteLine("version 1");
        writer.WriteLine("nodes");
        for (var i = 0; i < bones.Count; i++)
            writer.WriteLine($"  {i} \"{bones[i].Name}\" {bones[i].Parent}");
        writer.WriteLine("end");
        writer.WriteLine("skeleton");

        var prev = new Vector3[bones.Count];
        var hasPrev = new bool[bones.Count];
        for (var t = 0; t < frames.Count; t++)
        {
            writer.WriteLine($"  time {t}");
            var fr = frames[t];
            for (var i = 0; i < bones.Count; i++)
            {
                var e = SmdAnimationExporter.ToEulerXyz(fr[i].Rot);
                if (hasPrev[i])
                    e = new Vector3(Unwrap(e.X, prev[i].X), Unwrap(e.Y, prev[i].Y), Unwrap(e.Z, prev[i].Z));
                prev[i] = e;
                hasPrev[i] = true;
                writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"    {i} {fr[i].Pos.X:0.######} {fr[i].Pos.Y:0.######} {fr[i].Pos.Z:0.######} {e.X:0.######} {e.Y:0.######} {e.Z:0.######}"));
            }
        }
        writer.WriteLine("end");
    }

    private static string LoadEmbeddedValveBipedQci()
    {
        using var s = typeof(ShieldRetargeter).Assembly.GetManifestResourceStream("ValveBipedBones.qci")
            ?? throw new InvalidOperationException("Missing embedded ValveBipedBones.qci");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    private static int[] ReadIntBuffer(CastProperty prop) => prop switch
    {
        CastArrayProperty<byte> b => b.Values.Select(v => (int)v).ToArray(),
        CastArrayProperty<ushort> u => u.Values.Select(v => (int)v).ToArray(),
        CastArrayProperty<uint> i => i.Values.Select(v => checked((int)v)).ToArray(),
        _ => throw new InvalidDataException("Unsupported CAST integer buffer."),
    };

    private static float Unwrap(float v, float p)
    {
        while (v - p > MathF.PI) v -= TwoPi;
        while (v - p < -MathF.PI) v += TwoPi;
        return v;
    }

    private static Quaternion NormQ(Quaternion q) => q.LengthSquared() > 1e-8f ? Quaternion.Normalize(q) : Quaternion.Identity;

    private static IEnumerable<CastNode> DescendantsAndSelf(CastNode node)
    {
        yield return node;
        foreach (var child in node.Children)
            foreach (var d in DescendantsAndSelf(child))
                yield return d;
    }
}

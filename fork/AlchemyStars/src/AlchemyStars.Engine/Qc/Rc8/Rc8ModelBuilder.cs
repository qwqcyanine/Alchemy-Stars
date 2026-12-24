using System.Globalization;
using System.Numerics;
using System.Text;
using Alchemist.UI;
using Cast.NET;
using Cast.NET.Nodes;

namespace AlchemyStars.Engine;

/// <summary>
/// Pure-C# IW7 RC-8 model & animation compiler pipeline:
/// - 3P RC-8 mech (rc8_mech.mdl) on native mp_robot_c8 skeleton, scaled to ~82 HU, merged upper/lower shield plates,
///   Base Standard skin + Mauler energy cannon on j_wrist_ri, native mp_c8_* locomotion, upper-body gestures, and 3x3 aim matrix.
/// - 1P RC-8 cockpit viewmodel (v_rc8_cockpit.mdl) on native vm_robot_c8_base_mp skeleton.
/// - Optional orbital drop pod (droppod_c8.mdl) and breakaway debris panels.
/// </summary>
public static class Rc8ModelBuilder
{
    private const float CmToInch = 1f / 2.54f;
    private const float TwoPi = MathF.PI * 2f;

    private static readonly HashSet<string> ViewGestureSkipBones = new(StringComparer.OrdinalIgnoreCase)
    {
        "tag_sync", "tag_view", "tag_ads", "tag_torso",
        "j_mainroot", "j_spinelower", "j_spineupper", "j_spine4",
        "tag_cambone",
    };

    private static readonly HashSet<string> SkippedMaterials = new(StringComparer.OrdinalIgnoreCase)
    {
        "stencil_outline",
        "model_nodraw",
        "cosmetic_suctioncup",
    };

    private static readonly string[] RequiredBodyBones =
    [
        "tag_origin", "j_mainroot", "pelvis",
        "j_spinelower", "j_spineupper", "j_spinetop", "j_spine4",
        "j_neck", "j_head", "tag_eye",
        "j_shoulder_ri", "j_elbow_ri", "j_wrist_ri", "j_gun", "tag_weapon_right",
        "j_shoulder_le", "j_elbow_le", "j_wrist_le", "j_wristshield",
        "j_shoulderbtm_le", "j_elbowbtm_le", "j_wristbtm_le", "j_wristbtmshield",
        "j_ball_le", "j_ball_ri", "tag_shield_back",
    ];

    private static readonly string[] RequiredViewBones =
    [
        "tag_origin", "tag_view", "tag_ads", "tag_torso", "tag_cambone", "tag_camera",
        "j_mainroot", "j_spinelower", "j_spineupper", "j_spine4",
        "j_shoulder_ri", "j_elbow_ri", "j_wrist_ri", "j_gun", "tag_weapon_right",
        "j_shoulder_le", "j_elbow_le", "j_wrist_le", "j_wristshield", "j_shield1", "tag_flicker",
    ];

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
            var a = Values[lo];
            var b = Values[hi];
            if (Quaternion.Dot(a, b) < 0f) b = -b;
            return NormQ(Quaternion.Slerp(a, b, t));
        }
    }

    private sealed class BoneAnim
    {
        public FloatTrack? Tx { get; set; }
        public FloatTrack? Ty { get; set; }
        public FloatTrack? Tz { get; set; }
        public QuatTrack? Rq { get; set; }
    }

    private sealed class ParsedAnim
    {
        public float Framerate { get; set; } = 30f;
        public int FirstFrame { get; set; }
        public int LastFrame { get; set; }
        public Dictionary<string, BoneAnim> Tracks { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly record struct BoneEntry(string Name, int Parent, Vector3 LocalPos, Quaternion LocalRot);

    private sealed class CastModelData
    {
        public List<BoneEntry> Bones { get; }
        public Dictionary<string, int> NameToIndex { get; }
        public ModelNode Model { get; }

        public CastModelData(List<BoneEntry> bones, ModelNode model)
        {
            Bones = bones;
            Model = model;
            NameToIndex = new Dictionary<string, int>(bones.Count, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < bones.Count; i++)
                NameToIndex.TryAdd(bones[i].Name, i);
        }

        public (Vector3[] Wp, Quaternion[] Wr) ComputeWorld(Vector3[] lpos, Quaternion[] lrot)
        {
            var n = Bones.Count;
            var wp = new Vector3[n];
            var wr = new Quaternion[n];
            var done = new bool[n];

            void Eval(int i)
            {
                if (done[i]) return;
                var p = Bones[i].Parent;
                if (p < 0 || p >= n)
                {
                    wp[i] = lpos[i];
                    wr[i] = lrot[i];
                }
                else
                {
                    Eval(p);
                    wp[i] = wp[p] + Vector3.Transform(lpos[i], wr[p]);
                    wr[i] = NormQ(wr[p] * lrot[i]);
                }
                done[i] = true;
            }

            for (var i = 0; i < n; i++) Eval(i);
            return (wp, wr);
        }
    }

    public static Rc8ModelBuildResult BuildAll(Iw7Rc8PackRequest req, Action<string>? log = null)
    {
        Directory.CreateDirectory(req.WorkDir);
        var qcPaths = new List<string>();

        var bodyRes = BuildBodyModel(req, log);
        qcPaths.Add(bodyRes.QcPath);

        var vmRes = BuildViewModel(req, log);
        qcPaths.Add(vmRes.QcPath);

        var panelCount = 0;
        if (!string.IsNullOrWhiteSpace(req.DropPodCastPath) && File.Exists(req.DropPodCastPath))
        {
            var podQc = BuildStaticProp(
                req.DropPodCastPath,
                Path.Combine(req.WorkDir, "droppod"),
                req.ModelFolder,
                "droppod_c8",
                scale: bodyRes.Scale,
                mass: 420f,
                log: log);
            qcPaths.Add(podQc);
        }

        if (req.DropPodPanelCastPaths is { Count: > 0 })
        {
            for (var i = 0; i < req.DropPodPanelCastPaths.Count; i++)
            {
                var panelQc = BuildStaticProp(
                    req.DropPodPanelCastPaths[i],
                    Path.Combine(req.WorkDir, $"panel_{i + 1}"),
                    req.ModelFolder,
                    $"droppod_panel_{i + 1}",
                    scale: bodyRes.Scale,
                    mass: 35f,
                    log: log);
                qcPaths.Add(panelQc);
                panelCount++;
            }
        }

        var mechDataLua = Path.Combine(req.AddonOutputDir, "lua", req.AddonId, "mech_data.lua");
        Directory.CreateDirectory(Path.GetDirectoryName(mechDataLua)!);
        WriteMechDataLua(mechDataLua, bodyRes, vmRes.SeqMetas);

        log?.Invoke($"[Rc8ModelBuilder] Built 3P ({bodyRes.KeptBoneCount} bones, {bodyRes.SeqMetas.Count} seq), 1P ({vmRes.KeptBoneCount} bones, {vmRes.SeqMetas.Count} seq), panels={panelCount}.");
        return new Rc8ModelBuildResult(
            qcPaths,
            mechDataLua,
            bodyRes.KeptBoneCount,
            vmRes.KeptBoneCount,
            bodyRes.SeqMetas.Count,
            vmRes.SeqMetas.Count,
            bodyRes.Scale,
            bodyRes.ShieldMin,
            bodyRes.ShieldMax);
    }

    // =========================================================================
    // 3P RC-8 Body Model (rc8_mech.mdl)
    // =========================================================================

    private sealed record BodyBuildResult(
        string QcPath,
        int KeptBoneCount,
        float Scale,
        Vector3 ShieldMin,
        Vector3 ShieldMax,
        List<Rc8SeqMeta> SeqMetas,
        List<string> SkinNames);

    private static BodyBuildResult BuildBodyModel(Iw7Rc8PackRequest req, Action<string>? log)
    {
        var full = LoadCastModel(req.BodyStandardCastPath);
        var shTop = LoadCastModel(req.ShieldTopCastPath);
        var shBot = LoadCastModel(req.ShieldBottomCastPath);

        // Compute raw height from vertices in cm -> scale uniformly so mech stands ~TargetBodyHeightHu HU tall.
        var minZ = float.PositiveInfinity;
        var maxZ = float.NegativeInfinity;
        foreach (var mesh in full.Model.Meshes)
        {
            var vals = mesh.VertexPositionBuffer.Values;
            for (var i = 0; i < vals.Count; i++)
            {
                if (vals[i].Z < minZ) minZ = vals[i].Z;
                if (vals[i].Z > maxZ) maxZ = vals[i].Z;
            }
        }
        var rawHeightHu = MathF.Max(1f, (maxZ - minZ) * CmToInch);
        var scale = req.TargetBodyHeightHu / rawHeightHu;
        var unit = CmToInch * scale;
        log?.Invoke($"[3P RC-8] Raw height={rawHeightHu:F1} HU -> target={req.TargetBodyHeightHu:F1} HU (scale={scale:F4})");

        // Keep weighted bones + required tags/attachments + all ancestors (stays safely under 128 bones).
        var keep = ComputeKeptBones(full, RequiredBodyBones);
        var (keptBones, oldToNew) = CompactSkeleton(full.Bones, keep);
        log?.Invoke($"[3P RC-8] Kept bones: {keptBones.Count} / {full.Bones.Count}");

        var bodyDir = Path.Combine(req.WorkDir, "body");
        var animsDir = Path.Combine(bodyDir, "anims");
        Directory.CreateDirectory(animsDir);

        // Write body mesh SMDs split into <= 38k-vert chunks (stays safely under Source's per-model 65536 vertex cap).
        var refFrame = keptBones.Select(b => (b.LocalPos * unit, b.LocalRot)).ToArray();
        var bodySmdNames = WriteModelMeshSmdChunks(bodyDir, "rc8_body", full, keptBones, oldToNew, [refFrame], unit, maxChunkVerts: 38000);
        log?.Invoke($"[3P RC-8] Body split into {bodySmdNames.Count} SMD chunk(s): {string.Join(", ", bodySmdNames)}");

        // Compute bind-pose world transforms of full body (in CoD cm) for rigidly mounting shield plates.
        var (bindWp, bindWr) = full.ComputeWorld(
            full.Bones.Select(b => b.LocalPos).ToArray(),
            full.Bones.Select(b => b.LocalRot).ToArray());

        var topAttachOld = full.NameToIndex["j_wristshield"];
        var botAttachOld = full.NameToIndex["j_wristbtmshield"];
        var topAttachNew = oldToNew[topAttachOld];
        var botAttachNew = oldToNew[botAttachOld];

        // Write top and bottom shield plates as separate SMDs + compute combined local OBB.
        var shieldTopSmd = Path.Combine(bodyDir, "rc8_shield_top.smd");
        var shieldBotSmd = Path.Combine(bodyDir, "rc8_shield_bot.smd");
        var (shMin1, shMax1) = WriteSingleShieldSmd(shieldTopSmd, keptBones, [refFrame], unit, shTop, topAttachNew, bindWp[topAttachOld], bindWr[topAttachOld], bindWp[topAttachOld], bindWr[topAttachOld]);
        var (shMin2, shMax2) = WriteSingleShieldSmd(shieldBotSmd, keptBones, [refFrame], unit, shBot, botAttachNew, bindWp[botAttachOld], bindWr[botAttachOld], bindWp[topAttachOld], bindWr[topAttachOld]);
        var shMin = Vector3.Min(shMin1, shMin2);
        var shMax = Vector3.Max(shMax1, shMax2);
        log?.Invoke($"[3P RC-8] Shield OBB (j_wristshield local HU): lo={shMin:F2} hi={shMax:F2} sz={shMax - shMin:F2}");

        // Mount authentic COD13 right-arm Mauler energy cannon onto j_wrist_ri (same bone as personal_shield_c8_weapon_cage).
        var wristRiOld = full.NameToIndex["j_wrist_ri"];
        var wristRiNew = oldToNew[wristRiOld];
        var cannonWm = LoadCastModel(req.CannonWmCastPath);
        var cannonMountWp = new Vector3(30.0f, -61.3f, 121.0f);
        const float cannonScale3P = 1.10f;
        WriteMountedWeaponSmd(
            Path.Combine(bodyDir, "rc8_weapon_cannon.smd"),
            keptBones,
            [refFrame],
            unit,
            cannonWm,
            wristRiNew,
            cannonMountWp,
            Quaternion.Identity,
            weapScale: cannonScale3P);
        var muzzleLocal3P = ComputeMuzzleAttachmentOnBone(
            cannonWm,
            cannonMountWp,
            Quaternion.Identity,
            cannonScale3P,
            bindWp[wristRiOld],
            bindWr[wristRiOld],
            unit);
        log?.Invoke($"[3P RC-8] Mounted Mauler cannon on j_wrist_ri (scale={cannonScale3P:F2}, muzzle={muzzleLocal3P:F2}).");

        // Write box collision hull SMD matching 40x40x84 HU doorway clearance.
        var phySmd = Path.Combine(bodyDir, "rc8_phy.smd");
        WriteBoxPhySmd(phySmd, new Vector3(-20f, -20f, 0f), new Vector3(20f, 20f, 84f));

        // Write bones.qci ($definebone for every kept bone so studiomdl never collapses attachment bones).
        var bonesQci = new StringBuilder();
        for (var i = 0; i < keptBones.Count; i++)
        {
            var b = keptBones[i];
            var p = b.LocalPos * unit;
            var e = SmdAnimationExporter.ToEulerXyz(b.LocalRot) * (180f / MathF.PI);
            var parentName = b.Parent >= 0 ? keptBones[b.Parent].Name : "";
            bonesQci.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"$definebone \"{b.Name}\" \"{parentName}\" {p.X:0.######} {p.Y:0.######} {p.Z:0.######} {e.Y:0.######} {e.Z:0.######} {e.X:0.######} 0 0 0 0 0 0"));
        }
        File.WriteAllText(Path.Combine(bodyDir, "bones.qci"), bonesQci.ToString(), new UTF8Encoding(false));

        // Load idle frame 0 base pose (evaluated forceAbsRot: true) and export idle_ref.smd for delta gestures.
        var idleAnim = LoadAnim(req.IdleAnimCastPath);
        var idleLp = new Vector3[full.Bones.Count];
        var idleLr = new Quaternion[full.Bones.Count];
        ResetPose(full, idleLp, idleLr);
        ApplyAnimOverlay(full, idleAnim, idleAnim.FirstFrame, forceAbsRot: true, null, idleLp, idleLr);

        var idleRefFrame = new (Vector3 Pos, Quaternion Rot)[keptBones.Count];
        for (var oi = 0; oi < full.Bones.Count; oi++)
        {
            if (!oldToNew.TryGetValue(oi, out var ni)) continue;
            idleRefFrame[ni] = (idleLp[oi] * unit, idleLr[oi]);
        }
        WriteSmdFrames(Path.Combine(animsDir, "idle_ref.smd"), keptBones, [idleRefFrame]);

        var rootIdx = full.NameToIndex.GetValueOrDefault("j_mainroot", -1);
        var ballLIdx = full.NameToIndex.GetValueOrDefault("j_ball_le", -1);
        var ballRIdx = full.NameToIndex.GetValueOrDefault("j_ball_ri", -1);

        var lp = new Vector3[full.Bones.Count];
        var lr = new Quaternion[full.Bones.Count];
        var seqMetas = new List<Rc8SeqMeta>();
        var qcSeqs = new StringBuilder();

        foreach (var spec in req.BodySequences)
        {
            if (!File.Exists(spec.CastAnimPath))
            {
                log?.Invoke($"[3P RC-8] SKIP missing seq: {spec.Name}");
                continue;
            }

            var anim = LoadAnim(spec.CastAnimPath);
            var startF = spec.SingleFrame
                ? Math.Clamp(spec.UseLastFrame ? anim.LastFrame : spec.FrameIndex, anim.FirstFrame, anim.LastFrame)
                : anim.FirstFrame;
            var endF = spec.SingleFrame ? startF : anim.LastFrame;
            var frameCount = Math.Max(1, endF - startF + 1);
            var frames = new List<(Vector3 Pos, Quaternion Rot)[]>(frameCount);

            Vector3? anchorXY = null;
            var speeds = new List<float>();
            var ballLZ = new List<float>(frameCount);
            var ballRZ = new List<float>(frameCount);
            Vector3 prevBallL = Vector3.Zero, prevBallR = Vector3.Zero;
            var hasPrev = false;

            for (var f = startF; f <= endF; f++)
            {
                if (spec.AdditiveOverIdle)
                {
                    Array.Copy(idleLp, lp, lp.Length);
                    Array.Copy(idleLr, lr, lr.Length);
                    ApplyAnimOverlay(full, anim, f, forceAbsRot: false, null, lp, lr);
                }
                else
                {
                    ResetPose(full, lp, lr);
                    ApplyAnimOverlay(full, anim, f, forceAbsRot: true, null, lp, lr);
                }

                if (spec.StripHorizontalRoot && rootIdx >= 0 && !spec.AdditiveOverIdle)
                {
                    // Anchor horizontal root position to frame 0 so locomotion loops in-place while preserving vertical bob.
                    var (wp0, _) = full.ComputeWorld(lp, lr);
                    if (anchorXY is null) anchorXY = wp0[rootIdx];
                    var deltaXY = new Vector3(wp0[rootIdx].X - anchorXY.Value.X, wp0[rootIdx].Y - anchorXY.Value.Y, 0f);
                    var par = full.Bones[rootIdx].Parent;
                    if (par < 0)
                        lp[rootIdx] -= deltaXY;
                    else
                    {
                        var (_, wr0) = full.ComputeWorld(lp, lr);
                        lp[rootIdx] -= Vector3.Transform(deltaXY, Quaternion.Conjugate(wr0[par]));
                    }
                }

                if (spec.MeasureStrideSpeed && ballLIdx >= 0 && ballRIdx >= 0)
                {
                    ResetPose(full, lp, lr);
                    ApplyAnimOverlay(full, anim, f, forceAbsRot: true, null, lp, lr);
                    var (wpMeas, _) = full.ComputeWorld(lp, lr);
                    var bl = wpMeas[ballLIdx];
                    var br = wpMeas[ballRIdx];
                    ballLZ.Add(bl.Z);
                    ballRZ.Add(br.Z);
                    if (hasPrev)
                    {
                        var d = bl.Z < br.Z ? bl - prevBallL : br - prevBallR;
                        speeds.Add(MathF.Sqrt(d.X * d.X + d.Y * d.Y) * anim.Framerate * unit);
                    }
                    prevBallL = bl;
                    prevBallR = br;
                    hasPrev = true;

                    // Re-apply horizontal strip for the baked frame.
                    if (spec.StripHorizontalRoot && rootIdx >= 0)
                    {
                        if (anchorXY is null) anchorXY = wpMeas[rootIdx];
                        var deltaXY = new Vector3(wpMeas[rootIdx].X - anchorXY.Value.X, wpMeas[rootIdx].Y - anchorXY.Value.Y, 0f);
                        var par = full.Bones[rootIdx].Parent;
                        if (par < 0)
                            lp[rootIdx] -= deltaXY;
                        else
                        {
                            var (_, wrMeas) = full.ComputeWorld(lp, lr);
                            lp[rootIdx] -= Vector3.Transform(deltaXY, Quaternion.Conjugate(wrMeas[par]));
                        }
                    }
                }

                var outFrame = new (Vector3 Pos, Quaternion Rot)[keptBones.Count];
                for (var oi = 0; oi < full.Bones.Count; oi++)
                {
                    if (!oldToNew.TryGetValue(oi, out var ni)) continue;
                    outFrame[ni] = (lp[oi] * unit, lr[oi]);
                }
                frames.Add(outFrame);
            }

            var groundSpeed = 0f;
            if (speeds.Count > 0)
            {
                speeds.Sort();
                groundSpeed = speeds[speeds.Count / 2];
            }
            float[]? footsteps = ballLZ.Count >= 4 ? DetectFootstepCycles(ballLZ, ballRZ) : null;

            var seconds = frameCount <= 1 ? 1f / anim.Framerate : (frameCount - 1) / anim.Framerate;
            WriteSmdFrames(Path.Combine(animsDir, $"{spec.Name}.smd"), keptBones, frames);

            if (spec.AdditiveOverIdle)
            {
                if (spec.Name.Equals("fire", StringComparison.OrdinalIgnoreCase))
                {
                    qcSeqs.AppendLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"$sequence \"{spec.Name}\" \"anims/{spec.Name}.smd\" fps {anim.Framerate:0.##} subtract \"a_idle_ref\" 0 delta weightlist \"rightarm\""));
                }
                else if (spec.Name.Equals("flinch_a", StringComparison.OrdinalIgnoreCase))
                {
                    qcSeqs.AppendLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"$sequence \"{spec.Name}\" \"anims/{spec.Name}.smd\" fps {anim.Framerate:0.##} subtract \"a_idle_ref\" 0 delta weightlist \"upperbody\""));
                }
                else
                {
                    qcSeqs.AppendLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"$sequence \"{spec.Name}\" \"anims/{spec.Name}.smd\" fps {anim.Framerate:0.##} weightlist \"upperbody\""));
                }
            }
            else
            {
                var loopFlag = spec.Loop ? " loop" : "";
                qcSeqs.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"$sequence \"{spec.Name}\" \"anims/{spec.Name}.smd\" fps {anim.Framerate:0.##}{loopFlag}"));
            }

            seqMetas.Add(new Rc8SeqMeta(spec.Name, seconds, frameCount, spec.Loop, groundSpeed, footsteps));
            var stepStr = footsteps is { Length: > 0 }
                ? $" steps=[{string.Join(",", footsteps.Select(t => t.ToString("0.###", CultureInfo.InvariantCulture)))}]"
                : "";
            log?.Invoke($"[3P RC-8] {spec.Name,-22} f={frameCount,3} dur={seconds:F2}s spd={groundSpeed,5:F1}{stepStr}");
        }

        // Write 3x3 aim matrix delta sequence using last frame of mp_c8_idle_aim_{1,2,3,4,6,7,8,9}.
        var hasAimMatrix = req.AimMatrixAnimPaths.Count >= 8;
        if (hasAimMatrix)
        {
            var centerFrame = new (Vector3 Pos, Quaternion Rot)[keptBones.Count];
            for (var oi = 0; oi < full.Bones.Count; oi++)
            {
                if (!oldToNew.TryGetValue(oi, out var ni)) continue;
                centerFrame[ni] = (idleLp[oi] * unit, idleLr[oi]);
            }
            WriteSmdFrames(Path.Combine(animsDir, "aim_5.smd"), keptBones, [centerFrame]);

            foreach (var (slot, path) in req.AimMatrixAnimPaths)
            {
                if (!File.Exists(path)) { hasAimMatrix = false; break; }
                var a = LoadAnim(path);
                Array.Copy(idleLp, lp, lp.Length);
                Array.Copy(idleLr, lr, lr.Length);
                ApplyAnimOverlay(full, a, a.LastFrame, forceAbsRot: false, null, lp, lr);
                var frame = new (Vector3 Pos, Quaternion Rot)[keptBones.Count];
                for (var oi = 0; oi < full.Bones.Count; oi++)
                {
                    if (!oldToNew.TryGetValue(oi, out var ni)) continue;
                    frame[ni] = (lp[oi] * unit, lr[oi]);
                }
                WriteSmdFrames(Path.Combine(animsDir, $"aim_{slot}.smd"), keptBones, [frame]);
            }
        }

        var qcPath = Path.Combine(bodyDir, "rc8_mech.qc");
        var qc = new StringBuilder();
        qc.AppendLine($"$modelname \"{req.ModelFolder}/rc8_mech.mdl\"");
        qc.AppendLine("$origin 0 0 0 -90");
        for (var ci = 0; ci < bodySmdNames.Count; ci++)
            qc.AppendLine($"$body \"body_{ci + 1}\" \"{bodySmdNames[ci]}\"");
        qc.AppendLine("$body \"shield_top\" \"rc8_shield_top.smd\"");
        qc.AppendLine("$body \"shield_bot\" \"rc8_shield_bot.smd\"");
        qc.AppendLine("$body \"weapon\" \"rc8_weapon_cannon.smd\"");
        qc.AppendLine("$include \"bones.qci\"");
        qc.AppendLine("$surfaceprop \"metal\"");
        qc.AppendLine("$contents \"solid\"");
        qc.AppendLine("$illumposition 0 0 40");
        qc.AppendLine("$mostlyopaque");
        qc.AppendLine($"$cdmaterials \"models/{req.ModelFolder}/\"");
        qc.AppendLine();

        // Attachments (muzzle, eyes, shield, rear core weakspot) + explicit bonemerge locks.
        qc.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"$attachment \"muzzle\" \"j_wrist_ri\" {muzzleLocal3P.X:0.####} {muzzleLocal3P.Y:0.####} {muzzleLocal3P.Z:0.####} rotate 0 0 0"));
        qc.AppendLine("$attachment \"eyes\" \"tag_eye\" 0 0 0 rotate 0 0 0");
        qc.AppendLine("$attachment \"shield\" \"j_wristshield\" 0 0 0 rotate 0 0 0");
        qc.AppendLine("$attachment \"core\" \"tag_shield_back\" 0 0 0 rotate 0 0 0");
        foreach (var keepTag in new[] { "tag_eye", "j_wrist_ri", "j_wristshield", "j_wristbtmshield", "tag_shield_back", "j_head", "j_spine4" })
        {
            if (keptBones.Any(b => b.Name.Equals(keepTag, StringComparison.OrdinalIgnoreCase)))
                qc.AppendLine($"$bonemerge \"{keepTag}\"");
        }
        qc.AppendLine();

        qc.AppendLine("$weightlist \"upperbody\" {");
        qc.AppendLine("    \"j_mainroot\" 0.0");
        qc.AppendLine("    \"j_spinelower\" 1.0");
        qc.AppendLine("}");
        qc.AppendLine();

        qc.AppendLine("$weightlist \"rightarm\" {");
        qc.AppendLine("    \"j_mainroot\" 0.0");
        qc.AppendLine("    \"j_clavicle_ri\" 1.0");
        qc.AppendLine("}");
        qc.AppendLine();

        qc.AppendLine("$animation \"a_idle_ref\" \"anims/idle_ref.smd\" fps 30");
        qc.AppendLine();

        qc.AppendLine("$collisionmodel \"rc8_phy.smd\" {");
        qc.AppendLine("    $mass 180.0");
        qc.AppendLine("}");
        qc.AppendLine();

        qc.Append(qcSeqs);

        if (hasAimMatrix)
        {
            qc.AppendLine();
            qc.AppendLine("$poseparameter \"aim_yaw\" -60 60 0");
            qc.AppendLine("$poseparameter \"aim_pitch\" -45 45 0");
            qc.AppendLine("$animation \"a_aim_ref\" \"anims/aim_5.smd\" fps 30");
            foreach (var slot in new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 })
                qc.AppendLine($"$animation \"a_aim_{slot}\" \"anims/aim_{slot}.smd\" fps 30 subtract \"a_aim_ref\" 0");
            qc.AppendLine("$sequence \"aim_matrix\" {");
            qc.AppendLine("    \"a_aim_3\" \"a_aim_2\" \"a_aim_1\"");
            qc.AppendLine("    \"a_aim_6\" \"a_aim_5\" \"a_aim_4\"");
            qc.AppendLine("    \"a_aim_9\" \"a_aim_8\" \"a_aim_7\"");
            qc.AppendLine("    blendwidth 3");
            qc.AppendLine("    blend \"aim_yaw\" -60 60");
            qc.AppendLine("    blend \"aim_pitch\" -45 45");
            qc.AppendLine("    delta");
            qc.AppendLine("    autoplay");
            qc.AppendLine("}");
        }

        File.WriteAllText(qcPath, qc.ToString(), new UTF8Encoding(false));
        return new BodyBuildResult(qcPath, keptBones.Count, scale, shMin, shMax, seqMetas, ["Standard"]);
    }

    // =========================================================================
    // 1P RC-8 Cockpit ViewModel (v_rc8_cockpit.mdl)
    // =========================================================================

    private sealed record ViewBuildResult(string QcPath, int KeptBoneCount, List<Rc8SeqMeta> SeqMetas);

    private static ViewBuildResult BuildViewModel(Iw7Rc8PackRequest req, Action<string>? log)
    {
        var full = LoadCastModel(req.ViewModelCastPath);
        var keep = ComputeKeptBones(full, RequiredViewBones);
        var (keptBones, oldToNew) = CompactSkeleton(full.Bones, keep);
        log?.Invoke($"[1P RC-8] Kept bones: {keptBones.Count} / {full.Bones.Count}");

        var vmDir = Path.Combine(req.WorkDir, "vm");
        var animsDir = Path.Combine(vmDir, "anims");
        Directory.CreateDirectory(animsDir);

        var (bindWp, bindWr) = full.ComputeWorld(
            full.Bones.Select(b => b.LocalPos).ToArray(),
            full.Bones.Select(b => b.LocalRot).ToArray());
        var viewOriginInches = full.NameToIndex.TryGetValue("tag_view", out var tvIdx)
            ? bindWp[tvIdx] * CmToInch
            : Vector3.Zero;

        var refFrame = keptBones.Select(b => (b.LocalPos * CmToInch, b.LocalRot)).ToArray();
        var vmSkipMats = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "personal_shield_c8_weapon_cage" };
        var vmSmdNames = WriteModelMeshSmdChunks(vmDir, "v_rc8_mesh", full, keptBones, oldToNew, [refFrame], CmToInch, maxChunkVerts: 38000, extraSkipMaterials: vmSkipMats);

        // Mount authentic COD13 1P Mauler energy cannon onto j_wrist_ri (no cage in 1P, matching real COD13).
        var wristRiOld = full.NameToIndex["j_wrist_ri"];
        var wristRiNew = oldToNew[wristRiOld];
        var cannonVm = LoadCastModel(req.CannonVmCastPath);
        var cannonMountWp = new Vector3(28.0f, -55.0f, 127.0f);
        const float cannonScale1P = 0.95f;
        WriteMountedWeaponSmd(
            Path.Combine(vmDir, "v_rc8_weapon_cannon.smd"),
            keptBones,
            [refFrame],
            CmToInch,
            cannonVm,
            wristRiNew,
            cannonMountWp,
            Quaternion.Identity,
            weapScale: cannonScale1P);
        var muzzleLocal1P = ComputeMuzzleAttachmentOnBone(
            cannonVm,
            cannonMountWp,
            Quaternion.Identity,
            cannonScale1P,
            bindWp[wristRiOld],
            bindWr[wristRiOld],
            CmToInch);
        log?.Invoke($"[1P RC-8] Mounted Mauler cannon on j_wrist_ri (scale={cannonScale1P:F2}, muzzle={muzzleLocal1P:F2}).");

        var bonesQci = new StringBuilder();
        foreach (var b in keptBones)
        {
            var p = b.LocalPos * CmToInch + (b.Parent < 0 ? -viewOriginInches : Vector3.Zero);
            var e = SmdAnimationExporter.ToEulerXyz(b.LocalRot) * (180f / MathF.PI);
            var parentName = b.Parent >= 0 ? keptBones[b.Parent].Name : "";
            bonesQci.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"$definebone \"{b.Name}\" \"{parentName}\" {p.X:0.######} {p.Y:0.######} {p.Z:0.######} {e.Y:0.######} {e.Z:0.######} {e.X:0.######} 0 0 0 0 0 0"));
        }
        File.WriteAllText(Path.Combine(vmDir, "v_bones.qci"), bonesQci.ToString(), new UTF8Encoding(false));

        var vmIdleLp = new Vector3[full.Bones.Count];
        var vmIdleLr = new Quaternion[full.Bones.Count];
        ResetPose(full, vmIdleLp, vmIdleLr);
        var idleSpec = req.ViewSequences.FirstOrDefault(s => s.Name.Equals("idle", StringComparison.OrdinalIgnoreCase));
        if (idleSpec is not null && File.Exists(idleSpec.CastAnimPath))
        {
            var vmIdleAnim = LoadAnim(idleSpec.CastAnimPath);
            ApplyAnimOverlay(full, vmIdleAnim, vmIdleAnim.FirstFrame, forceAbsRot: false, ViewGestureSkipBones, vmIdleLp, vmIdleLr, forceLocalTx: true);
        }

        var lp = new Vector3[full.Bones.Count];
        var lr = new Quaternion[full.Bones.Count];
        var seqMetas = new List<Rc8SeqMeta>();
        var qcSeqs = new StringBuilder();

        foreach (var spec in req.ViewSequences)
        {
            if (!File.Exists(spec.CastAnimPath))
            {
                log?.Invoke($"[1P RC-8] SKIP missing seq: {spec.Name}");
                continue;
            }

            var anim = LoadAnim(spec.CastAnimPath);
            var frameCount = Math.Max(1, anim.LastFrame - anim.FirstFrame + 1);
            var frames = new List<(Vector3 Pos, Quaternion Rot)[]>(frameCount);
            var isShieldOverlay = spec.Name.StartsWith("shield_", StringComparison.OrdinalIgnoreCase);

            var minP = new Vector3(float.PositiveInfinity);
            var maxP = new Vector3(float.NegativeInfinity);

            for (var f = anim.FirstFrame; f <= anim.LastFrame; f++)
            {
                if (isShieldOverlay)
                {
                    Array.Copy(vmIdleLp, lp, lp.Length);
                    Array.Copy(vmIdleLr, lr, lr.Length);
                }
                else
                {
                    ResetPose(full, lp, lr);
                }
                ApplyAnimOverlay(full, anim, f, forceAbsRot: false, ViewGestureSkipBones, lp, lr, forceLocalTx: true);

                var outFrame = new (Vector3 Pos, Quaternion Rot)[keptBones.Count];
                for (var oi = 0; oi < full.Bones.Count; oi++)
                {
                    if (!oldToNew.TryGetValue(oi, out var ni)) continue;
                    outFrame[ni] = (lp[oi] * CmToInch, lr[oi]);
                }
                frames.Add(outFrame);

                if (f == anim.FirstFrame || f == anim.LastFrame || f == (anim.FirstFrame + anim.LastFrame) / 2)
                {
                    var (wp, _) = full.ComputeWorld(lp, lr);
                    var tv = full.NameToIndex.TryGetValue("tag_view", out var tvi) ? wp[tvi] : Vector3.Zero;
                    foreach (var probe in new[] { "j_gun", "j_wrist_ri", "j_wrist_le", "j_shield1" })
                    {
                        if (!full.NameToIndex.TryGetValue(probe, out var pi)) continue;
                        var d = wp[pi] - tv;
                        minP = Vector3.Min(minP, d);
                        maxP = Vector3.Max(maxP, d);
                    }
                }
            }

            var seconds = frameCount <= 1 ? 1f / anim.Framerate : (frameCount - 1) / anim.Framerate;
            WriteSmdFrames(Path.Combine(animsDir, $"{spec.Name}.smd"), keptBones, frames);
            var loopFlag = spec.Loop ? " loop" : " snap";
            qcSeqs.AppendLine(string.Create(CultureInfo.InvariantCulture, $"$sequence \"{spec.Name}\" \"anims/{spec.Name}.smd\" fps {anim.Framerate:0.##}{loopFlag}"));
            seqMetas.Add(new Rc8SeqMeta(spec.Name, seconds, frameCount, spec.Loop, 0f));
            log?.Invoke($"[1P RC-8] {spec.Name,-14} f={frameCount,2} armsRelViewCm=({minP.X:F1}..{maxP.X:F1}, {minP.Y:F1}..{maxP.Y:F1}, {minP.Z:F1}..{maxP.Z:F1})");
        }

        var qcPath = Path.Combine(vmDir, "v_rc8_cockpit.qc");
        var qc = new StringBuilder();
        qc.AppendLine($"$modelname \"{req.ModelFolder}/v_rc8_cockpit.mdl\"");
        qc.AppendLine(string.Create(CultureInfo.InvariantCulture, $"$origin {viewOriginInches.X:0.######} {viewOriginInches.Y:0.######} {viewOriginInches.Z:0.######} -90"));
        for (var ci = 0; ci < vmSmdNames.Count; ci++)
            qc.AppendLine($"$body \"arms_{ci + 1}\" \"{vmSmdNames[ci]}\"");
        qc.AppendLine("$body \"weapon\" \"v_rc8_weapon_cannon.smd\"");
        qc.AppendLine("$include \"v_bones.qci\"");
        qc.AppendLine("$surfaceprop \"metal\"");
        qc.AppendLine("$contents \"solid\"");
        qc.AppendLine("$illumposition 0 0 0");
        qc.AppendLine("$mostlyopaque");
        qc.AppendLine($"$cdmaterials \"models/{req.ModelFolder}/\"");
        qc.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"$attachment \"muzzle\" \"j_wrist_ri\" {muzzleLocal1P.X:0.####} {muzzleLocal1P.Y:0.####} {muzzleLocal1P.Z:0.####} rotate 0 0 0"));
        foreach (var keepTag in new[] { "j_gun", "j_wrist_ri", "j_wrist_le", "j_shield1", "tag_camera" })
        {
            if (keptBones.Any(b => b.Name.Equals(keepTag, StringComparison.OrdinalIgnoreCase)))
                qc.AppendLine($"$bonemerge \"{keepTag}\"");
        }
        qc.AppendLine();
        qc.Append(qcSeqs);
        File.WriteAllText(qcPath, qc.ToString(), new UTF8Encoding(false));

        return new ViewBuildResult(qcPath, keptBones.Count, seqMetas);
    }

    // =========================================================================
    // Static Props (Orbital Drop Pod + 4 Breakaway Panels)
    // =========================================================================

    private static string BuildStaticProp(
        string castPath,
        string outDir,
        string modelFolder,
        string mdlStem,
        float scale,
        float mass,
        Action<string>? log)
    {
        Directory.CreateDirectory(outDir);
        var model = LoadCastModel(castPath);
        var unit = CmToInch * scale;

        var rootOnly = new List<BoneEntry> { new("tag_origin", -1, Vector3.Zero, Quaternion.Identity) };
        var idFrame = new (Vector3 Pos, Quaternion Rot)[] { (Vector3.Zero, Quaternion.Identity) };

        var minB = new Vector3(float.PositiveInfinity);
        var maxB = new Vector3(float.NegativeInfinity);

        var meshSmd = Path.Combine(outDir, $"{mdlStem}.smd");
        using (var writer = new StreamWriter(meshSmd, false, new UTF8Encoding(false)) { NewLine = "\n" })
        {
            WriteSmdHeader(writer, rootOnly, [idFrame]);
            writer.WriteLine("triangles");
            foreach (var mesh in model.Model.Meshes)
            {
                var matName = string.IsNullOrWhiteSpace(mesh.Material?.Name) ? "material" : mesh.Material.Name!;
                if (SkippedMaterials.Contains(matName)) continue;

                var positions = mesh.VertexPositionBuffer.Values;
                var normals = mesh.VertexNormalBuffer?.Values;
                var uv = (mesh.GetUVLayer(0) as CastArrayProperty<Vector2>)?.Values;
                var indices = ReadIntBuffer(mesh.FaceBuffer);

                for (var t = 0; t + 2 < indices.Length; t += 3)
                {
                    writer.WriteLine(matName);
                    var p0 = positions[indices[t]];
                    var p1 = positions[indices[t + 1]];
                    var p2 = positions[indices[t + 2]];
                    var fn = Vector3.Cross(p1 - p0, p2 - p0);
                    fn = fn.LengthSquared() > 1e-12f ? Vector3.Normalize(fn) : Vector3.UnitZ;

                    for (var c = 0; c < 3; c++)
                    {
                        var v = indices[t + c];
                        var p = positions[v] * unit;
                        minB = Vector3.Min(minB, p);
                        maxB = Vector3.Max(maxB, p);
                        var n = normals is not null && normals[v].LengthSquared() > 1e-12f ? Vector3.Normalize(normals[v]) : fn;
                        var tx = uv is not null ? new Vector2(uv[v].X, 1f - uv[v].Y) : Vector2.Zero;
                        writer.WriteLine(string.Create(
                            CultureInfo.InvariantCulture,
                            $"  0 {p.X:0.######} {p.Y:0.######} {p.Z:0.######} {n.X:0.######} {n.Y:0.######} {n.Z:0.######} {tx.X:0.######} {tx.Y:0.######} 1 0 1"));
                    }
                }
            }
            writer.WriteLine("end");
        }

        // Guard against degenerate zero-thickness collision box.
        var span = maxB - minB;
        if (span.X < 2f) { var mid = (minB.X + maxB.X) * 0.5f; minB.X = mid - 1f; maxB.X = mid + 1f; }
        if (span.Y < 2f) { var mid = (minB.Y + maxB.Y) * 0.5f; minB.Y = mid - 1f; maxB.Y = mid + 1f; }
        if (span.Z < 2f) { var mid = (minB.Z + maxB.Z) * 0.5f; minB.Z = mid - 1f; maxB.Z = mid + 1f; }

        var phySmd = Path.Combine(outDir, $"{mdlStem}_phy.smd");
        WriteBoxPhySmd(phySmd, minB, maxB);

        var qcPath = Path.Combine(outDir, $"{mdlStem}.qc");
        var qc = new StringBuilder();
        qc.AppendLine($"$modelname \"{modelFolder}/{mdlStem}.mdl\"");
        qc.AppendLine("$origin 0 0 0 -90");
        qc.AppendLine($"$body \"body\" \"{mdlStem}.smd\"");
        qc.AppendLine("$surfaceprop \"metal\"");
        qc.AppendLine("$contents \"solid\"");
        qc.AppendLine("$mostlyopaque");
        qc.AppendLine($"$cdmaterials \"models/{modelFolder}/\"");
        qc.AppendLine($"$collisionmodel \"{mdlStem}_phy.smd\" {{");
        qc.AppendLine(string.Create(CultureInfo.InvariantCulture, $"    $mass {mass:0.#}"));
        qc.AppendLine("}");
        qc.AppendLine($"$sequence \"idle\" \"{mdlStem}.smd\" fps 30");
        File.WriteAllText(qcPath, qc.ToString(), new UTF8Encoding(false));

        log?.Invoke($"[PROP] {mdlStem}: size={maxB - minB:F1} HU");
        return qcPath;
    }

    // =========================================================================
    // Lua Data Output (mech_data.lua)
    // =========================================================================

    private static float[] DetectFootstepCycles(List<float> zl, List<float> zr)
    {
        static void CollectPlants(List<float> zs, List<float> dst)
        {
            var m = zs.Count;
            if (m == 0) return;
            var lo = float.PositiveInfinity;
            var hi = float.NegativeInfinity;
            var minIdx = 0;
            for (var i = 0; i < m; i++)
            {
                if (zs[i] < lo)
                {
                    lo = zs[i];
                    minIdx = i;
                }
                if (zs[i] > hi) hi = zs[i];
            }

            var thresh = lo + MathF.Max(2.5f, (hi - lo) * 0.18f);
            var denom = Math.Max(1, m - 1);
            var found = false;
            for (var i = 0; i < m; i++)
            {
                var prev = zs[(i - 1 + m) % m];
                var cur = zs[i];
                if (prev > thresh && cur <= thresh)
                {
                    dst.Add((float)i / denom);
                    found = true;
                }
            }

            if (!found)
                dst.Add((float)minIdx / denom);
        }

        var raw = new List<float>();
        CollectPlants(zl, raw);
        CollectPlants(zr, raw);
        raw.Sort();

        var dedup = new List<float>();
        foreach (var t in raw)
        {
            if (dedup.Count == 0 || t - dedup[^1] >= 0.08f)
                dedup.Add(t);
        }
        if (dedup.Count > 1 && (1f - dedup[^1] + dedup[0]) < 0.08f)
            dedup.RemoveAt(dedup.Count - 1);

        return dedup.ToArray();
    }

    private static void WriteMechDataLua(string path, BodyBuildResult body, List<Rc8SeqMeta> viewSeqs)
    {
        var shCenter = (body.ShieldMin + body.ShieldMax) * 0.5f;
        var shHalf = (body.ShieldMax - body.ShieldMin) * 0.5f;
        shHalf.X = MathF.Max(shHalf.X, 2.2f);
        shHalf.Y = MathF.Max(shHalf.Y, 2.2f);
        shHalf.Z = MathF.Max(shHalf.Z, 2.2f);

        var sb = new StringBuilder();
        sb.AppendLine("-- GENERATED by AlchemyStars Rc8ModelBuilder. Do not edit by hand.");
        sb.AppendLine("return {");
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"    scale = {body.Scale:0.#####},"));
        var skinsList = string.Join(", ", body.SkinNames.Select(s => $"\"{s}\""));
        sb.AppendLine($"    skins = {{ {skinsList} }},");
        sb.AppendLine("    attachments = { muzzle = \"muzzle\", eyes = \"eyes\", shield = \"shield\", core = \"core\" },");
        sb.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"    shield_obb = {{ bone = \"j_wristshield\", center = {{{shCenter.X:0.####},{shCenter.Y:0.####},{shCenter.Z:0.####}}}, half = {{{shHalf.X:0.####},{shHalf.Y:0.####},{shHalf.Z:0.####}}} }},"));
        sb.AppendLine("    body_sequences = {");
        foreach (var s in body.SeqMetas)
        {
            var lp = s.Loop ? "true" : "false";
            var footStr = s.Footsteps is { Length: > 0 }
                ? $", footsteps = {{ {string.Join(", ", s.Footsteps.Select(t => t.ToString("0.###", CultureInfo.InvariantCulture)))} }}"
                : "";
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"        {s.Name} = {{ seconds = {s.Seconds:0.####}, frames = {s.Frames}, loop = {lp}, ground_speed = {s.GroundSpeed:0.###}{footStr} }},"));
        }
        sb.AppendLine("    },");
        sb.AppendLine("    view_sequences = {");
        foreach (var s in viewSeqs)
        {
            var lp = s.Loop ? "true" : "false";
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"        {s.Name} = {{ seconds = {s.Seconds:0.####}, frames = {s.Frames}, loop = {lp} }},"));
        }
        sb.AppendLine("    },");
        sb.AppendLine("}");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    // =========================================================================
    // Skeleton Pruning & SMD Export Helpers
    // =========================================================================

    private static HashSet<int> ComputeKeptBones(CastModelData data, IReadOnlyCollection<string> requiredNames)
    {
        var keep = new HashSet<int>();
        void Mark(int i)
        {
            while (i >= 0 && i < data.Bones.Count && keep.Add(i))
                i = data.Bones[i].Parent;
        }

        foreach (var req in requiredNames)
        {
            if (data.NameToIndex.TryGetValue(req, out var idx))
                Mark(idx);
        }

        foreach (var mesh in data.Model.Meshes)
        {
            var wb = mesh.VertexWeightBoneBuffer is { } b ? ReadIntBuffer(b) : [];
            var wv = mesh.VertexWeightValueBuffer?.Values;
            if (wv is null) continue;
            for (var i = 0; i < Math.Min(wb.Length, wv.Count); i++)
            {
                if (wv[i] > 0f && wb[i] >= 0 && wb[i] < data.Bones.Count)
                    Mark(wb[i]);
            }
        }
        return keep;
    }

    private static (List<BoneEntry> Kept, Dictionary<int, int> Map) CompactSkeleton(List<BoneEntry> full, HashSet<int> keep)
    {
        var map = new Dictionary<int, int>(keep.Count);
        var kept = new List<BoneEntry>(keep.Count);
        for (var i = 0; i < full.Count; i++)
        {
            if (!keep.Contains(i)) continue;
            var newIdx = kept.Count;
            map[i] = newIdx;
            var oldPar = full[i].Parent;
            var newPar = oldPar >= 0 && map.TryGetValue(oldPar, out var mp) ? mp : -1;
            kept.Add(new BoneEntry(full[i].Name, newPar, full[i].LocalPos, full[i].LocalRot));
        }
        return (kept, map);
    }

    private static List<string> WriteModelMeshSmdChunks(
        string outDir,
        string prefix,
        CastModelData full,
        List<BoneEntry> keptBones,
        Dictionary<int, int> oldToNew,
        IReadOnlyList<(Vector3 Pos, Quaternion Rot)[]> refFrames,
        float unit,
        int maxChunkVerts,
        HashSet<string>? extraSkipMaterials = null)
    {
        var chunks = new List<List<MeshNode>>();
        var cur = new List<MeshNode>();
        var curVerts = 0;
        foreach (var mesh in full.Model.Meshes)
        {
            var matName = string.IsNullOrWhiteSpace(mesh.Material?.Name) ? "material" : mesh.Material.Name!;
            if (SkippedMaterials.Contains(matName) || (extraSkipMaterials is not null && extraSkipMaterials.Contains(matName))) continue;
            var nv = mesh.VertexPositionBuffer.Values.Count;
            if (cur.Count > 0 && curVerts + nv > maxChunkVerts)
            {
                chunks.Add(cur);
                cur = [];
                curVerts = 0;
            }
            cur.Add(mesh);
            curVerts += nv;
        }
        if (cur.Count > 0) chunks.Add(cur);

        var names = new List<string>(chunks.Count);
        for (var ci = 0; ci < chunks.Count; ci++)
        {
            var fileName = chunks.Count == 1 ? $"{prefix}.smd" : $"{prefix}_{ci + 1}.smd";
            var path = Path.Combine(outDir, fileName);
            WriteMeshListSmd(path, chunks[ci], keptBones, oldToNew, refFrames, unit, extraSkipMaterials);
            names.Add(fileName);
        }
        return names;
    }

    private static void WriteMeshListSmd(
        string outputPath,
        IReadOnlyList<MeshNode> meshes,
        List<BoneEntry> keptBones,
        Dictionary<int, int> oldToNew,
        IReadOnlyList<(Vector3 Pos, Quaternion Rot)[]> refFrames,
        float unit,
        HashSet<string>? extraSkipMaterials = null)
    {
        using var writer = new StreamWriter(outputPath, false, new UTF8Encoding(false)) { NewLine = "\n" };
        WriteSmdHeader(writer, keptBones, refFrames);
        writer.WriteLine("triangles");

        foreach (var mesh in meshes)
        {
            var matName = string.IsNullOrWhiteSpace(mesh.Material?.Name) ? "material" : mesh.Material.Name!;
            if (SkippedMaterials.Contains(matName) || (extraSkipMaterials is not null && extraSkipMaterials.Contains(matName))) continue;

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
                fn = fn.LengthSquared() > 1e-12f ? Vector3.Normalize(fn) : Vector3.UnitZ;

                for (var c = 0; c < 3; c++)
                {
                    var v = indices[t + c];
                    var pos = positions[v] * unit;
                    var nrm = normals is not null && normals[v].LengthSquared() > 1e-12f ? Vector3.Normalize(normals[v]) : fn;
                    var tex = uv is not null ? new Vector2(uv[v].X, 1f - uv[v].Y) : Vector2.Zero;

                    var links = new Dictionary<int, float>();
                    for (var inf = 0; inf < mesh.MaximumWeightInfluence; inf++)
                    {
                        var wi = v * mesh.MaximumWeightInfluence + inf;
                        if (wVals is null || wi >= wVals.Count || wVals[wi] <= 0f) continue;
                        var srcBone = wBones[wi];
                        if (!oldToNew.TryGetValue(srcBone, out var dstBone)) continue;
                        links[dstBone] = links.GetValueOrDefault(dstBone) + wVals[wi];
                    }
                    if (links.Count == 0) links[0] = 1f;
                    var sum = links.Values.Sum();
                    var primary = links.MaxBy(kv => kv.Value).Key;

                    writer.Write(string.Create(
                        CultureInfo.InvariantCulture,
                        $"  {primary} {pos.X:0.######} {pos.Y:0.######} {pos.Z:0.######} {nrm.X:0.######} {nrm.Y:0.######} {nrm.Z:0.######} {tex.X:0.######} {tex.Y:0.######} {links.Count}"));
                    foreach (var (bi, bw) in links)
                        writer.Write(string.Create(CultureInfo.InvariantCulture, $" {bi} {bw / sum:0.######}"));
                    writer.WriteLine();
                }
            }
        }
        writer.WriteLine("end");
    }

    private static (Vector3 MinLocal, Vector3 MaxLocal) WriteSingleShieldSmd(
        string outputPath,
        List<BoneEntry> keptBones,
        IReadOnlyList<(Vector3 Pos, Quaternion Rot)[]> refFrames,
        float unit,
        CastModelData sh,
        int dstBone,
        Vector3 mountWp,
        Quaternion mountWr,
        Vector3 refWpCod,
        Quaternion refWrCod)
    {
        var shMin = new Vector3(float.PositiveInfinity);
        var shMax = new Vector3(float.NegativeInfinity);
        var invRefRot = Quaternion.Conjugate(refWrCod);

        using var writer = new StreamWriter(outputPath, false, new UTF8Encoding(false)) { NewLine = "\n" };
        WriteSmdHeader(writer, keptBones, refFrames);
        writer.WriteLine("triangles");

        foreach (var mesh in sh.Model.Meshes)
        {
            var matName = string.IsNullOrWhiteSpace(mesh.Material?.Name) ? "material" : mesh.Material.Name!;
            if (SkippedMaterials.Contains(matName)) continue;
            if (matName.Equals("weapon_retract_shield_kevlar", StringComparison.OrdinalIgnoreCase))
                matName = "weapon_retract_shield_kevlar_mp";

            var positions = mesh.VertexPositionBuffer.Values;
            var normals = mesh.VertexNormalBuffer?.Values;
            var uv = (mesh.GetUVLayer(0) as CastArrayProperty<Vector2>)?.Values;
            var indices = ReadIntBuffer(mesh.FaceBuffer);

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
                    var pCod = mountWp + Vector3.Transform(positions[v], mountWr);
                    var nCod = Vector3.Transform(normals is not null && normals[v].LengthSquared() > 1e-12f ? Vector3.Normalize(normals[v]) : fn, mountWr);
                    if (nCod.LengthSquared() > 1e-12f) nCod = Vector3.Normalize(nCod);

                    var pos = pCod * unit;
                    var tex = uv is not null ? new Vector2(uv[v].X, 1f - uv[v].Y) : Vector2.Zero;

                    var pLocal = Vector3.Transform(pCod - refWpCod, invRefRot) * unit;
                    shMin = Vector3.Min(shMin, pLocal);
                    shMax = Vector3.Max(shMax, pLocal);

                    writer.WriteLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"  {dstBone} {pos.X:0.######} {pos.Y:0.######} {pos.Z:0.######} {nCod.X:0.######} {nCod.Y:0.######} {nCod.Z:0.######} {tex.X:0.######} {tex.Y:0.######} 1 {dstBone} 1"));
                }
            }
        }
        writer.WriteLine("end");

        if (!float.IsFinite(shMin.X)) return (new Vector3(-12f, -3f, -24f), new Vector3(12f, 3f, 24f));
        return (shMin, shMax);
    }

    private static void WriteMountedWeaponSmd(
        string outputPath,
        List<BoneEntry> keptBones,
        IReadOnlyList<(Vector3 Pos, Quaternion Rot)[]> refFrames,
        float unit,
        CastModelData weap,
        int dstBone,
        Vector3 mountWp,
        Quaternion mountWr,
        float weapScale)
    {
        using var writer = new StreamWriter(outputPath, false, new UTF8Encoding(false)) { NewLine = "\n" };
        WriteSmdHeader(writer, keptBones, refFrames);
        writer.WriteLine("triangles");

        foreach (var mesh in weap.Model.Meshes)
        {
            var matName = string.IsNullOrWhiteSpace(mesh.Material?.Name) ? "material" : mesh.Material.Name!;
            if (SkippedMaterials.Contains(matName)) continue;

            var positions = mesh.VertexPositionBuffer.Values;
            var normals = mesh.VertexNormalBuffer?.Values;
            var uv = (mesh.GetUVLayer(0) as CastArrayProperty<Vector2>)?.Values;
            var indices = ReadIntBuffer(mesh.FaceBuffer);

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
                    var pCod = mountWp + Vector3.Transform(positions[v] * weapScale, mountWr);
                    var nCod = Vector3.Transform(normals is not null && normals[v].LengthSquared() > 1e-12f ? Vector3.Normalize(normals[v]) : fn, mountWr);
                    if (nCod.LengthSquared() > 1e-12f) nCod = Vector3.Normalize(nCod);

                    var pos = pCod * unit;
                    var tex = uv is not null ? new Vector2(uv[v].X, 1f - uv[v].Y) : Vector2.Zero;

                    writer.WriteLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"  {dstBone} {pos.X:0.######} {pos.Y:0.######} {pos.Z:0.######} {nCod.X:0.######} {nCod.Y:0.######} {nCod.Z:0.######} {tex.X:0.######} {tex.Y:0.######} 1 {dstBone} 1"));
                }
            }
        }
        writer.WriteLine("end");
    }

    private static Vector3 ComputeMuzzleAttachmentOnBone(
        CastModelData weap,
        Vector3 mountWp,
        Quaternion mountWr,
        float weapScale,
        Vector3 boneWp,
        Quaternion boneWr,
        float unit)
    {
        var flashLocal = new Vector3(42f, 0f, -2f);
        if (weap.NameToIndex.TryGetValue("tag_flash", out var flashIdx))
        {
            var (weapWp, _) = weap.ComputeWorld(
                weap.Bones.Select(b => b.LocalPos).ToArray(),
                weap.Bones.Select(b => b.LocalRot).ToArray());
            flashLocal = weapWp[flashIdx];
        }

        var muzzleWorldCod = mountWp + Vector3.Transform(flashLocal * weapScale, mountWr);
        return Vector3.Transform(muzzleWorldCod - boneWp, Quaternion.Conjugate(boneWr)) * unit;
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
        (int A, int B, int C, Vector3 N)[] tris =
        [
            (0, 2, 1, -Vector3.UnitZ), (0, 3, 2, -Vector3.UnitZ),
            (4, 5, 6, Vector3.UnitZ),  (4, 6, 7, Vector3.UnitZ),
            (0, 1, 5, -Vector3.UnitY), (0, 5, 4, -Vector3.UnitY),
            (2, 3, 7, Vector3.UnitY),  (2, 7, 6, Vector3.UnitY),
            (0, 4, 7, -Vector3.UnitX), (0, 7, 3, -Vector3.UnitX),
            (1, 2, 6, Vector3.UnitX),  (1, 6, 5, Vector3.UnitX),
        ];

        using var writer = new StreamWriter(path, false, new UTF8Encoding(false)) { NewLine = "\n" };
        writer.WriteLine("version 1");
        writer.WriteLine("nodes");
        writer.WriteLine("  0 \"static_prop\" -1");
        writer.WriteLine("end");
        writer.WriteLine("skeleton");
        writer.WriteLine("  time 0");
        writer.WriteLine("    0 0 0 0 0 0 0");
        writer.WriteLine("end");
        writer.WriteLine("triangles");
        foreach (var (a, b, d, n) in tris)
        {
            writer.WriteLine("phy");
            foreach (var idx in new[] { a, b, d })
                writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  0 {c[idx].X:0.######} {c[idx].Y:0.######} {c[idx].Z:0.######} {n.X:0.######} {n.Y:0.######} {n.Z:0.######} 0 0"));
        }
        writer.WriteLine("end");
    }

    private static void WriteSmdHeader(StreamWriter writer, List<BoneEntry> bones, IReadOnlyList<(Vector3 Pos, Quaternion Rot)[]> frames)
    {
        var prevEuler = new Vector3[bones.Count];
        var hasPrev = new bool[bones.Count];
        writer.WriteLine("version 1");
        writer.WriteLine("nodes");
        for (var i = 0; i < bones.Count; i++)
            writer.WriteLine($"  {i} \"{bones[i].Name}\" {bones[i].Parent}");
        writer.WriteLine("end");
        writer.WriteLine("skeleton");
        for (var t = 0; t < frames.Count; t++)
        {
            writer.WriteLine($"  time {t}");
            var fr = frames[t];
            for (var i = 0; i < bones.Count; i++)
            {
                var (p, r) = fr[i];
                var e = SmdAnimationExporter.ToEulerXyz(r);
                if (hasPrev[i]) e = Unwrap(e, prevEuler[i]);
                prevEuler[i] = e;
                hasPrev[i] = true;
                writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"    {i} {p.X:0.######} {p.Y:0.######} {p.Z:0.######} {e.X:0.######} {e.Y:0.######} {e.Z:0.######}"));
            }
        }
        writer.WriteLine("end");
    }

    private static void WriteSmdFrames(string path, List<BoneEntry> bones, IReadOnlyList<(Vector3 Pos, Quaternion Rot)[]> frames)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false)) { NewLine = "\n" };
        WriteSmdHeader(writer, bones, frames);
    }

    // =========================================================================
    // CAST Loading & Animation Evaluation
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
        var res = new ParsedAnim { Framerate = fps };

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

            if (!res.Tracks.TryGetValue(nm, out var ba))
            {
                ba = new BoneAnim();
                res.Tracks[nm] = ba;
            }

            if (prop is "tx" or "ty" or "tz" && cv.KeyValueBuffer is CastArrayProperty<float> fb)
            {
                var cnt = Math.Min(frames.Length, fb.Values.Count);
                if (cnt == 0) continue;
                var vals = new float[cnt];
                for (var i = 0; i < cnt; i++) vals[i] = fb.Values[i];
                var ft = new FloatTrack(frames[..cnt], vals, mode);
                if (prop == "tx") ba.Tx = ft;
                else if (prop == "ty") ba.Ty = ft;
                else ba.Tz = ft;
            }
            else if (prop == "rq" && cv.KeyValueBuffer is CastArrayProperty<Vector4> qb)
            {
                var cnt = Math.Min(frames.Length, qb.Values.Count);
                if (cnt == 0) continue;
                var vals = new Quaternion[cnt];
                for (var i = 0; i < cnt; i++)
                {
                    var v = qb.Values[i];
                    vals[i] = NormQ(new Quaternion(v.X, v.Y, v.Z, v.W));
                }
                ba.Rq = new QuatTrack(frames[..cnt], vals, mode);
            }
        }

        res.FirstFrame = float.IsFinite(minF) ? (int)MathF.Round(minF) : 0;
        res.LastFrame = float.IsFinite(maxF) ? (int)MathF.Round(maxF) : 0;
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
        HashSet<string>? skipBones,
        Vector3[] lp,
        Quaternion[] lr,
        bool forceLocalTx = false)
    {
        for (var i = 0; i < rig.Bones.Count; i++)
        {
            var nm = rig.Bones[i].Name;
            if (skipBones is not null && skipBones.Contains(nm)) continue;
            if (!anim.Tracks.TryGetValue(nm, out var ba)) continue;

            var p = lp[i];
            if (forceLocalTx
                && nm.Equals("j_wristshield", StringComparison.OrdinalIgnoreCase)
                && ba.Tx is null && ba.Ty is null && ba.Tz is null)
            {
                p = Vector3.Zero;
            }
            if (ba.Tx is not null) p.X = (!forceLocalTx && ba.Tx.Mode == "relative") || ba.Tx.Mode == "additive" ? p.X + ba.Tx.Sample(frame) : ba.Tx.Sample(frame);
            if (ba.Ty is not null) p.Y = (!forceLocalTx && ba.Ty.Mode == "relative") || ba.Ty.Mode == "additive" ? p.Y + ba.Ty.Sample(frame) : ba.Ty.Sample(frame);
            if (ba.Tz is not null) p.Z = (!forceLocalTx && ba.Tz.Mode == "relative") || ba.Tz.Mode == "additive" ? p.Z + ba.Tz.Sample(frame) : ba.Tz.Sample(frame);
            lp[i] = p;

            if (ba.Rq is not null)
            {
                var q = ba.Rq.Sample(frame);
                lr[i] = forceAbsRot || ba.Rq.Mode == "absolute" || (forceLocalTx && ba.Rq.Mode == "relative") ? q : NormQ(lr[i] * q);
            }
        }
    }

    private static int[] ReadIntBuffer(CastProperty prop) => prop switch
    {
        CastArrayProperty<int> ia => ia.Values.ToArray(),
        CastArrayProperty<uint> ua => ua.Values.Select(v => (int)v).ToArray(),
        CastArrayProperty<ushort> sa => sa.Values.Select(v => (int)v).ToArray(),
        CastArrayProperty<byte> ba => ba.Values.Select(v => (int)v).ToArray(),
        _ => throw new NotSupportedException($"Unsupported Cast buffer type: {prop.GetType().Name}"),
    };

    private static IEnumerable<CastNode> DescendantsAndSelf(CastNode node)
    {
        yield return node;
        if (node.Children is null) yield break;
        foreach (var child in node.Children)
        {
            foreach (var d in DescendantsAndSelf(child))
                yield return d;
        }
    }

    private static Quaternion NormQ(Quaternion q)
    {
        var len = q.LengthSquared();
        if (!float.IsFinite(len) || len < 1e-12f) return Quaternion.Identity;
        return Quaternion.Normalize(q);
    }

    private static Vector3 Unwrap(Vector3 v, Vector3 p) => new(
        UnwrapAxis(v.X, p.X),
        UnwrapAxis(v.Y, p.Y),
        UnwrapAxis(v.Z, p.Z));

    private static float UnwrapAxis(float v, float p)
    {
        while (v - p > MathF.PI) v -= TwoPi;
        while (v - p < -MathF.PI) v += TwoPi;
        return v;
    }
}

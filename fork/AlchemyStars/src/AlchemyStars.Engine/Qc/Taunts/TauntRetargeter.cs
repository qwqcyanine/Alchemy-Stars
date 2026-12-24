using System.Numerics;
using Cast.NET;
using Cast.NET.Nodes;

namespace AlchemyStars.Engine;

public readonly record struct TauntClipTiming(
    int FrameCount,
    float Framerate,
    float DurationSeconds,
    float EaseInSeconds,
    float LerpPeakSeconds,
    float EaseOutSeconds,
    string? SoundNotetrack);

/// <summary>
/// Pure-C# CoD CAST -> GMod Source SMD retargeter for:
/// - 1P GCAL gestures (c_arms skeleton, exact palm-plane finger alignment, non-stretching arm placement, notetrack timings)
/// - 3P DynaBase/ActMod taunts (official 60-bone ValveBiped m_anm.mdl, absolute 3P rotations, upright spine delta, palm-plane limbs)
/// </summary>
public static class TauntRetargeter
{
    private const float CmToInch = 1f / 2.54f;
    private static readonly Quaternion RotCodToSmd = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2f);

    private readonly record struct BoneMapEntry(
        string TargetBone,
        string SourceBone,
        string? TargetChild,
        string? SourceChild,
        Vector3 HintSrc,
        Vector3 HintTgt);

    public sealed class CastRig
    {
        public string[] Names { get; }
        public int[] Parents { get; }
        public Vector3[] LocalPos { get; }
        public Quaternion[] LocalRot { get; }
        public Dictionary<string, int> NameToIndex { get; }

        public CastRig(string[] names, int[] parents, Vector3[] localPos, Quaternion[] localRot)
        {
            Names = names;
            Parents = parents;
            LocalPos = localPos;
            LocalRot = localRot;
            NameToIndex = new Dictionary<string, int>(names.Length, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < names.Length; i++)
                NameToIndex[names[i]] = i;
        }

        public static CastRig Load(string modelCastPath)
        {
            var cast = CastReader.Load(modelCastPath);
            var bones = cast.RootNodes
                .SelectMany(DescendantsAndSelf)
                .OfType<SkeletonNode>()
                .First()
                .Children
                .OfType<BoneNode>()
                .ToArray();

            var names = new string[bones.Length];
            var parents = new int[bones.Length];
            var pos = new Vector3[bones.Length];
            var rot = new Quaternion[bones.Length];

            for (var i = 0; i < bones.Length; i++)
            {
                names[i] = bones[i].Name ?? $"bone_{i}";
                parents[i] = bones[i].ParentIndex;
                pos[i] = bones[i].LocalPosition;
                rot[i] = NormalizeOrIdentity(bones[i].LocalRotation);
            }

            return new CastRig(names, parents, pos, rot);
        }

        public (Vector3[] WorldPos, Quaternion[] WorldRot) ComputeWorld(Vector3[] localPos, Quaternion[] localRot)
        {
            var wp = new Vector3[Names.Length];
            var wr = new Quaternion[Names.Length];
            var done = new bool[Names.Length];

            void Eval(int idx)
            {
                if (done[idx]) return;
                var p = Parents[idx];
                if (p < 0 || p >= Names.Length)
                {
                    wp[idx] = localPos[idx];
                    wr[idx] = localRot[idx];
                }
                else
                {
                    Eval(p);
                    wp[idx] = wp[p] + Vector3.Transform(localPos[idx], wr[p]);
                    wr[idx] = Quaternion.Normalize(wr[p] * localRot[idx]);
                }
                done[idx] = true;
            }

            for (var i = 0; i < Names.Length; i++)
                Eval(i);

            return (wp, wr);
        }
    }

    private sealed class FloatTrack
    {
        public float[] Frames { get; }
        public float[] Values { get; }
        public string Mode { get; }

        public FloatTrack(float[] frames, float[] values, string mode)
        {
            Frames = frames;
            Values = values;
            Mode = mode;
        }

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

    private sealed class QuatTrack
    {
        public float[] Frames { get; }
        public Quaternion[] Values { get; }
        public string Mode { get; }

        public QuatTrack(float[] frames, Quaternion[] values, string mode)
        {
            Frames = frames;
            Values = values;
            Mode = mode;
        }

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

    private sealed class ParsedCastAnim
    {
        public float Framerate { get; init; } = 30f;
        public int FirstFrame { get; init; }
        public int LastFrame { get; init; }
        public Dictionary<string, FloatTrack> Tx { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, FloatTrack> Ty { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, FloatTrack> Tz { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, QuatTrack> Rq { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<float>> Notetracks { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static ParsedCastAnim LoadCastAnimation(string animCastPath, bool forceAbsoluteRotations)
    {
        var cast = CastReader.Load(animCastPath);
        var anim = cast.RootNodes.SelectMany(DescendantsAndSelf).OfType<AnimationNode>().FirstOrDefault()
            ?? throw new InvalidDataException($"No AnimationNode found in '{animCastPath}'.");

        var fps = float.IsFinite(anim.Framerate) && anim.Framerate > 0 ? anim.Framerate : 30f;
        var minFrame = float.PositiveInfinity;
        var maxFrame = float.NegativeInfinity;
        var result = new ParsedCastAnim { Framerate = fps };

        foreach (var curve in anim.EnumerateCurves())
        {
            var nodeName = curve.NodeName;
            var prop = curve.KeyPropertyName;
            if (string.IsNullOrEmpty(nodeName) || string.IsNullOrEmpty(prop)) continue;

            var frames = curve.EnumerateKeyFrames().ToArray();
            if (frames.Length == 0) continue;
            if (frames[0] < minFrame) minFrame = frames[0];
            if (frames[^1] > maxFrame) maxFrame = frames[^1];

            var mode = (curve.Mode ?? "relative").ToLowerInvariant();

            if (prop is "tx" or "ty" or "tz" && curve.KeyValueBuffer is CastArrayProperty<float> floatBuf)
            {
                var count = Math.Min(frames.Length, floatBuf.Values.Count);
                if (count == 0) continue;
                var fArr = count == frames.Length ? frames : frames[..count];
                var vArr = new float[count];
                for (var i = 0; i < count; i++) vArr[i] = floatBuf.Values[i];
                var track = new FloatTrack(fArr, vArr, mode);
                if (prop == "tx") result.Tx[nodeName] = track;
                else if (prop == "ty") result.Ty[nodeName] = track;
                else result.Tz[nodeName] = track;
            }
            else if (prop == "rq" && curve.KeyValueBuffer is CastArrayProperty<Vector4> vecBuf)
            {
                var count = Math.Min(frames.Length, vecBuf.Values.Count);
                if (count == 0) continue;
                var fArr = count == frames.Length ? frames : frames[..count];
                var qArr = new Quaternion[count];
                for (var i = 0; i < count; i++)
                {
                    var v = vecBuf.Values[i];
                    qArr[i] = NormalizeOrIdentity(new Quaternion(v.X, v.Y, v.Z, v.W));
                }
                result.Rq[nodeName] = new QuatTrack(fArr, qArr, forceAbsoluteRotations ? "absolute" : mode);
            }
        }

        foreach (var note in anim.Children.OfType<NotificationTrackNode>())
        {
            if (string.IsNullOrWhiteSpace(note.Name)) continue;
            var keyFrames = note.EnumerateKeyFrames().ToList();
            if (keyFrames.Count > 0)
                result.Notetracks[note.Name] = keyFrames;
        }

        var first = float.IsFinite(minFrame) ? (int)MathF.Floor(minFrame) : 0;
        var last = float.IsFinite(maxFrame) ? (int)MathF.Ceiling(maxFrame) : 0;
        return new ParsedCastAnim
        {
            Framerate = fps,
            FirstFrame = first,
            LastFrame = Math.Max(first, last),
        }.CopyTracksFrom(result);
    }

    private static ParsedCastAnim CopyTracksFrom(this ParsedCastAnim dst, ParsedCastAnim src)
    {
        foreach (var kv in src.Tx) dst.Tx[kv.Key] = kv.Value;
        foreach (var kv in src.Ty) dst.Ty[kv.Key] = kv.Value;
        foreach (var kv in src.Tz) dst.Tz[kv.Key] = kv.Value;
        foreach (var kv in src.Rq) dst.Rq[kv.Key] = kv.Value;
        foreach (var kv in src.Notetracks) dst.Notetracks[kv.Key] = kv.Value;
        return dst;
    }

    public static TauntClipTiming Retarget1pGesture(
        CastRig srcRig,
        TauntSkeleton tgtSkel,
        string animCastPath,
        string outputSmdPath,
        string handMode = "left")
    {
        var (srcRestWorldPos, srcRestWorldRot) = srcRig.ComputeWorld(srcRig.LocalPos, srcRig.LocalRot);
        var originCm = srcRig.NameToIndex.TryGetValue("tag_view", out var tvIdx)
            ? srcRestWorldPos[tvIdx]
            : new Vector3(0f, 0f, 163.37f);

        var srcSmdPos = new Dictionary<string, Vector3>(srcRig.Names.Length, StringComparer.OrdinalIgnoreCase);
        var srcSmdRot = new Dictionary<string, Quaternion>(srcRig.Names.Length, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < srcRig.Names.Length; i++)
        {
            var (p, r) = CodWorldToSmd(srcRestWorldPos[i], srcRestWorldRot[i], originCm);
            srcSmdPos[srcRig.Names[i]] = p;
            srcSmdRot[srcRig.Names[i]] = r;
        }

        var tgtPos = new Dictionary<string, Vector3>(tgtSkel.Nodes.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var n in tgtSkel.Nodes)
            tgtPos[n.Name] = tgtSkel.WorldPos[n.Index];

        var mapping = new List<BoneMapEntry>();
        mapping.AddRange(BuildArmMapping(srcSmdPos, tgtPos, "L"));
        mapping.AddRange(BuildArmMapping(srcSmdPos, tgtPos, "R"));
        var offsets = ComputeBoneOffsets(srcSmdPos, srcSmdRot, tgtSkel, mapping);

        var anim = LoadCastAnimation(animCastPath, forceAbsoluteRotations: false);
        var frameCount = Math.Max(1, anim.LastFrame - anim.FirstFrame + 1);
        var frames = new List<(Vector3 Pos, Quaternion Rot)[]>(frameCount);

        var spineIdx = tgtSkel.NameToIndex.GetValueOrDefault("ValveBiped.Bip01_Spine4", 0);
        var lUaIdx = tgtSkel.NameToIndex.GetValueOrDefault("ValveBiped.Bip01_L_UpperArm", -1);
        var lFaIdx = tgtSkel.NameToIndex.GetValueOrDefault("ValveBiped.Bip01_L_Forearm", -1);
        var lHaIdx = tgtSkel.NameToIndex.GetValueOrDefault("ValveBiped.Bip01_L_Hand", -1);
        var rUaIdx = tgtSkel.NameToIndex.GetValueOrDefault("ValveBiped.Bip01_R_UpperArm", -1);
        var rFaIdx = tgtSkel.NameToIndex.GetValueOrDefault("ValveBiped.Bip01_R_Forearm", -1);
        var rHaIdx = tgtSkel.NameToIndex.GetValueOrDefault("ValveBiped.Bip01_R_Hand", -1);

        var frameLocalPos = new Vector3[srcRig.Names.Length];
        var frameLocalRot = new Quaternion[srcRig.Names.Length];

        for (var f = anim.FirstFrame; f <= anim.LastFrame; f++)
        {
            EvaluateCastFrame(srcRig, anim, f, frameLocalPos, frameLocalRot);
            var (wp, wr) = srcRig.ComputeWorld(frameLocalPos, frameLocalRot);

            var desiredRot = new Dictionary<int, Quaternion>();
            var desiredPos = new Dictionary<int, Vector3> { [spineIdx] = new(0f, 0f, -6f) };
            Vector3? leftHandCodPos = null;
            Vector3? rightHandCodPos = null;

            foreach (var (tIdx, (sIdx, rOff)) in offsets)
            {
                var (pSmd, rSmd) = CodWorldToSmd(wp[sIdx], wr[sIdx], originCm);
                desiredRot[tIdx] = Quaternion.Normalize(rSmd * rOff);
                if (tIdx == lHaIdx) leftHandCodPos = pSmd;
                else if (tIdx == rHaIdx) rightHandCodPos = pSmd;
            }

            ApplyWristTwist(tgtSkel, desiredRot);

            // Preserve exact c_arms UpperArm->Forearm->Hand bone lengths while placing Hand at exact CoD eye-space pos.
            if (leftHandCodPos is { } lh && lUaIdx >= 0 && lFaIdx >= 0 && lHaIdx >= 0
                && desiredRot.TryGetValue(lUaIdx, out var lUaR) && desiredRot.TryGetValue(lFaIdx, out var lFaR))
            {
                var span = Vector3.Transform(tgtSkel.LocalPos[lFaIdx], lUaR) + Vector3.Transform(tgtSkel.LocalPos[lHaIdx], lFaR);
                desiredPos[lUaIdx] = lh - span;
            }

            if (handMode is "right" or "both" && rightHandCodPos is { } rh && rUaIdx >= 0 && rFaIdx >= 0 && rHaIdx >= 0
                && desiredRot.TryGetValue(rUaIdx, out var rUaR) && desiredRot.TryGetValue(rFaIdx, out var rFaR))
            {
                var span = Vector3.Transform(tgtSkel.LocalPos[rFaIdx], rUaR) + Vector3.Transform(tgtSkel.LocalPos[rHaIdx], rFaR);
                desiredPos[rUaIdx] = rh - span;
            }

            frames.Add(SolveFrameLocalPose(tgtSkel, desiredRot, desiredPos));
        }

        tgtSkel.WriteSmd(outputSmdPath, frames);
        return Build1pTiming(anim, frameCount);
    }

    public static TauntClipTiming Retarget3pTaunt(
        CastRig srcRig,
        TauntSkeleton tgtSkel,
        string animCastPath,
        string outputSmdPath)
    {
        var (srcRestWorldPos, srcRestWorldRot) = srcRig.ComputeWorld(srcRig.LocalPos, srcRig.LocalRot);
        var originCm = Vector3.Zero;

        var srcSmdPos = new Dictionary<string, Vector3>(srcRig.Names.Length, StringComparer.OrdinalIgnoreCase);
        var srcSmdRot = new Dictionary<string, Quaternion>(srcRig.Names.Length, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < srcRig.Names.Length; i++)
        {
            var (p, r) = CodWorldToSmd(srcRestWorldPos[i], srcRestWorldRot[i], originCm);
            srcSmdPos[srcRig.Names[i]] = p;
            srcSmdRot[srcRig.Names[i]] = r;
        }

        var tgtPos = new Dictionary<string, Vector3>(tgtSkel.Nodes.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var n in tgtSkel.Nodes)
            tgtPos[n.Name] = tgtSkel.WorldPos[n.Index];

        var hipSideSrc = Vector3.Normalize(srcSmdPos["j_hip_le"] - srcSmdPos["j_hip_ri"]);
        var hipSideTgt = Vector3.Normalize(tgtPos["ValveBiped.Bip01_L_Thigh"] - tgtPos["ValveBiped.Bip01_R_Thigh"]);
        var up = Vector3.UnitZ;

        var mapping = new List<BoneMapEntry>
        {
            // Pure rest-pose delta for spine/pelvis/head chain (preserves ValveBiped natural upright posture!)
            new("ValveBiped.Bip01_Pelvis", "j_mainroot", null, null, hipSideSrc, hipSideTgt),
            new("ValveBiped.Bip01_Spine", "j_spinelower", null, null, hipSideSrc, hipSideTgt),
            new("ValveBiped.Bip01_Spine1", "j_spineupper", null, null, hipSideSrc, hipSideTgt),
            new("ValveBiped.Bip01_Spine2", "j_spineupper", null, null, hipSideSrc, hipSideTgt),
            new("ValveBiped.Bip01_Spine4", "j_spine4", null, null, hipSideSrc, hipSideTgt),
            new("ValveBiped.Bip01_Neck1", "j_neck", null, null, hipSideSrc, hipSideTgt),
            new("ValveBiped.Bip01_Head1", "j_head", null, null, hipSideSrc, hipSideTgt),
            // Left leg
            new("ValveBiped.Bip01_L_Thigh", "j_hip_le", "ValveBiped.Bip01_L_Calf", "j_knee_le", hipSideSrc, hipSideTgt),
            new("ValveBiped.Bip01_L_Calf", "j_knee_le", "ValveBiped.Bip01_L_Foot", "j_ankle_le", hipSideSrc, hipSideTgt),
            new("ValveBiped.Bip01_L_Foot", "j_ankle_le", "ValveBiped.Bip01_L_Toe0", "j_ball_le", up, up),
            new("ValveBiped.Bip01_L_Toe0", "j_ball_le", null, null, up, up),
            // Right leg
            new("ValveBiped.Bip01_R_Thigh", "j_hip_ri", "ValveBiped.Bip01_R_Calf", "j_knee_ri", hipSideSrc, hipSideTgt),
            new("ValveBiped.Bip01_R_Calf", "j_knee_ri", "ValveBiped.Bip01_R_Foot", "j_ankle_ri", hipSideSrc, hipSideTgt),
            new("ValveBiped.Bip01_R_Foot", "j_ankle_ri", "ValveBiped.Bip01_R_Toe0", "j_ball_ri", up, up),
            new("ValveBiped.Bip01_R_Toe0", "j_ball_ri", null, null, up, up),
        };
        mapping.AddRange(BuildArmMapping(srcSmdPos, tgtPos, "L"));
        mapping.AddRange(BuildArmMapping(srcSmdPos, tgtPos, "R"));

        var offsets = ComputeBoneOffsets(srcSmdPos, srcSmdRot, tgtSkel, mapping);

        var pelvisIdx = tgtSkel.NameToIndex["ValveBiped.Bip01_Pelvis"];
        var tgtPelvisZ = tgtSkel.WorldPos[pelvisIdx].Z;
        var srcPelvisZ = srcSmdPos["j_mainroot"].Z;
        var heightScale = srcPelvisZ > 1f ? tgtPelvisZ / srcPelvisZ : 1f;

        // IW7 3P XAnim rotation curves are absolute parent-local quaternions.
        var anim = LoadCastAnimation(animCastPath, forceAbsoluteRotations: true);
        var frameCount = Math.Max(1, anim.LastFrame - anim.FirstFrame + 1);
        var frames = new List<(Vector3 Pos, Quaternion Rot)[]>(frameCount);

        var frameLocalPos = new Vector3[srcRig.Names.Length];
        var frameLocalRot = new Quaternion[srcRig.Names.Length];

        for (var f = anim.FirstFrame; f <= anim.LastFrame; f++)
        {
            EvaluateCastFrame(srcRig, anim, f, frameLocalPos, frameLocalRot);
            var (wp, wr) = srcRig.ComputeWorld(frameLocalPos, frameLocalRot);

            var desiredRot = new Dictionary<int, Quaternion>();
            var desiredPos = new Dictionary<int, Vector3>();

            foreach (var (tIdx, (sIdx, rOff)) in offsets)
            {
                var (pSmd, rSmd) = CodWorldToSmd(wp[sIdx], wr[sIdx], originCm);
                desiredRot[tIdx] = Quaternion.Normalize(rSmd * rOff);
                if (tIdx == pelvisIdx)
                    desiredPos[tIdx] = pSmd * heightScale;
            }

            ApplyWristTwist(tgtSkel, desiredRot);
            frames.Add(SolveFrameLocalPose(tgtSkel, desiredRot, desiredPos));
        }

        tgtSkel.WriteSmd(outputSmdPath, frames);
        var dur = MathF.Max(0.1f, (frameCount - 1) / anim.Framerate);
        return new TauntClipTiming(frameCount, anim.Framerate, dur, 0.2f, dur, 0.2f, null);
    }

    private static TauntClipTiming Build1pTiming(ParsedCastAnim anim, int frameCount)
    {
        var fps = anim.Framerate;
        var endFrame = anim.Notetracks.TryGetValue("end", out var endList) && endList.Count > 0
            ? endList[0]
            : Math.Max(1, frameCount - 1);
        var duration = MathF.Max(0.2f, endFrame / fps);

        var blendInFrame = anim.Notetracks.TryGetValue("gesture_blend_in", out var bi) && bi.Count > 0 ? bi[0] : 5f;
        var blendOutStart = anim.Notetracks.TryGetValue("gesture_blend_out_start", out var bos) && bos.Count > 0
            ? bos[0]
            : MathF.Max(blendInFrame + 4f, endFrame - 12f);
        var blendOutEnd = anim.Notetracks.TryGetValue("gesture_blend_out_end", out var boe) && boe.Count > 0
            ? boe[0]
            : MathF.Min(endFrame, blendOutStart + 9f);

        // Start blending out 3 frames early with OutQuad so the hand returns while still moving (zero tail pause).
        var easeIn = Math.Clamp((blendInFrame / fps) * 0.7f, 0.12f, 0.24f);
        var lerpPeak = Math.Clamp((blendOutStart - 3f) / fps, easeIn + 0.1f, duration - 0.15f);
        var easeOut = Math.Clamp((blendOutEnd - blendOutStart) / fps * 0.85f, 0.20f, 0.32f);

        var soundNote = anim.Notetracks.Keys
            .FirstOrDefault(k => k.StartsWith("ps_", StringComparison.OrdinalIgnoreCase)
                || k.Contains("foley", StringComparison.OrdinalIgnoreCase));

        return new TauntClipTiming(frameCount, fps, duration, easeIn, lerpPeak, easeOut, soundNote);
    }

    private static void EvaluateCastFrame(
        CastRig rig,
        ParsedCastAnim anim,
        float frame,
        Vector3[] outPos,
        Quaternion[] outRot)
    {
        for (var i = 0; i < rig.Names.Length; i++)
        {
            var name = rig.Names[i];
            var baseP = rig.LocalPos[i];
            var baseR = rig.LocalRot[i];

            var x = baseP.X;
            var y = baseP.Y;
            var z = baseP.Z;

            if (anim.Tx.TryGetValue(name, out var tx))
                x = tx.Mode == "absolute" ? tx.Sample(frame) : baseP.X + tx.Sample(frame);
            if (anim.Ty.TryGetValue(name, out var ty))
                y = ty.Mode == "absolute" ? ty.Sample(frame) : baseP.Y + ty.Sample(frame);
            if (anim.Tz.TryGetValue(name, out var tz))
                z = tz.Mode == "absolute" ? tz.Sample(frame) : baseP.Z + tz.Sample(frame);

            var q = baseR;
            if (anim.Rq.TryGetValue(name, out var rq))
            {
                var sampled = rq.Sample(frame);
                q = rq.Mode == "absolute"
                    ? sampled
                    : Quaternion.Normalize(baseR * sampled);
            }

            outPos[i] = new Vector3(x, y, z);
            outRot[i] = q;
        }
    }

    private static (Vector3 Pos, Quaternion Rot) CodWorldToSmd(Vector3 posCm, Quaternion rot, Vector3 originCm)
    {
        var pIn = Vector3.Transform((posCm - originCm) * CmToInch, RotCodToSmd);
        var rSmd = Quaternion.Normalize(RotCodToSmd * rot);
        return (pIn, rSmd);
    }

    private static Vector3 ComputePalmNormal(
        Dictionary<string, Vector3> posMap,
        string hand,
        string idx1,
        string mid1,
        string pnk1)
    {
        var vFwd = Vector3.Normalize(posMap[mid1] - posMap[hand]);
        var vSide = Vector3.Normalize(posMap[idx1] - posMap[pnk1]);
        return Vector3.Normalize(Vector3.Cross(vFwd, vSide));
    }

    private static List<BoneMapEntry> BuildArmMapping(
        Dictionary<string, Vector3> srcPos,
        Dictionary<string, Vector3> tgtPos,
        string side)
    {
        var cs = side == "L" ? "le" : "ri";
        var vs = side;
        var up = Vector3.UnitZ;

        var hasPalmSrc = srcPos.ContainsKey($"j_wrist_{cs}") && srcPos.ContainsKey($"j_index_{cs}_1")
            && srcPos.ContainsKey($"j_mid_{cs}_1") && srcPos.ContainsKey($"j_pinky_{cs}_1");
        var hasPalmTgt = tgtPos.ContainsKey($"ValveBiped.Bip01_{vs}_Hand") && tgtPos.ContainsKey($"ValveBiped.Bip01_{vs}_Finger1")
            && tgtPos.ContainsKey($"ValveBiped.Bip01_{vs}_Finger2") && tgtPos.ContainsKey($"ValveBiped.Bip01_{vs}_Finger4");

        var palmSrc = hasPalmSrc
            ? ComputePalmNormal(srcPos, $"j_wrist_{cs}", $"j_index_{cs}_1", $"j_mid_{cs}_1", $"j_pinky_{cs}_1")
            : up;
        var palmTgt = hasPalmTgt
            ? ComputePalmNormal(tgtPos, $"ValveBiped.Bip01_{vs}_Hand", $"ValveBiped.Bip01_{vs}_Finger1", $"ValveBiped.Bip01_{vs}_Finger2", $"ValveBiped.Bip01_{vs}_Finger4")
            : up;

        return
        [
            new($"ValveBiped.Bip01_{vs}_Clavicle", $"j_clavicle_{cs}", $"ValveBiped.Bip01_{vs}_UpperArm", $"j_shoulder_{cs}", up, up),
            new($"ValveBiped.Bip01_{vs}_UpperArm", $"j_shoulder_{cs}", $"ValveBiped.Bip01_{vs}_Forearm", $"j_elbow_{cs}", up, up),
            new($"ValveBiped.Bip01_{vs}_Forearm", $"j_elbow_{cs}", $"ValveBiped.Bip01_{vs}_Hand", $"j_wrist_{cs}", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{vs}_Hand", $"j_wrist_{cs}", $"ValveBiped.Bip01_{vs}_Finger2", $"j_mid_{cs}_1", palmSrc, palmTgt),
            // Thumb
            new($"ValveBiped.Bip01_{vs}_Finger0", $"j_thumb_{cs}_1", $"ValveBiped.Bip01_{vs}_Finger01", $"j_thumb_{cs}_2", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{vs}_Finger01", $"j_thumb_{cs}_2", $"ValveBiped.Bip01_{vs}_Finger02", $"j_thumb_{cs}_3", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{vs}_Finger02", $"j_thumb_{cs}_3", null, null, palmSrc, palmTgt),
            // Index
            new($"ValveBiped.Bip01_{vs}_Finger1", $"j_index_{cs}_1", $"ValveBiped.Bip01_{vs}_Finger11", $"j_index_{cs}_2", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{vs}_Finger11", $"j_index_{cs}_2", $"ValveBiped.Bip01_{vs}_Finger12", $"j_index_{cs}_3", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{vs}_Finger12", $"j_index_{cs}_3", null, null, palmSrc, palmTgt),
            // Middle
            new($"ValveBiped.Bip01_{vs}_Finger2", $"j_mid_{cs}_1", $"ValveBiped.Bip01_{vs}_Finger21", $"j_mid_{cs}_2", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{vs}_Finger21", $"j_mid_{cs}_2", $"ValveBiped.Bip01_{vs}_Finger22", $"j_mid_{cs}_3", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{vs}_Finger22", $"j_mid_{cs}_3", null, null, palmSrc, palmTgt),
            // Ring
            new($"ValveBiped.Bip01_{vs}_Finger3", $"j_ring_{cs}_1", $"ValveBiped.Bip01_{vs}_Finger31", $"j_ring_{cs}_2", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{vs}_Finger31", $"j_ring_{cs}_2", $"ValveBiped.Bip01_{vs}_Finger32", $"j_ring_{cs}_3", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{vs}_Finger32", $"j_ring_{cs}_3", null, null, palmSrc, palmTgt),
            // Pinky
            new($"ValveBiped.Bip01_{vs}_Finger4", $"j_pinky_{cs}_1", $"ValveBiped.Bip01_{vs}_Finger41", $"j_pinky_{cs}_2", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{vs}_Finger41", $"j_pinky_{cs}_2", $"ValveBiped.Bip01_{vs}_Finger42", $"j_pinky_{cs}_3", palmSrc, palmTgt),
            new($"ValveBiped.Bip01_{vs}_Finger42", $"j_pinky_{cs}_3", null, null, palmSrc, palmTgt),
        ];
    }

    private static Dictionary<int, (int SourceIndex, Quaternion Offset)> ComputeBoneOffsets(
        Dictionary<string, Vector3> srcPos,
        Dictionary<string, Quaternion> srcRot,
        TauntSkeleton tgtSkel,
        List<BoneMapEntry> mapping)
    {
        var srcNameToIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var idxCounter = 0;
        foreach (var k in srcPos.Keys)
            srcNameToIdx[k] = idxCounter++;

        var result = new Dictionary<int, (int SourceIndex, Quaternion Offset)>();
        var alignCache = new Dictionary<int, Quaternion>();

        foreach (var entry in mapping)
        {
            if (!tgtSkel.NameToIndex.TryGetValue(entry.TargetBone, out var tIdx)) continue;
            if (!srcRot.TryGetValue(entry.SourceBone, out var rSrcRest)) continue;

            var rTgtRest = tgtSkel.WorldRot[tIdx];
            Quaternion? poseAlign = null;

            if (entry.TargetChild is not null && entry.SourceChild is not null
                && tgtSkel.NameToIndex.TryGetValue(entry.TargetChild, out var tcIdx)
                && srcPos.TryGetValue(entry.SourceChild, out var scPos)
                && srcPos.TryGetValue(entry.SourceBone, out var sPos))
            {
                var vTgt = tgtSkel.WorldPos[tcIdx] - tgtSkel.WorldPos[tIdx];
                var vSrc = scPos - sPos;
                if (vTgt.LengthSquared() > 1e-8f && vSrc.LengthSquared() > 1e-8f)
                {
                    var fTgt = OrthoFrameToQuaternion(vTgt, entry.HintTgt);
                    var fSrc = OrthoFrameToQuaternion(vSrc, entry.HintSrc);
                    poseAlign = Quaternion.Normalize(fSrc * Quaternion.Conjugate(fTgt));
                }
            }

            if (poseAlign is null)
            {
                var pIdx = tgtSkel.Nodes[tIdx].ParentIndex;
                if (pIdx >= 0 && alignCache.TryGetValue(pIdx, out var parentAlign))
                    poseAlign = parentAlign;
            }

            var finalAlign = poseAlign ?? Quaternion.Identity;
            alignCache[tIdx] = finalAlign;

            var rOff = Quaternion.Normalize(Quaternion.Conjugate(rSrcRest) * finalAlign * rTgtRest);
            result[tIdx] = (srcNameToIdx[entry.SourceBone], rOff);
        }

        return result;
    }

    private static Quaternion OrthoFrameToQuaternion(Vector3 primary, Vector3 hint)
    {
        var x = Vector3.Normalize(primary);
        var h = Vector3.Normalize(hint);
        if (MathF.Abs(Vector3.Dot(x, h)) > 0.98f)
            h = MathF.Abs(x.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX;
        var z = Vector3.Normalize(Vector3.Cross(x, h));
        var y = Vector3.Normalize(Vector3.Cross(z, x));

        // System.Numerics uses row-vector Matrix4x4: rows (x, y, z) map UnitX->x, UnitY->y, UnitZ->z.
        var m = new Matrix4x4(
            x.X, x.Y, x.Z, 0f,
            y.X, y.Y, y.Z, 0f,
            z.X, z.Y, z.Z, 0f,
            0f, 0f, 0f, 1f);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
    }

    private static void ApplyWristTwist(TauntSkeleton tgtSkel, Dictionary<int, Quaternion> desiredRot)
    {
        foreach (var side in new[] { "L", "R" })
        {
            if (!tgtSkel.NameToIndex.TryGetValue($"ValveBiped.Bip01_{side}_Forearm", out var faIdx)) continue;
            if (!tgtSkel.NameToIndex.TryGetValue($"ValveBiped.Bip01_{side}_Hand", out var haIdx)) continue;
            if (!desiredRot.TryGetValue(faIdx, out var qFa)) continue;
            if (!desiredRot.TryGetValue(haIdx, out var qHa)) continue;

            var restFa = tgtSkel.WorldRot[faIdx];
            var restHa = tgtSkel.WorldRot[haIdx];
            var haToFaRest = Quaternion.Normalize(Quaternion.Conjugate(restHa) * restFa);
            var qHaAligned = Quaternion.Normalize(qHa * haToFaRest);
            if (Quaternion.Dot(qFa, qHaAligned) < 0f)
                qHaAligned = -qHaAligned;

            foreach (var (helperName, factor) in new[] { ($"ValveBiped.Bip01_{side}_Ulna", 0.5f), ($"ValveBiped.Bip01_{side}_Wrist", 0.75f) })
            {
                if (!tgtSkel.NameToIndex.TryGetValue(helperName, out var hIdx)) continue;
                var hOffset = Quaternion.Normalize(Quaternion.Conjugate(restFa) * tgtSkel.WorldRot[hIdx]);
                var qMid = Quaternion.Slerp(qFa, qHaAligned, factor);
                desiredRot[hIdx] = Quaternion.Normalize(qMid * hOffset);
            }
        }
    }

    private static (Vector3 Pos, Quaternion Rot)[] SolveFrameLocalPose(
        TauntSkeleton tgtSkel,
        Dictionary<int, Quaternion> desiredRot,
        Dictionary<int, Vector3> desiredPos)
    {
        var count = tgtSkel.Nodes.Count;
        var solvedWp = new Vector3[count];
        var solvedWr = new Quaternion[count];
        var localOut = new (Vector3 Pos, Quaternion Rot)[count];

        for (var i = 0; i < count; i++)
        {
            var parent = tgtSkel.Nodes[i].ParentIndex;
            var restLp = tgtSkel.LocalPos[i];
            var restLr = tgtSkel.LocalRot[i];

            if (parent < 0)
            {
                var wp = desiredPos.TryGetValue(i, out var dp) ? dp : tgtSkel.WorldPos[i];
                var wr = desiredRot.TryGetValue(i, out var dr) ? dr : tgtSkel.WorldRot[i];
                solvedWp[i] = wp;
                solvedWr[i] = wr;
                localOut[i] = (wp, wr);
            }
            else
            {
                var pp = solvedWp[parent];
                var pr = solvedWr[parent];
                var prInv = Quaternion.Conjugate(pr);

                Vector3 lp, wp;
                if (desiredPos.TryGetValue(i, out var dp))
                {
                    wp = dp;
                    lp = Vector3.Transform(wp - pp, prInv);
                }
                else
                {
                    lp = restLp;
                    wp = pp + Vector3.Transform(lp, pr);
                }

                Quaternion lr, wr;
                if (desiredRot.TryGetValue(i, out var dr))
                {
                    wr = dr;
                    lr = Quaternion.Normalize(prInv * wr);
                }
                else
                {
                    lr = restLr;
                    wr = Quaternion.Normalize(pr * lr);
                }

                solvedWp[i] = wp;
                solvedWr[i] = wr;
                localOut[i] = (lp, lr);
            }
        }

        return localOut;
    }

    private static Quaternion NormalizeOrIdentity(Quaternion q)
    {
        var lenSq = q.LengthSquared();
        return lenSq > 1e-8f ? Quaternion.Normalize(q) : Quaternion.Identity;
    }

    private static IEnumerable<CastNode> DescendantsAndSelf(CastNode node)
    {
        yield return node;
        foreach (var child in node.Children)
        {
            foreach (var d in DescendantsAndSelf(child))
                yield return d;
        }
    }
}

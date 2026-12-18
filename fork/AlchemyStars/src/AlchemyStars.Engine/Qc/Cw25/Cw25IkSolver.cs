using System.Numerics;
using Alchemist.InverseKinematics;
using Alchemist.UI;
using RedFox.Graphics3D;
using RedFox.Graphics3D.Skeletal;

namespace AlchemyStars.Engine;

/// <summary>
/// Ground-truth idle grip calibration for CW 2.5 dual-hand IK solving.
/// Stores each wrist's rest FK offset relative to its base weapon IK locator (<c>tag_ik_loc_le</c> / <c>tag_ik_loc_ri</c>)
/// expressed in <c>tag_weapon</c> local space at frame 0 of <c>idle</c>.
/// </summary>
internal sealed record Cw25IkReference(
    string WeaponBoneName,
    string BaseLeftTargetName,
    string BaseRightTargetName,
    Vector3 LeftWristToBaseIkInWeapon,
    Vector3 RightWristToBaseIkInWeapon);

/// <summary>
/// Dual-hand hybrid IK &amp; finger-pose weight solver for CW 2.5 weapon animations.
/// Combines authored CoD notetracks (<c>ik_*</c>, <c>fingers_*</c>, <c>ik_fingers_*</c>) with idle-calibrated
/// weapon-space FK excursion envelopes so every special-IK reload (right-hand bullpup reloads, split-phase tube-shotgun
/// <c>reload_loop</c>, one-sided/mislabeled notetracks, and un-notetracked foregrip <c>*_grip</c> bakes) transitions cleanly.
/// </summary>
internal static class Cw25IkSolver
{
    private const float ExcursionOnGripCm = 1.4f;
    private const float ExcursionOffGripCm = 4.8f;
    private const float BoundaryOnGripCm = 2.2f;

    /// <summary>Captures the ground-truth FK wrist-to-IK-tag offsets from frame 0 of <paramref name="idleCastFile"/>.</summary>
    public static Cw25IkReference CaptureIdleReference(SkeletonMergePlan plan, string idleCastFile, float fps = 30f)
    {
        var job = new AnimationExportJob(idleCastFile, "cw25_idle_ref", Path.GetTempPath(), fps,
            EnableLeftHandIk: false, EnableRightHandIk: false);
        var fkIdle = AnimationConverter.Bake(plan, AnimationExportEngine.ToCompatibilityAnimation(job),
            new IKSettings(), new IKSettings(), false, false);

        var skel = plan.Skeleton;
        skel.InitializeAnimationTransforms();
        var trackByName = fkIdle.Targets.ToDictionary(t => t.BoneName, StringComparer.OrdinalIgnoreCase);
        foreach (var bone in skel.Bones)
        {
            if (bone.Name is not null && trackByName.TryGetValue(bone.Name, out var tr))
            {
                if (tr.TranslationFrameCount > 0) bone.LocalTranslation = tr.SampleTranslation(0);
                if (tr.RotationFrameCount > 0) bone.LocalRotation = NormalizeSafe(tr.SampleRotation(0));
            }
        }
        skel.Update();

        var weaponBone = FindBone(skel, "tag_weapon") ?? skel.Bones[0];
        var leftWrist = FindBone(skel, "j_wrist_le");
        var rightWrist = FindBone(skel, "j_wrist_ri");
        var baseLeftIk = FindBone(skel, "tag_ik_loc_le") ?? weaponBone;
        var baseRightIk = FindBone(skel, "tag_ik_loc_ri") ?? weaponBone;

        var invWeaponRot = Quaternion.Inverse(NormalizeSafe(weaponBone.WorldRotation));
        var leftOffset = leftWrist is not null
            ? Vector3.Transform(leftWrist.WorldTranslation - baseLeftIk.WorldTranslation, invWeaponRot)
            : Vector3.Zero;
        var rightOffset = rightWrist is not null
            ? Vector3.Transform(rightWrist.WorldTranslation - baseRightIk.WorldTranslation, invWeaponRot)
            : Vector3.Zero;

        return new Cw25IkReference(
            WeaponBoneName: weaponBone.Name!,
            BaseLeftTargetName: baseLeftIk.Name!,
            BaseRightTargetName: baseRightIk.Name!,
            LeftWristToBaseIkInWeapon: leftOffset,
            RightWristToBaseIkInWeapon: rightOffset);
    }

    /// <summary>Builds the <c>customIkWeights</c> callback passed into <see cref="AnimationConverter.Bake"/>.</summary>
    public static Action<Skeleton, AnimationPlayer, IKTwoBoneSolver?, IKTwoBoneSolver?, SkeletonAnimationSampler?, SkeletonAnimationSampler?>
        CreateCallback(Cw25IkReference reference, string sequenceName, bool isForegrip) =>
        (skeleton, player, lSolver, rSolver, plSampler, prSampler) =>
            SolveWeights(reference, sequenceName, isForegrip, skeleton, player, lSolver, rSolver, plSampler, prSampler);

    public static void SolveWeights(
        Cw25IkReference reference,
        string sequenceName,
        bool isForegrip,
        Skeleton skeleton,
        AnimationPlayer player,
        IKTwoBoneSolver? lSolver,
        IKTwoBoneSolver? rSolver,
        SkeletonAnimationSampler? plSampler,
        SkeletonAnimationSampler? prSampler)
    {
        var nFrames = Math.Max(1, (int)MathF.Ceiling(player.FrameCount));
        if (nFrames <= 1) return;

        var allowFkAutoRelease = AllowsFkRelease(sequenceName);
        var weaponBone = FindBone(skeleton, reference.WeaponBoneName) ?? skeleton.Bones[0];
        var baseLeftIk = FindBone(skeleton, reference.BaseLeftTargetName) ?? weaponBone;
        var baseRightIk = FindBone(skeleton, reference.BaseRightTargetName) ?? weaponBone;

        // Identify synthetic foregrip _iktarget override layers (single-bone frame-0 override on tag_ik_loc_le)
        // so pure-FK excursion always measures against the weapon's true base handguard tag_ik_loc_le!
        var fkLayers = player.Layers
            .Where(l => !ReferenceEquals(l, plSampler) && !ReferenceEquals(l, prSampler) && !IsSyntheticGripTargetLayer(l))
            .ToArray();

        var leftExcursion = new float[nFrames];
        var rightExcursion = new float[nFrames];

        for (var f = 0; f < nFrames; f++)
        {
            skeleton.InitializeAnimationTransforms();
            foreach (var layer in fkLayers)
                layer.Update(f, AnimationSampleType.AbsoluteFrameTime);
            NormalizeSkeleton(skeleton);
            skeleton.Update();

            var invWeapQ = Quaternion.Inverse(NormalizeSafe(weaponBone.WorldRotation));
            if (lSolver is not null)
            {
                var relL = Vector3.Transform(lSolver.EndBone.WorldTranslation - baseLeftIk.WorldTranslation, invWeapQ);
                leftExcursion[f] = Vector3.Distance(relL, reference.LeftWristToBaseIkInWeapon);
            }
            if (rSolver is not null)
            {
                var relR = Vector3.Transform(rSolver.EndBone.WorldTranslation - baseRightIk.WorldTranslation, invWeapQ);
                rightExcursion[f] = Vector3.Distance(relR, reference.RightWristToBaseIkInWeapon);
            }
        }

        float[]? finalLeft = null;
        if (lSolver is not null && lSolver.MoverWeights.Count == 0)
        {
            finalLeft = BuildHandWeights(lSolver.Weights, leftExcursion, nFrames, allowFkAutoRelease,
                minReleaseFrames: isForegrip ? 7 : 5,
                minReturnFrames: isForegrip ? 13 : 10);
            ReplaceWeights(lSolver.Weights, finalLeft);
        }

        float[]? finalRight = null;
        if (rSolver is not null && rSolver.MoverWeights.Count == 0)
        {
            finalRight = BuildHandWeights(rSolver.Weights, rightExcursion, nFrames, allowFkAutoRelease,
                minReleaseFrames: 5,
                minReturnFrames: 9);
            ReplaceWeights(rSolver.Weights, finalRight);
        }

        if (plSampler is not null && finalLeft is not null)
        {
            var fingerWeights = BuildFingerWeights(plSampler.Weights, finalLeft, nFrames);
            ReplaceWeights(plSampler.Weights, fingerWeights);
        }

        if (prSampler is not null && finalRight is not null)
        {
            var fingerWeights = BuildFingerWeights(prSampler.Weights, finalRight, nFrames);
            ReplaceWeights(prSampler.Weights, fingerWeights);
        }
    }

    internal static float[] BuildHandWeights(
        List<AnimationKeyFrame<float, float>> authoredKeys,
        float[] excursionCm,
        int nFrames,
        bool allowFkAutoRelease,
        int minReleaseFrames,
        int minReturnFrames)
    {
        var maxExcursion = 0f;
        for (var i = 0; i < nFrames; i++)
            if (excursionCm[i] > maxExcursion) maxExcursion = excursionCm[i];

        var repairedKeys = RepairAuthoredKeys(authoredKeys, excursionCm, maxExcursion, nFrames, minReturnFrames);
        var noteCurve = EvaluateKeyCurve(repairedKeys, nFrames, defaultWeight: 1f);

        var combined = new float[nFrames];
        var handActuallyLeaves = allowFkAutoRelease && maxExcursion > 2.2f;
        for (var f = 0; f < nFrames; f++)
        {
            var w = noteCurve[f];
            if (handActuallyLeaves)
            {
                var t = Math.Clamp((excursionCm[f] - ExcursionOnGripCm) / (ExcursionOffGripCm - ExcursionOnGripCm), 0f, 1f);
                var wFk = 1f - t * t * (3f - 2f * t);
                w = MathF.Min(w, wFk);
            }
            combined[f] = Math.Clamp(w, 0f, 1f);
        }

        return SlewSmoothCurve(combined, excursionCm, minReleaseFrames, minReturnFrames);
    }

    private static List<AnimationKeyFrame<float, float>> RepairAuthoredKeys(
        List<AnimationKeyFrame<float, float>> rawKeys,
        float[] excursionCm,
        float maxExcursion,
        int nFrames,
        int minReturnFrames)
    {
        if (rawKeys.Count == 0) return [];

        var keys = new List<AnimationKeyFrame<float, float>>(rawKeys.Count + 4);
        foreach (var k in rawKeys)
            keys.Add(new(Math.Clamp(k.Frame, 0f, nFrames - 1), Math.Clamp(k.Value, 0f, 1f)));

        // Case A: Bogus typoed ik_in track on a hand that never leaves the grip in FK (e.g. g18_reload right_hand).
        var hasZero = keys.Any(k => k.Value < 0.5f);
        var firstIsZeroLate = keys[0].Value < 0.5f && keys[0].Frame >= 4f;
        if (firstIsZeroLate && maxExcursion < BoundaryOnGripCm)
            return [];

        // Case B: Missing leading ik_out (only trailing ik_in_start=0 -> ik_in_end=1 authored, e.g. m1_reload right_hand):
        // without repair, GetWeight clamps frames 0..firstFrame to 0.0 even while holding the weapon at frame 0.
        if (firstIsZeroLate && excursionCm[0] < BoundaryOnGripCm)
        {
            var leaveFrame = 0;
            while (leaveFrame < (int)keys[0].Frame && leaveFrame < nFrames && excursionCm[leaveFrame] < BoundaryOnGripCm)
                leaveFrame++;
            var outStart = Math.Max(0, leaveFrame - 2);
            var outEnd = Math.Min((int)keys[0].Frame, outStart + 4);
            keys.Insert(0, new(outEnd, 0f));
            keys.Insert(0, new(outStart, 1f));
            if (outStart > 0)
                keys.Insert(0, new(0f, 1f));
        }

        // Case C: Missing trailing ik_in (ik_out drops to 0 and never returns, or ik_in_end omitted:
        // fhr40_reload_empty, g18_reload left_hand, revolver_reload right_hand, lockon_reload_fast).
        // Only repair when the FK hand actually returned to the grip by the final frame (preserves reload_start -> 0!).
        if (hasZero && keys[^1].Value < 0.5f && excursionCm[^1] < BoundaryOnGripCm)
        {
            var lastOffFrame = nFrames - 1;
            while (lastOffFrame > (int)keys[^1].Frame && excursionCm[lastOffFrame] < BoundaryOnGripCm)
                lastOffFrame--;
            var inStart = Math.Max((int)keys[^1].Frame, Math.Min(lastOffFrame, nFrames - 1 - minReturnFrames));
            var inEnd = nFrames - 1;
            if (inStart > keys[^1].Frame + 0.5f)
                keys.Add(new(inStart, 0f));
            keys.Add(new(inEnd, 1f));
        }

        // Case D: Widen overly tight (1-4 frame) final ik_in return ramps into the available post-reload settle tail.
        if (keys.Count >= 2 && keys[^1].Value > 0.9f && keys[^2].Value < 0.1f && excursionCm[^1] < BoundaryOnGripCm)
        {
            var inStart = keys[^2].Frame;
            var inEnd = keys[^1].Frame;
            var maxEnd = MathF.Max(inEnd, nFrames - 3f);
            var desiredEnd = MathF.Min(maxEnd, inStart + minReturnFrames);
            if (desiredEnd > inEnd + 0.5f)
                keys[^1] = new(desiredEnd, 1f);
        }

        return keys.OrderBy(k => k.Frame).ToList();
    }

    private static float[] BuildFingerWeights(
        List<AnimationKeyFrame<float, float>> authoredFingerKeys,
        float[] wristIkWeights,
        int nFrames)
    {
        var result = new float[nFrames];
        if (authoredFingerKeys.Count == 0)
        {
            Array.Copy(wristIkWeights, result, nFrames);
            return result;
        }

        var raw = EvaluateKeyCurve(authoredFingerKeys, nFrames, defaultWeight: 1f);
        for (var f = 0; f < nFrames; f++)
            result[f] = MathF.Min(Math.Clamp(raw[f], 0f, 1f), wristIkWeights[f]);
        return result;
    }

    private static float[] EvaluateKeyCurve(List<AnimationKeyFrame<float, float>> keys, int nFrames, float defaultWeight)
    {
        var curve = new float[nFrames];
        if (keys.Count == 0)
        {
            Array.Fill(curve, defaultWeight);
            return curve;
        }

        // Expand linear segments with smoothstep easing before sampling.
        var cursor = 0;
        for (var f = 0; f < nFrames; f++)
        {
            var (i0, i1) = AnimationKeyFrameHelper.GetFramePairIndex(keys, f, 0f, cursor);
            if (i0 == -1)
            {
                curve[f] = defaultWeight;
            }
            else if (i0 == i1 || MathF.Abs(keys[i1].Frame - keys[i0].Frame) < 1e-4f)
            {
                curve[f] = keys[i0].Value;
                cursor = i0;
            }
            else
            {
                var k0 = keys[i0];
                var k1 = keys[i1];
                var t = Math.Clamp((f - k0.Frame) / (k1.Frame - k0.Frame), 0f, 1f);
                var s = t * t * (3f - 2f * t);
                curve[f] = k0.Value + (k1.Value - k0.Value) * s;
                cursor = i0;
            }
        }
        return curve;
    }

    /// <summary>
    /// Enforces minimum release and return ramp durations so neither IK disengagement nor foregrip re-attachment
    /// can snap across 1-2 frames, while preserving exact boundary states at frame 0 and frame N-1.
    /// </summary>
    private static float[] SlewSmoothCurve(float[] raw, float[] excursionCm, int minReleaseFrames, int minReturnFrames)
    {
        var n = raw.Length;
        if (n <= 2) return raw;

        var maxDropPerFrame = 1f / Math.Max(2, minReleaseFrames);
        var maxRisePerFrame = 1f / Math.Max(2, minReturnFrames);

        // Forward pass: cap rate of rise (0 -> 1 return to grip) and rate of drop.
        var fwd = (float[])raw.Clone();
        for (var i = 1; i < n; i++)
        {
            var prev = fwd[i - 1];
            if (fwd[i] > prev + maxRisePerFrame)
                fwd[i] = prev + maxRisePerFrame;
        }

        // Backward pass: anticipate upcoming IK drops (1 -> 0 release) smoothly before the hand jerks away,
        // and ensure return ramps reach 1.0 by frame N-1 when the hand ends on the grip.
        var outCurve = (float[])fwd.Clone();
        if (excursionCm[^1] < ExcursionOnGripCm && raw[^1] > 0.85f)
            outCurve[^1] = 1f;
        if (excursionCm[0] < ExcursionOnGripCm && raw[0] > 0.85f)
            outCurve[0] = 1f;

        for (var i = n - 2; i >= 0; i--)
        {
            var next = outCurve[i + 1];
            // If next frame dropped toward 0, smoothly lead into the drop rather than stepping in 1 frame.
            if (outCurve[i] > next + maxDropPerFrame)
                outCurve[i] = next + maxDropPerFrame;
            // If end is pinned to 1.0 on grip, prevent forward rise cap from leaving final frame < 1.0.
            if (outCurve[^1] >= 0.99f && raw[i] > outCurve[i])
                outCurve[i] = MathF.Min(raw[i], MathF.Max(outCurve[i], next - maxRisePerFrame));
        }

        // Apply a light [0.25, 0.5, 0.25] C1 rounding kernel on interior transition frames (0 < w < 1).
        var smoothed = (float[])outCurve.Clone();
        for (var i = 1; i < n - 1; i++)
        {
            if (outCurve[i] > 0.001f && outCurve[i] < 0.999f)
                smoothed[i] = 0.25f * outCurve[i - 1] + 0.5f * outCurve[i] + 0.25f * outCurve[i + 1];
        }
        return smoothed;
    }

    private static bool AllowsFkRelease(string sequenceName)
    {
        if (string.IsNullOrEmpty(sequenceName)) return true;
        var s = sequenceName.ToLowerInvariant();
        if (s is "idle" or "idle_grip" or "idle_ar" or "idle_ar_grip" or "idle_shotty" or "idle_shotty_grip" or "gl_idle")
            return false;
        if (s.StartsWith("ads_up", StringComparison.Ordinal) || s.StartsWith("ads_down", StringComparison.Ordinal) || s.StartsWith("gl_ads_", StringComparison.Ordinal))
            return false;
        if (s.StartsWith("fire", StringComparison.Ordinal) || s == "gl_fire")
            return false;
        return true;
    }

    private static bool IsSyntheticGripTargetLayer(AnimationSampler layer) =>
        layer is SkeletonAnimationSampler { Animation: SkeletonAnimation skelAnim }
        && skelAnim.Targets.Count == 1
        && string.Equals(skelAnim.Targets[0].BoneName, "tag_ik_loc_le", StringComparison.OrdinalIgnoreCase)
        && skelAnim.GetAnimationFrameCount() <= 2;

    private static void ReplaceWeights(List<AnimationKeyFrame<float, float>> target, float[] perFrame)
    {
        target.Clear();
        for (var f = 0; f < perFrame.Length; f++)
            target.Add(new(f, perFrame[f]));
    }

    private static SkeletonBone? FindBone(Skeleton skeleton, string name) =>
        skeleton.Bones.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));

    private static void NormalizeSkeleton(Skeleton skeleton)
    {
        foreach (var bone in skeleton.Bones)
            bone.LocalRotation = NormalizeSafe(bone.LocalRotation);
    }

    private static Quaternion NormalizeSafe(Quaternion q) =>
        q.LengthSquared() < 1e-12f ? Quaternion.Identity : Quaternion.Normalize(q);
}

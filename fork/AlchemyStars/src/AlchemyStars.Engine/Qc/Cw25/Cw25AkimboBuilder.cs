using System.Numerics;
using System.Text;
using Alchemist.UI;
using RedFox.Graphics3D;
using RedFox.Graphics3D.Skeletal;

namespace AlchemyStars.Engine;

/// <summary>Compiled dual-wield (Akimbo) viewmodel metadata emitted alongside a CW 2.5 weapon.</summary>
public sealed record Cw25AkimboSpec(
    string ViewModel,
    string Mode,
    string QcFile,
    float ReloadTime,
    float ReloadHalt,
    float DrawTime,
    bool IsIdenticalPair,
    bool HasSwitchAnim,
    float SwitchDuration,
    IReadOnlyDictionary<string, (int Frames, int? MagFrame, string Body)> Sequences);

public static partial class QcProjectGenerator
{
    /// <summary>
    /// Builds a standalone dual-wield viewmodel (<c>weapon_viewmodel_akimbo.qc</c> -> <c>v_&lt;weaponName&gt;_akimbo.mdl</c>)
    /// from either dedicated split models (<c>*akimbol*</c> + <c>*akimbor*</c>, e.g. Type-2 / R-VN) or identical dual copies
    /// of the primary weapon model when paired <c>*_l / *_r</c> (or <c>*_lhand / *_rhand</c>) clips are present (7 IW7 pistols + M.2187).
    /// </summary>
    internal static Cw25AkimboSpec? TryGenerateCw25Akimbo(
        QcProjectRequest request,
        ModelPartSpec hands,
        ModelPartSpec weapon,
        Dictionary<string, string> clips,
        Cw25Traits traits,
        string output,
        string staging,
        string modelDirectory,
        string weaponName,
        string materials,
        string common,
        VmtEnvmapStyle envStyle,
        Vector3 viewOrigin,
        List<string> notes)
    {
        string? PickClip(params string[] keys)
        {
            foreach (var k in keys)
                if (Find(clips, k) is { } hit) return hit;
            return null;
        }

        var idleL = PickClip("akimbo_idle_l", "idle_akimbo_l", "idle_lhand", "idle_l");
        var idleR = PickClip("akimbo_idle_r", "idle_akimbo_r", "idle_rhand", "idle_r");
        if (idleL is null || idleR is null) return null;

        var weaponDir = Path.GetDirectoryName(weapon.FilePath);
        var modelsRoot = weaponDir is not null ? Directory.GetParent(weaponDir)?.FullName : null;
        string? leftCast = null, rightCast = null;
        if (!string.IsNullOrEmpty(modelsRoot) && Directory.Exists(modelsRoot))
        {
            leftCast = Directory.GetFiles(modelsRoot, "*akimbol*_LOD0.cast", SearchOption.AllDirectories)
                .OrderBy(p => p.Length).FirstOrDefault();
            rightCast = Directory.GetFiles(modelsRoot, "*akimbor*_LOD0.cast", SearchOption.AllDirectories)
                .OrderBy(p => p.Length).FirstOrDefault();
        }

        var isIdenticalPair = leftCast is null || rightCast is null;
        if (isIdenticalPair)
        {
            if (!traits.AkimboAttachment && traits.AltMode is not (Iw7AltModeKind.AkimboSplit or Iw7AltModeKind.AkimboMelee))
                return null;
            leftCast = weapon.FilePath;
            rightCast = weapon.FilePath;
        }

        var fireL = PickClip("akimbo_fire_l", "fire_akimbo_l", "fire_lhand", "fire_l", "fire_fire_l");
        var fireR = PickClip("akimbo_fire_r", "fire_akimbo_r", "fire_rhand", "fire_r", "fire_fire_r");
        var meleeL = PickClip("melee_charge_l", "akimbo_melee_l");
        var meleeR = PickClip("melee_charge_r", "akimbo_melee_r");

        string mode;
        if (fireL is not null && fireR is not null) mode = "shoot";
        else if (meleeL is not null && meleeR is not null) mode = "melee";
        else return null;

        var reloadL = PickClip("akimbo_reload_l", "reload_akimbo_l", "reload_lhand", "reload_l");
        var reloadR = PickClip("akimbo_reload_r", "reload_akimbo_r", "reload_rhand", "reload_r");
        var reloadFastL = PickClip("reload_fast_akimbo_l", "reload_fast_lhand", "reload_l_fast");
        var reloadFastR = PickClip("reload_fast_akimbo_r", "reload_fast_rhand", "reload_r_fast");
        var rechamL = PickClip("rechamber_lhand", "rechamber_l");
        var rechamR = PickClip("rechamber_rhand", "rechamber_r");
        var raiseL = PickClip("akimbo_raise_l", "raise_akimbo_l", "raise_lhand", "raise_l", "pullout_l");
        var raiseR = PickClip("akimbo_raise_r", "raise_akimbo_r", "raise_rhand", "raise_r", "pullout_r");
        var dropL = PickClip("akimbo_drop_l", "drop_akimbo_l", "drop_lhand", "drop_l", "putaway_l");
        var dropR = PickClip("akimbo_drop_r", "drop_akimbo_r", "drop_rhand", "drop_r", "putaway_r");
        var switchL = PickClip("akimbo_switch_l");
        var switchR = PickClip("akimbo_switch_r");

        if (!isIdenticalPair && request.ConvertMaterials)
        {
            var matOut = Path.Combine(output, "materials", materials.Replace('/', Path.DirectorySeparatorChar));
            CodMaterialConverter.Convert([leftCast!, rightCast!], matOut, materials, envStyle, request.MaterialMaxSize, surfaceGgx: request.SurfaceGgx);
        }

        var handsPart = new Part { FilePath = hands.FilePath, Type = PartType.ViewHands };
        var leftPart = new Part { FilePath = leftCast!, Type = PartType.Weapon, ParentBoneTag = "tag_weapon" };
        var rightPart = new Part { FilePath = rightCast!, Type = PartType.Weapon, ParentBoneTag = "tag_weapon" };

        var leftPlan = SkeletonMergePlan.Build([handsPart, leftPart], false);
        var rightPlan = SkeletonMergePlan.Build([handsPart, rightPart], false);
        var finalPlan = SkeletonMergePlan.BuildAttachedDual(handsPart, leftPart, rightPart, "tag_weapon_left", "tag_weapon_right");

        var akimboMerged = Path.Combine(staging, "akimbo_merged.cast");
        MayaCastPackage.SaveModel(akimboMerged, finalPlan, AnimationConverter.TranslatorFactory);

        var handsMeshCount = MeshCount(hands.FilePath);
        var leftMeshCount = MeshCount(leftCast!);
        var rightMeshCount = MeshCount(rightCast!);

        // Hide folded backup sights / optic rails / cosmetic charms / sling straps / spare reload mags on akimbo guns.
        var akimboExclude = SubtreeBones(finalPlan.Skeleton, new HashSet<string>(
            ["tag_sight_off", "tag_sight_off2", "tag_sight_off__left", "tag_sight_off2__left",
             "tag_sight_off__right", "tag_sight_off2__right", "tag_rail__left", "tag_rail__right",
             "j_rail_rot__left", "j_rail_rot__right", "tag_cosmetic", "tag_cosmetic__left", "tag_cosmetic__right"],
            StringComparer.OrdinalIgnoreCase));
        foreach (var bone in finalPlan.Skeleton.Bones)
        {
            if (bone.Name is { } bn && bn.Contains("_strap_", StringComparison.OrdinalIgnoreCase))
                akimboExclude.Add(bn);
        }

        Func<IReadOnlySet<string>, bool> meshFilter = bones => !IsLaserRail(bones) && !IsCosmeticTestCharm(bones) && !IsSlingStrap(bones);
        SmdModelExporter.Save(Path.Combine(output, "meshes", "akimbo_left.smd"), akimboMerged, finalPlan.Skeleton, Inches,
            skipMeshes: handsMeshCount, takeMeshes: leftMeshCount, meshFilter: meshFilter, excludeTriangleBones: akimboExclude);
        SmdModelExporter.Save(Path.Combine(output, "meshes", "akimbo_right.smd"), akimboMerged, finalPlan.Skeleton, Inches,
            skipMeshes: handsMeshCount + leftMeshCount, takeMeshes: rightMeshCount, meshFilter: meshFilter, excludeTriangleBones: akimboExclude);

        var meshesQc = new StringBuilder();
        meshesQc.AppendLine("$bodygroup \"akimbo_left\"\n{\n\tstudio \"meshes/akimbo_left.smd\"\n}");
        meshesQc.AppendLine("$bodygroup \"akimbo_right\"\n{\n\tstudio \"meshes/akimbo_right.smd\"\n}");
        if (request.IncludeHands && File.Exists(Path.Combine(output, "meshes", "hands.smd")))
            meshesQc.AppendLine("$bodygroup \"hands\"\n{\n\tstudio \"meshes/hands.smd\"\n\tblank\n}");
        File.WriteAllText(Path.Combine(output, "meshes_akimbo.qc"), meshesQc.ToString());

        // Drop leg bones and unweighted leaf helper tags on the split halves so every surviving bone's parent survives
        // and total bone count stays comfortably below studiomdl's 256-bone limit.
        var essentialTags = new HashSet<string>(
            ["tag_weapon_left", "tag_weapon_right", "tag_flash__left", "tag_flash__right",
             "tag_rvn_shock__left", "tag_rvn_shock__right", "tag_camera", "tag_playerhelmet"],
            StringComparer.OrdinalIgnoreCase);

        static bool IsPrunableHelperTag(string n, HashSet<string> essential)
        {
            if (essential.Contains(n)) return false;
            if (!(n.EndsWith("__left", StringComparison.OrdinalIgnoreCase) || n.EndsWith("__right", StringComparison.OrdinalIgnoreCase)))
                return false;
            return n.StartsWith("tag_", StringComparison.OrdinalIgnoreCase)
                || n.Contains("_strap_", StringComparison.OrdinalIgnoreCase);
        }

        var droppedSet = new HashSet<int>();
        foreach (var b in finalPlan.Skeleton.Bones)
            if (IsLegBone(b)) droppedSet.Add(b.Index);

        // Iteratively prune leaf helper tags (bottom-up) so we never orphan a surviving child bone.
        bool changed;
        do
        {
            changed = false;
            foreach (var b in finalPlan.Skeleton.Bones)
            {
                if (droppedSet.Contains(b.Index)) continue;
                var n = b.Name ?? "";
                if (!IsPrunableHelperTag(n, essentialTags)) continue;
                var hasLiveChild = finalPlan.Skeleton.Bones.Any(c => !droppedSet.Contains(c.Index) && ReferenceEquals(c.Parent, b));
                if (!hasLiveChild)
                {
                    droppedSet.Add(b.Index);
                    changed = true;
                }
            }
        } while (changed);

        var akimboBones = finalPlan.Skeleton.Bones.Where(b => !droppedSet.Contains(b.Index)).ToArray();
        var akimboBoneNames = akimboBones.Select(b => b.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var bonesText = new StringBuilder(DefineBones(akimboBones, null, -viewOrigin));
        var keepBones = new[]
        {
            "tag_weapon_left", "tag_weapon_right", "tag_flash__left", "tag_flash__right",
            "tag_rvn_shock__left", "tag_rvn_shock__right", "j_mag2__left", "j_mag2__right"
        }.Where(akimboBoneNames.Contains);
        bonesText.Append("\n// Bonemerge targets\n").Append(Bonemerges(keepBones));
        File.WriteAllText(Path.Combine(output, "bones_akimbo.qci"), bonesText.ToString());

        var attachText = new StringBuilder();
        var rootName = akimboBones[0].Name!;
        string PickBone(params string[] cands) => cands.FirstOrDefault(akimboBoneNames.Contains) ?? rootName;
        attachText.AppendLine($"$attachment \"muzzle\" \"{PickBone("tag_flash__right", "j_gun__right")}\" 0 0 0 rotate 0 0 0");
        attachText.AppendLine($"$attachment \"muzzle_l\" \"{PickBone("tag_flash__left", "tag_rvn_shock__left", "j_gun__left")}\" 0 0 0 rotate 0 0 0");
        attachText.AppendLine($"$attachment \"muzzle_r\" \"{PickBone("tag_flash__right", "tag_rvn_shock__right", "j_gun__right")}\" 0 0 0 rotate 0 0 0");
        attachText.AppendLine($"$attachment \"camera\" \"{PickBone("tag_camera", "tag_playerhelmet")}\" 0 0 0 rotate 0 0 0");
        File.WriteAllText(Path.Combine(output, "attachments_akimbo.qc"), attachText.ToString());

        SkeletonAnimation BakeSide(SkeletonMergePlan sidePlan, string clipPath)
        {
            var job = new AnimationExportJob(clipPath, Path.GetFileNameWithoutExtension(clipPath), staging, Fps,
                EnableLeftHandIk: false, EnableRightHandIk: false);
            return AnimationConverter.Bake(sidePlan, AnimationExportEngine.ToCompatibilityAnimation(job),
                AnimationExportEngine.ToIkSettings(LeftIk, ""), AnimationExportEngine.ToIkSettings(RightIk, ""),
                false, false);
        }

        static SkeletonBone FindBone(Skeleton s, string name) =>
            s.Bones.First(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));

        static void SampleClip(SkeletonAnimation clip, int frame)
        {
            var s = clip.Skeleton!;
            s.InitializeAnimationTransforms();
            for (var i = 0; i < s.Bones.Count; i++)
            {
                s.Bones[i].LocalTranslation = clip.Targets[i].SampleTranslation(frame);
                s.Bones[i].LocalRotation = Quaternion.Normalize(clip.Targets[i].SampleRotation(frame));
            }
            s.Update();
        }

        static void SolveMountBone(SkeletonBone target, SkeletonBone desired)
        {
            var inv = Quaternion.Inverse(target.Parent!.WorldRotation);
            target.LocalTranslation = Vector3.Transform(desired.WorldTranslation - target.Parent.WorldTranslation, inv);
            target.LocalRotation = Quaternion.Normalize(inv * desired.WorldRotation);
        }

        var bakedCache = new Dictionary<string, SkeletonAnimation>(StringComparer.OrdinalIgnoreCase);
        SkeletonAnimation GetBaked(string sideKey, SkeletonMergePlan sidePlan, string clipPath)
        {
            var key = sideKey + "|" + clipPath;
            if (!bakedCache.TryGetValue(key, out var hit))
                bakedCache[key] = hit = BakeSide(sidePlan, clipPath);
            return hit;
        }

        var skeleton = finalPlan.Skeleton;
        var leftMountBone = FindBone(skeleton, "tag_weapon_left");
        var rightMountBone = FindBone(skeleton, "tag_weapon_right");
        var srcLeftMount = FindBone(leftPlan.Skeleton, "tag_weapon");
        var srcRightMount = FindBone(rightPlan.Skeleton, "tag_weapon");
        var handsIndices = finalPlan.Sources[0].BoneMap;
        var leftSrcMap = leftPlan.Sources[1].BoneMap;
        var leftDstMap = finalPlan.Sources[1].BoneMap;
        var leftDstSet = leftDstMap.ToHashSet();
        var rightSrcMap = rightPlan.Sources[1].BoneMap;
        var rightDstMap = finalPlan.Sources[2].BoneMap;
        var rightDstSet = rightDstMap.ToHashSet();

        var handSourceMap = handsIndices.Select(idx =>
        {
            var b = skeleton.Bones[idx];
            var isLeft = DualWieldEngine.IsLeft(b.Name!);
            var srcPlan = isLeft ? leftPlan : rightPlan;
            var srcBone = srcPlan.Skeleton.Bones.FirstOrDefault(sb => string.Equals(sb.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return (Dst: b, Src: srcBone);
        }).ToArray();

        int ComposeDual(string seqName, string leftPath, string rightPath, bool loopLeft, bool loopRight)
        {
            var leftClip = GetBaked("L", leftPlan, leftPath);
            var rightClip = GetBaked("R", rightPlan, rightPath);
            var leftCount = Math.Max(1, (int)leftClip.GetAnimationFrameCount());
            var rightCount = Math.Max(1, (int)rightClip.GetAnimationFrameCount());
            var total = Math.Max(leftCount, rightCount);

            var composed = new SkeletonAnimation(seqName, skeleton)
            {
                Framerate = Fps,
                TransformType = TransformType.Absolute
            };

            for (var frame = 0; frame < total; frame++)
            {
                var lf = loopLeft ? frame % leftCount : Math.Min(frame, leftCount - 1);
                var rf = loopRight ? frame % rightCount : Math.Min(frame, rightCount - 1);
                SampleClip(leftClip, lf);
                SampleClip(rightClip, rf);

                skeleton.InitializeAnimationTransforms();
                foreach (var (dst, src) in handSourceMap)
                {
                    if (src is null) continue;
                    dst.LocalTranslation = src.LocalTranslation;
                    dst.LocalRotation = src.LocalRotation;
                }
                for (var i = 0; i < leftDstMap.Length; i++)
                {
                    var dst = skeleton.Bones[leftDstMap[i]];
                    if (dst.Parent is null || !leftDstSet.Contains(dst.Parent.Index)) continue;
                    dst.LocalTranslation = leftPlan.Skeleton.Bones[leftSrcMap[i]].LocalTranslation;
                    dst.LocalRotation = leftPlan.Skeleton.Bones[leftSrcMap[i]].LocalRotation;
                }
                for (var i = 0; i < rightDstMap.Length; i++)
                {
                    var dst = skeleton.Bones[rightDstMap[i]];
                    if (dst.Parent is null || !rightDstSet.Contains(dst.Parent.Index)) continue;
                    dst.LocalTranslation = rightPlan.Skeleton.Bones[rightSrcMap[i]].LocalTranslation;
                    dst.LocalRotation = rightPlan.Skeleton.Bones[rightSrcMap[i]].LocalRotation;
                }
                skeleton.Update();
                SolveMountBone(leftMountBone, srcLeftMount);
                SolveMountBone(rightMountBone, srcRightMount);
                skeleton.Update();

                for (var i = 0; i < skeleton.Bones.Count; i++)
                {
                    composed.Targets[i].AddTranslationFrame(frame, skeleton.Bones[i].LocalTranslation);
                    composed.Targets[i].AddRotationFrame(frame, Quaternion.Normalize(skeleton.Bones[i].LocalRotation));
                }
            }

            SmdAnimationExporter.Save(Path.Combine(output, "anims", seqName + ".smd"), composed, Inches);
            return total;
        }

        var animsQc = new StringBuilder();
        var akimboSequences = new Dictionary<string, (int Frames, int? MagFrame, string Body)>(StringComparer.Ordinal);

        void EmitDualSeq(string seqName, string leftPath, string rightPath, bool loopLeft, bool loopRight, bool loopSeq, bool includeEvents)
        {
            var frames = ComposeDual(seqName, leftPath, rightPath, loopLeft, loopRight);
            var body = new StringBuilder();
            body.AppendLine($"\t\"anims/{seqName}.smd\"");
            body.AppendLine("\tfps 30");
            if (loopSeq) body.AppendLine("\tloop");
            if (includeEvents)
            {
                var evs = Events(leftPath, seqName).Concat(Events(rightPath, seqName))
                    .Where(e => e.Contains("event 5004", StringComparison.Ordinal))
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                foreach (var ev in evs) body.AppendLine("\t" + ev);
            }
            body.AppendLine("\tsnap");
            var bodyText = body.ToString();
            animsQc.AppendLine($"$sequence \"{seqName}\" {{\n{bodyText}}}\n");
            int? magFrame = seqName.Contains("reload", StringComparison.Ordinal) ? MagSeatFrame(leftPath) ?? MagSeatFrame(rightPath) : null;
            akimboSequences[seqName] = (frames, magFrame, bodyText);
        }

        EmitDualSeq("akimbo_idle", idleL, idleR, true, true, loopSeq: true, includeEvents: false);
        if (mode == "shoot")
        {
            EmitDualSeq("akimbo_fire_l", fireL!, idleR, false, true, loopSeq: false, includeEvents: false);
            EmitDualSeq("akimbo_fire_r", idleL, fireR!, true, false, loopSeq: false, includeEvents: false);
            EmitDualSeq("akimbo_fire_both", fireL!, fireR!, false, false, loopSeq: false, includeEvents: false);
            if (rechamL is not null && rechamR is not null)
            {
                EmitDualSeq("akimbo_rechamber_l", rechamL, idleR, false, true, loopSeq: false, includeEvents: true);
                EmitDualSeq("akimbo_rechamber_r", idleL, rechamR, true, false, loopSeq: false, includeEvents: true);
            }
            if (reloadL is not null && reloadR is not null)
                EmitDualSeq("akimbo_reload", reloadL, reloadR, false, false, loopSeq: false, includeEvents: true);
            if (reloadFastL is not null && reloadFastR is not null)
                EmitDualSeq("akimbo_reload_fast", reloadFastL, reloadFastR, false, false, loopSeq: false, includeEvents: true);
        }
        else
        {
            EmitDualSeq("akimbo_melee_l", meleeL!, idleR, false, true, loopSeq: false, includeEvents: true);
            EmitDualSeq("akimbo_melee_r", idleL, meleeR!, true, false, loopSeq: false, includeEvents: true);
        }
        if (raiseL is not null && raiseR is not null)
            EmitDualSeq("akimbo_draw", raiseL, raiseR, false, false, loopSeq: false, includeEvents: true);
        if (dropL is not null && dropR is not null)
            EmitDualSeq("akimbo_holster", dropL, dropR, false, false, loopSeq: false, includeEvents: false);
        if (switchL is not null && switchR is not null)
            EmitDualSeq("akimbo_switch", switchL, switchR, false, false, loopSeq: false, includeEvents: true);

        File.WriteAllText(Path.Combine(output, "animations_akimbo.qc"), animsQc.ToString());

        var akimboModelRel = $"{modelDirectory}v_{weaponName}_akimbo.mdl";
        var akimboQcPath = Path.Combine(output, "weapon_viewmodel_akimbo.qc");
        var qc = new StringBuilder($"// Generated by Alchemy Stars from CAST assets (CW 2.5 Akimbo: {mode}, identicalPair={isIdenticalPair})\n");
        qc.AppendLine($"$modelname \"{akimboModelRel}\"");
        qc.AppendLine($"$origin {Number(viewOrigin.X)} {Number(viewOrigin.Y)} {Number(viewOrigin.Z)} -90");
        qc.AppendLine("$include \"meshes_akimbo.qc\"\n$include \"bones_akimbo.qci\"\n$include \"bones_chands.qci\"\n$include \"attachments_akimbo.qc\"");
        qc.Append(common);
        qc.AppendLine("$include \"animations_akimbo.qc\"");
        File.WriteAllText(akimboQcPath, qc.ToString());

        var relFrames = akimboSequences.TryGetValue("akimbo_reload", out var rSeq) ? rSeq.Frames : 39;
        var relMag = akimboSequences.TryGetValue("akimbo_reload", out var rSeq2) ? rSeq2.MagFrame : null;
        var reloadHalt = relFrames / Fps;
        var reloadTime = relMag is { } mf && mf > 0 && mf < relFrames ? mf / Fps : reloadHalt * 0.72f;
        var drawTime = akimboSequences.TryGetValue("akimbo_draw", out var dSeq) && dSeq.Frames > 0 ? dSeq.Frames / Fps : 0.55f;
        var hasSwitch = akimboSequences.TryGetValue("akimbo_switch", out var swSeq);
        var switchDur = hasSwitch && swSeq.Frames > 0 ? swSeq.Frames / Fps : 0.55f;

        notes.Add($"CW 2.5 Akimbo ({mode}, {(isIdenticalPair ? "identical-pair" : "split-model")}): {akimboSequences.Count} sequences, {akimboBones.Length} bones -> {akimboModelRel}");
        return new Cw25AkimboSpec("models/" + akimboModelRel, mode, akimboQcPath, reloadTime, reloadHalt, drawTime,
            isIdenticalPair, hasSwitch, switchDur, akimboSequences);
    }
}

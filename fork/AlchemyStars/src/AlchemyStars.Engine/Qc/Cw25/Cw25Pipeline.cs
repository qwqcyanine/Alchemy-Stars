using System.Numerics;
using System.Text;
using Alchemist.UI;

namespace AlchemyStars.Engine;

public static partial class QcProjectGenerator
{
    private static QcProjectResult GenerateCw25(
        QcProjectRequest request,
        string output,
        string staging,
        ModelPartSpec hands,
        ModelPartSpec weapon,
        string weaponStem,
        string receiver,
        (ModelPartSpec Part, string Token)[][] groups,
        List<bool> emptyDefaults,
        SkeletonMergePlan plan,
        string viewMeshes,
        string worldMeshes,
        SkeletonMergePlan worldPlan,
        HashSet<string> bones,
        List<string> notes)
    {
        var clips = Clips(request.AnimationDirectory);
        var idle = clips.GetValueOrDefault("idle")
            ?? throw new InvalidDataException("动画目录缺少 idle / Animation folder has no idle clip.");

        // Calibrate ground-truth FK wrist-to-IK-tag offsets from frame 0 of idle once per weapon.
        var ikRef = Cw25IkSolver.CaptureIdleReference(plan, idle, Fps);

        // Unified 100% baked *_grip foregrip resolution (zero Source $poseparameter / delta addlayers).
        var cwGripPose = Find(clips, "pose_l_gripvert")
            ?? Find(clips, "pose_grip")
            ?? Find(clips, "grip_pose")
            ?? Find(clips, "pose_l_gripang")
            ?? Find(clips, "pose_l_gripvertshort");

        var codGripPoses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        CodGrip? matchedDirGrip = null;
        if (Directory.Exists(request.GripDirectory))
        {
            var foregripCache = new Dictionary<(string Pose, string Mount), (Vector3 P, Quaternion Q)>();
            foreach (var grip in CodGrips(request.GripDirectory))
            {
                if (!bones.Contains(grip.Mount)) continue;
                var pose = NearestGripPose(plan, idle, clips, staging, grip, foregripCache) ?? cwGripPose;
                if (pose is null) continue;
                matchedDirGrip ??= grip;
                cwGripPose ??= pose;
                foreach (var cls in grip.Classes)
                    codGripPoses[cls] = "baked_grip";
                notes.Add($"CW 2.5 baked grip ({grip.Mount}): {Path.GetFileNameWithoutExtension(pose)} ({grip.Classes.Length} grips)");
            }
        }

        var cwGripTargetBone = cwGripPose is not null && bones.Contains("tag_ik_loc_le_foregrip")
            ? "tag_ik_loc_le_foregrip"
            : "";
        var cwGripTargetLayer = cwGripPose is not null && cwGripTargetBone.Length == 0
            ? GripTarget(plan, idle, cwGripPose, staging, matchedDirGrip)
            : null;
        var hasCwBakedGripSeqs = cwGripPose is not null;

        // Filter out single-hand Akimbo clips (*_l, *_r, *_lhand, *_rhand, *_akimbo_l/r, akimbo_*) from main single-gun VM.
        var mainClips = clips
            .Where(kv => !IsSingleHandAkimboClip(kv.Key))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

        var lengths = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["idle"] = BakeCw25(plan, ikRef, "idle", isForegrip: false, idle, Path.Combine(output, "anims", "idle.smd")),
        };
        var checkpoints = new Dictionary<string, int?>(StringComparer.Ordinal);
        var magSeats = new Dictionary<string, int>(StringComparer.Ordinal);
        var basic = new StringBuilder();
        var sequences = new List<string>();
        var sequenceSources = new Dictionary<string, string>(StringComparer.Ordinal);

        static bool NeedsCwGripVariant(string seqName) =>
            seqName is "idle" or "fire" or "fire_last" or "draw" or "draw_first" or "draw_quick" or "holster" or "holster_quick" or "melee"
            || ((seqName.StartsWith("reload", StringComparison.Ordinal) || seqName.StartsWith("rechamber", StringComparison.Ordinal))
                && !seqName.EndsWith("_ar", StringComparison.Ordinal)
                && !seqName.EndsWith("_shotty", StringComparison.Ordinal));

        foreach (var group in mainClips
            .Where(clip => MapCw25SequenceName(clip.Key, mainClips) is not null)
            .GroupBy(clip => clip.Key.StartsWith("ads_", StringComparison.Ordinal) || clip.Key.StartsWith("ar_ads_", StringComparison.Ordinal)
                ? clip.Key
                : string.Join('_', clip.Key.Split('_').Where(token => token != "ads")))
            .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var hip = group.FirstOrDefault(clip => clip.Key == group.Key);
            if (hip.Value is null) continue;
            var name = MapCw25SequenceName(group.Key, mainClips)!;
            if (sequences.Contains(name)) continue;
            if (hip.Key.StartsWith("pullout", StringComparison.Ordinal) && mainClips.ContainsKey("raise" + hip.Key[7..])) continue;
            if (hip.Key.StartsWith("putaway", StringComparison.Ordinal) && mainClips.ContainsKey("drop" + hip.Key[7..])) continue;

            var isNativeGripClip = hasCwBakedGripSeqs && name.EndsWith("_grip", StringComparison.Ordinal);
            if (hip.Key != "idle")
            {
                lengths[name] = isNativeGripClip
                    ? BakeCw25(plan, ikRef, name, isForegrip: true, hip.Value, Path.Combine(output, "anims", hip.Key + ".smd"),
                        layers: cwGripTargetLayer is { } gtl0 ? [gtl0] : null,
                        basePose: idle, leftHandPose: cwGripPose!, leftIkTarget: cwGripTargetBone)
                    : BakeCw25(plan, ikRef, name, isForegrip: false, hip.Value, Path.Combine(output, "anims", hip.Key + ".smd"),
                        basePose: idle);
            }

            if (LastCheckpoint(hip.Value) is { } checkpoint) checkpoints[name] = checkpoint;
            if (name.StartsWith("reload", StringComparison.Ordinal) && MagSeatFrame(hip.Value) is { } seat) magSeats[name] = seat;

            var eventLines = Events(hip.Value, name).ToArray();
            var body = new StringBuilder();
            body.AppendLine($"\t\"anims/{hip.Key}.smd\"");
            foreach (var line in eventLines) body.AppendLine("\t" + line);
            body.AppendLine($"\tfps {Number(Fps)}");
            body.AppendLine(name is "idle" or "idle_ar" or "idle_shotty" or "gl_idle" or "charge_loop" ? "\tloop" : "\tsnap");
            basic.AppendLine($"$sequence \"{name}\" {{").Append(body).AppendLine("}").AppendLine();
            sequences.Add(name);
            sequenceSources[name] = body.ToString();

            if (hasCwBakedGripSeqs && NeedsCwGripVariant(name) && !mainClips.ContainsKey(hip.Key + "_grip"))
            {
                var gripSeqName = name + "_grip";
                var gripSmdName = hip.Key + "_grip.smd";
                lengths[gripSeqName] = BakeCw25(
                    plan,
                    ikRef,
                    gripSeqName,
                    isForegrip: true,
                    hip.Value,
                    Path.Combine(output, "anims", gripSmdName),
                    layers: cwGripTargetLayer is { } gtl ? [gtl] : null,
                    basePose: hip.Key == "idle" ? null : idle,
                    leftHandPose: cwGripPose!,
                    leftIkTarget: cwGripTargetBone);
                if (magSeats.TryGetValue(name, out var gSeat)) magSeats[gripSeqName] = gSeat;
                if (checkpoints.TryGetValue(name, out var gCp)) checkpoints[gripSeqName] = gCp;

                var gripBody = new StringBuilder();
                gripBody.AppendLine($"\t\"anims/{gripSmdName}\"");
                foreach (var line in eventLines) gripBody.AppendLine("\t" + line);
                gripBody.AppendLine($"\tfps {Number(Fps)}");
                gripBody.AppendLine(name == "idle" ? "\tloop" : "\tsnap");
                basic.AppendLine($"$sequence \"{gripSeqName}\" {{").Append(gripBody).AppendLine("}").AppendLine();
                sequences.Add(gripSeqName);
                sequenceSources[gripSeqName] = gripBody.ToString();
            }
        }

        File.WriteAllText(Path.Combine(output, "animations_basic.qc"), basic.ToString());
        File.WriteAllText(Path.Combine(output, "meshes.qc"), viewMeshes);
        File.WriteAllText(Path.Combine(output, "meshes_worldmodel.qc"), worldMeshes);

        var chands = ValveBipedBones();
        var viewBones = plan.Skeleton.Bones.Where(bone => !IsLegBone(bone)).ToArray();
        var worldBones = worldPlan.Skeleton.Bones.ToArray();
        var budget = viewBones.Length + DefineBoneName().Matches(chands.Definitions).Count;
        notes.Add($"viewmodel bones: {budget} defined of {MaxStudioBones} ({plan.Skeleton.Bones.Count(IsLegBone)} leg bones dropped)");
        if (budget > MaxStudioBones)
            notes.Add($"WARNING: {budget} bones exceed studiomdl's {MaxStudioBones}; remove attachments that add bones");

        var viewOrigin = SkeletonBoneInRoot(plan.Skeleton, "tag_view");
        File.WriteAllText(Path.Combine(output, "bones.qci"), DefineBones(viewBones, null, -viewOrigin));
        File.WriteAllText(Path.Combine(output, "bones_chands.qci"), chands.Definitions.TrimEnd() + "\n\n" + chands.Bonemerge);
        File.WriteAllText(Path.Combine(output, "bones_worldmodel.qci"), DefineBones(worldPlan.Skeleton, HandBone));
        File.WriteAllText(Path.Combine(output, "attachments.qc"), Attachments(viewBones));
        File.WriteAllText(Path.Combine(output, "attachments_worldmodel.qc"), Attachments(worldBones));

        var keep = groups.SelectMany(group => group)
            .SelectMany(item => Plan([item.Part with { ParentBoneTag = "" }]).Skeleton.Bones.Select(bone => bone.Name!))
            .Append(LeftIk.TargetBone).Append(RightIk.TargetBone).Concat(SightMounts)
            .Concat(["tag_elo", "tag_thermal", "tag_phase", "tag_smart", "tag_silencer", "tag_folding_grip", "tag_grip_attach", "tag_laser"])
            .Where(bones.Contains)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal)
            .ToArray();
        File.AppendAllText(Path.Combine(output, "bones.qci"), "\n// Bonemerge and IK targets\n" + Bonemerges(keep));

        var hasStrap = viewMeshes.Contains("$bodygroup \"strap\"", StringComparison.Ordinal);
        if (hasStrap)
        {
            var strapJiggle = JiggleStrapBones(viewBones);
            if (strapJiggle.Length > 0)
                File.AppendAllText(Path.Combine(output, "bones.qci"), "\n// Sling strap physics\n" + strapJiggle);
        }

        var worldNames = worldPlan.Skeleton.Bones.Select(bone => bone.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        File.AppendAllText(Path.Combine(output, "bones_worldmodel.qci"), "\n// Bonemerge targets\n" + Bonemerges(keep.Where(worldNames.Contains)));
        if (hasStrap)
        {
            var worldStrapJiggle = JiggleStrapBones(worldBones);
            if (worldStrapJiggle.Length > 0)
                File.AppendAllText(Path.Combine(output, "bones_worldmodel.qci"), "\n// Sling strap physics\n" + worldStrapJiggle);
        }

        var idleSmd = Path.Combine(output, "anims", "idle.smd");
        var wIdlePath = Path.Combine(output, "anims", "w_idle.smd");
        WriteWorldIdleSmd(idleSmd, worldPlan.Skeleton, wIdlePath);

        var (modelDirectory, weaponName) = ModelPath(request.ModelPath, weaponStem, groups);
        var materials = string.IsNullOrWhiteSpace(request.MaterialsPath) ? $"models/weapons/{weaponName}/" : request.MaterialsPath.Trim();
        var common = $"$surfaceprop \"weapon\"\n$contents \"solid\"\n$illumposition 0 0 0\n$mostlyopaque\n$cdmaterials \"{materials}\"\n";

        var viewQc = Path.Combine(output, "weapon_viewmodel.qc");
        var worldQc = Path.Combine(output, "weapon_worldmodel.qc");
        WriteCombinedEntries(
            viewQc,
            worldQc,
            QcTarget.Cw25,
            modelDirectory,
            weaponName,
            common,
            receiver,
            poseParameters: [],
            layers: [],
            useArc9: false,
            viewOrigin: viewOrigin,
            worldIdleSmd: "anims/w_idle.smd");

        var materialLog = request.ConvertMaterials
            ? CodMaterialConverter.Convert(
                request.Parts.Where(part => request.IncludeHands || part.Kind != ModelPartKind.ViewHands).Select(part => part.FilePath),
                Path.Combine(output, "materials", materials.Replace('/', Path.DirectorySeparatorChar)),
                materials,
                VmtEnvmapStyle.Cw25,
                request.MaterialMaxSize,
                surfaceGgx: request.SurfaceGgx)
            : null;

        var cwId = MwBaseLua.Identifier(weaponName);
        var soundScript = string.IsNullOrWhiteSpace(request.SoundDirectory)
            ? null
            : Path.Combine(output, "lua", "weapons", "cw_" + cwId, "sh_sounds.lua");
        if (soundScript is not null)
        {
            if (File.Exists(soundScript)) File.Delete(soundScript);
            LuaFile.Append(soundScript, $"-- Generated by Alchemy Stars: {weaponName} sounds\n");
        }

        var fire = soundScript is null || CodFireSound.Token(weapon.FilePath) is not { } codToken
            ? null
            : CodFireSound.Build(request.SoundDirectory!.Trim(), output, weaponName, codToken, soundScript, tail: false, cw25: true);
        if (fire is not null) notes.AddRange(fire.Log.Select(line => "fire sound: " + line));

        var sounds = soundScript is null
            ? null
            : CodSoundResolver.Resolve(CodSoundResolver.Aliases(sequenceSources.Values), request.SoundDirectory!.Trim(), output, weaponName, soundScript, cw25: true);

        var suppressed = groups.SelectMany(group => group)
            .Where(item => Plan([item.Part with { ParentBoneTag = "" }]).Skeleton.Bones
                .Any(bone => string.Equals(bone.Name, "tag_flash_silenced", StringComparison.OrdinalIgnoreCase)))
            .Select(item => item.Token)
            .ToHashSet();

        var stats = Cod20Stats.Load(request.StatsFile);
        var codStats = stats is null ? null
            : (request.ModelPath.Trim().Length > 0 ? stats.Find(weaponName) : null)
                ?? (CodFireSound.Token(weapon.FilePath) is { } statsToken ? stats.Find(statsToken) : null)
                ?? stats.Find(weaponName) ?? stats.Find(weaponStem);
        if (stats is not null)
            notes.Add(codStats is null ? "COD20 stats: no weapon for this receiver" : $"COD20 stats: {codStats.Name}");

        var partMods = codStats is null || stats is null
            ? null
            : groups.SelectMany(group => group)
                .ToDictionary(item => item.Token, item => stats.PartMods(codStats, item.Token, QcAttachments.Capacity(item.Token)));
        var partNames = codStats is null || stats is null
            ? null
            : groups.SelectMany(group => group)
                .Select(item => (item.Token, Name: stats.Name(stats.PartAttachment(codStats, item.Token, QcAttachments.Capacity(item.Token)))
                    ?? stats.Name(string.Join('_', codStats.Name.Split('_').Take(2)) + "_" + item.Token)))
                .Where(item => item.Name is not null)
                .ToDictionary(item => item.Token, item => item.Name!);
        var partIcons = groups.SelectMany(group => group)
            .Select(item => (item.Token, Icon: AttachmentIcon(request.IconDirectory, item.Part.FilePath, Path.Combine(output, "materials"), $"{materials.TrimEnd('/')}/icons/{item.Token}")))
            .Where(item => item.Icon is not null)
            .ToDictionary(item => item.Token, item => item.Icon!);

        HashSet<string>? allowedPackClasses = codStats?.AllowedViewModels is { Length: > 0 } avms
            ? avms.Select(AttachmentPackClass).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : InferAllowedPackClassesFromStats(codStats, weaponName);

        var cwPack = Cw25AttachmentPackParts(output);
        if (allowedPackClasses is not null)
            cwPack = cwPack.Where(p => allowedPackClasses.Contains(p.Class)).ToList();
        cwPack = NormalizeCw25MuzzleSelection(cwPack, codStats, weaponName);
        if (cwPack.Count > 0) notes.Add($"CoD attachment pack (CW 2.5): {cwPack.Count} parts");

        var cwSequences = sequences.ToDictionary(
            name => name,
            name => (lengths.GetValueOrDefault(name, 1), magSeats.TryGetValue(name, out var seat) ? seat : checkpoints.GetValueOrDefault(name), sequenceSources[name]),
            StringComparer.Ordinal);

        if (cwSequences.ContainsKey("idle_grip"))
        {
            foreach (var gp in cwPack.Where(p => p.Category.Equals("grips", StringComparison.OrdinalIgnoreCase)))
                codGripPoses.TryAdd(gp.Class, "baked_grip");
        }

        var animsDir = Path.Combine(output, "anims");
        var adsUp = Path.Combine(animsDir, "ads_up.smd");
        var sight = File.Exists(adsUp) ? SolveCwSight(idleSmd, adsUp) : null;
        var opticSights = SolveCwOpticSights(animsDir, idleSmd, adsUp, cwPack);
        var backupSights = SolveCwBackupSights(animsDir, idleSmd, cwPack);
        var wmCenter = SmdBoundsCenter(Path.Combine(output, "meshes", $"w_{receiver}.smd"));
        var wmOffset = SolveCwWorldModel(idleSmd, worldPlan.Skeleton);
        var muzzleOffsets = CollectMuzzleOffsets(groups);
        var sightBgIndex = BodygroupIndex(viewMeshes, "tag_sight");
        var strapBgIndex = BodygroupIndex(viewMeshes, "strap");
        var handguardBgIndex = BodygroupIndex(viewMeshes, "handguard");
        var railLaserBgIndex = BodygroupIndex(viewMeshes, "rail_laser");
        var hasLaserTop = viewMeshes.Contains("_laser_top.smd", StringComparison.Ordinal);
        var hasLaserSide = viewMeshes.Contains("_laser_side.smd", StringComparison.Ordinal);

        var codName = ReceiverName().Match(weaponStem) is { Success: true } receiverName ? receiverName.Groups[1].Value : weaponName;
        var (selectIcon, slotIcons) = Cw25Icons(request.IconDirectory, weaponName, codName, codStats?.Name,
            Path.Combine(output, "materials"), materials, notes);
        var vfxSearch = !string.IsNullOrWhiteSpace(request.IconDirectory) ? request.IconDirectory : Path.GetDirectoryName(weapon.FilePath);
        var particlePcf = CodParticleGenerator.GenerateCw25MuzzleParticles(output, vfxSearch, notes);

        var traits = Cw25Traits.Resolve(codStats, weaponName, "");
        var isSniperClass = traits.IsSniper || string.Equals(codStats?.WeapClass, "sniper", StringComparison.OrdinalIgnoreCase);
        var ironReticle = traits.Profile?.IronReticle == true
            || (Directory.Exists(Path.Combine(output, "materials"))
                && Directory.EnumerateFiles(Path.Combine(output, "materials"), "*.vmt", SearchOption.AllDirectories)
                    .Select(Path.GetFileNameWithoutExtension)
                    .Any(name => name is not null
                        && ((BuiltInHoloGlass().IsMatch(name) && !name.Contains("scope", StringComparison.OrdinalIgnoreCase))
                            || (!isSniperClass && name.Contains("scope_glass", StringComparison.OrdinalIgnoreCase)))));
        if (ironReticle) notes.Add("CW 2.5: built-in holo iron sight, drawing the IW7 reflex dot");

        var integratedM203 = (codStats?.Attachments?.Contains("glarclassic", StringComparer.OrdinalIgnoreCase) == true
            || traits.Profile?.IntegratedGl == true)
            && cwSequences.ContainsKey("gl_fire") && cwSequences.ContainsKey("gl_reload");
        (Vector3 Pos, Vector3 Ang)? m203Sight = null;
        if (integratedM203)
        {
            var glIdleSmd = Path.Combine(animsDir, "gl_idle.smd");
            var glAdsUpSmd = Path.Combine(animsDir, "gl_ads_up.smd");
            if (File.Exists(glIdleSmd) && File.Exists(glAdsUpSmd))
                m203Sight = SolveCwSight(glIdleSmd, glAdsUpSmd);
            notes.Add("CW 2.5: integrated non-removable M203 UGBL with original OSA GL animations");
        }

        // Solve alternate-mode iron sight when authored (RPR Evo AR flip-up screen, EBR-800 AR iron sight, Proteus shotgun sight).
        var altSight = SolveCwAltModeSight(animsDir, idleSmd, traits.AltMode);

        var akimbo = TryGenerateCw25Akimbo(
            request,
            hands,
            weapon,
            clips,
            traits,
            output,
            staging,
            modelDirectory,
            weaponName,
            materials,
            common,
            VmtEnvmapStyle.Cw25,
            viewOrigin,
            notes);

        HashSet<string>? resolvedSounds = sounds?.Aliases.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (akimbo is not null)
        {
            foreach (var (akName, akSeq) in akimbo.Sequences)
                cwSequences[akName] = akSeq;
            if (soundScript is not null)
            {
                var akSounds = CodSoundResolver.Resolve(
                    CodSoundResolver.Aliases(akimbo.Sequences.Values.Select(v => v.Body)),
                    request.SoundDirectory!.Trim(),
                    output,
                    weaponName,
                    soundScript,
                    cw25: true);
                if (akSounds is not null)
                {
                    resolvedSounds ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var k in akSounds.Aliases.Keys)
                        resolvedSounds.Add(k);
                }
            }
        }

        var groupTuples = groups
            .Select(group => group.Select(item => (item.Token, RootBone(item.Part.FilePath))).ToArray())
            .ToArray();

        var cwLua = Cw25Lua.Write(output, new Cw25Weapon(
            Name: weaponName,
            ViewModel: $"models/{modelDirectory}v_{weaponName}.mdl",
            WorldModel: $"models/{modelDirectory}w_{weaponName}.mdl",
            IncludeHands: request.IncludeHands,
            Groups: groupTuples,
            Sequences: cwSequences,
            Sight: sight,
            WmCenter: wmCenter,
            PrintName: request.PrintName.Trim(),
            Sounds: resolvedSounds,
            EmptyDefaults: emptyDefaults,
            Suppressed: suppressed,
            Fire: fire,
            CodStats: codStats,
            CodPartMods: partMods,
            CodPartNames: partNames,
            PartIcons: partIcons,
            PackParts: cwPack,
            Mounts: bones,
            SubCategory: request.SubCategory.Trim(),
            Category: request.Category.Trim(),
            MuzzleOffsets: muzzleOffsets,
            GripPoses: codGripPoses,
            GripLayers: [],
            OpticSights: opticSights,
            SightBodygroupIndex: sightBgIndex,
            StrapBodygroupIndex: strapBgIndex,
            HandguardBodygroupIndex: handguardBgIndex,
            RailLaserBodygroupIndex: railLaserBgIndex,
            HasLaserTop: hasLaserTop,
            HasLaserSide: hasLaserSide,
            BackupSights: backupSights,
            WmOffset: wmOffset,
            SelectIcon: selectIcon,
            SlotIcons: slotIcons,
            ParticlePcf: particlePcf,
            IronReticle: ironReticle,
            IntegratedM203: integratedM203,
            M203Sight: m203Sight,
            Akimbo: akimbo,
            AltSight: altSight,
            Author: request.Author.Trim()));

        return new QcProjectResult(
            ViewModelQc: viewQc,
            WorldModelQc: worldQc,
            Sequences: sequences,
            Layers: [],
            MissingLayers: [],
            AttachmentQcs: akimbo is not null ? [akimbo.QcFile] : null,
            LuaDirectory: cwLua,
            MaterialLog: materialLog,
            Sounds: sounds,
            Notes: notes);
    }

    internal static bool IsSingleHandAkimboClip(string clipKey) =>
        clipKey.StartsWith("akimbo_", StringComparison.OrdinalIgnoreCase)
        || clipKey.EndsWith("_l", StringComparison.OrdinalIgnoreCase)
        || clipKey.EndsWith("_r", StringComparison.OrdinalIgnoreCase)
        || clipKey.EndsWith("_lhand", StringComparison.OrdinalIgnoreCase)
        || clipKey.EndsWith("_rhand", StringComparison.OrdinalIgnoreCase)
        || clipKey.EndsWith("_l_fast", StringComparison.OrdinalIgnoreCase)
        || clipKey.EndsWith("_r_fast", StringComparison.OrdinalIgnoreCase)
        || clipKey.Contains("_akimbo_l", StringComparison.OrdinalIgnoreCase)
        || clipKey.Contains("_akimbo_r", StringComparison.OrdinalIgnoreCase);

    internal static string? MapCw25SequenceName(string clip, IReadOnlyDictionary<string, string> mainClips)
    {
        if (IsSingleHandAkimboClip(clip))
            return null;

        if (clip is "scope_on" or "ar_toggle_on" or "switch_to_akimbo")
            return "mode_to_alt";
        if (clip == "toggle_on" && !mainClips.ContainsKey("ar_toggle_on") && !mainClips.ContainsKey("scope_on") && !mainClips.ContainsKey("switch_to_akimbo"))
            return "mode_to_alt";

        if (clip is "scope_off" or "ar_toggle_off" or "switch_from_akimbo")
            return "mode_from_alt";
        if (clip == "toggle_off" && !mainClips.ContainsKey("ar_toggle_off") && !mainClips.ContainsKey("scope_off") && !mainClips.ContainsKey("switch_from_akimbo"))
            return "mode_from_alt";

        if (clip is "ads_charge_in" or "charge_in")
            return "charge_in";
        if (clip is "ads_charge_loop" or "charge_loop")
            return "charge_loop";
        if (clip is "ads_charge_out" or "charge_out")
            return "charge_out";

        if (clip is "ar_ads_up_leg" or "ads_up_rar")
            return "ads_in_ar";
        if (clip is "ar_ads_down_leg" or "ads_down_rar")
            return "ads_out_ar";

        if ((clip.StartsWith("ads_up_", StringComparison.Ordinal) || clip.StartsWith("ads_down_", StringComparison.Ordinal))
            && clip.Contains("hybrid", StringComparison.Ordinal))
        {
            return clip.StartsWith("ads_up_", StringComparison.Ordinal)
                ? "ads_in_" + clip["ads_up_".Length..]
                : "ads_out_" + clip["ads_down_".Length..];
        }

        if (clip is "gl_togrenade" or "gl_fromgrenade")
            return clip;

        return SequenceName(clip);
    }

    private static (Vector3 Pos, Vector3 Ang)? SolveCwAltModeSight(string animsDir, string baseIdleSmd, Iw7AltModeKind altMode)
    {
        switch (altMode)
        {
            case Iw7AltModeKind.RipperAr:
            case Iw7AltModeKind.EbrAr:
            {
                var arIdle = Path.Combine(animsDir, "idle_ar.smd");
                var hipSmd = File.Exists(arIdle) ? arIdle : baseIdleSmd;
                foreach (var adsCandidate in new[] { "ads_up_ar.smd", "ar_ads_up_leg.smd", "ads_up_rar.smd" })
                {
                    var adsPath = Path.Combine(animsDir, adsCandidate);
                    if (File.Exists(adsPath) && SolveCwSight(hipSmd, adsPath) is { } solved)
                        return solved;
                }
                return null;
            }
            case Iw7AltModeKind.ProteusShotgun:
            {
                var shottyIdle = Path.Combine(animsDir, "idle_shotty.smd");
                var hipSmd = File.Exists(shottyIdle) ? shottyIdle : baseIdleSmd;
                var shottyAds = Path.Combine(animsDir, "ads_up_shotty.smd");
                return File.Exists(shottyAds) ? SolveCwSight(hipSmd, shottyAds) : null;
            }
            default:
                return null;
        }
    }

    private static int BakeCw25(
        SkeletonMergePlan plan,
        Cw25IkReference ikRef,
        string seqName,
        bool isForegrip,
        string file,
        string output,
        IReadOnlyList<AnimationLayerSpec>? layers = null,
        string? basePose = null,
        string leftHandPose = "",
        bool leftIk = true,
        string leftIkTarget = "")
    {
        int? trim = null;
        if (layers is null && basePose is not null && file != basePose && !AnimatesBone(file, RightIk.EndBone))
        {
            trim = (int)MathF.Ceiling(AnimationClipMetadataReader.Read(file, Fps).FrameCount);
            layers = [new AnimationLayerSpec(file, AnimationLayerKind.Normal)];
            file = basePose;
        }

        var job = new AnimationExportJob(
            file,
            Path.GetFileNameWithoutExtension(output),
            Path.GetDirectoryName(output)!,
            Fps,
            EnableLeftHandIk: leftIk,
            LeftHandPoseFile: leftHandPose,
            Layers: layers);

        var baked = AnimationConverter.Bake(
            plan,
            AnimationExportEngine.ToCompatibilityAnimation(job),
            AnimationExportEngine.ToIkSettings(LeftIk, leftIkTarget),
            AnimationExportEngine.ToIkSettings(RightIk, ""),
            false,
            false,
            smoothIkTransitions: true,
            customIkWeights: Cw25IkSolver.CreateCallback(ikRef, seqName, isForegrip));

        if (trim is { } frames)
        {
            foreach (var target in baked.Targets)
            {
                target.TranslationFrames?.RemoveAll(key => key.Frame >= frames);
                target.RotationFrames?.RemoveAll(key => key.Frame >= frames);
                target.ScaleFrames?.RemoveAll(key => key.Frame >= frames);
            }
        }

        SmdAnimationExporter.Save(output, baked, Inches);
        return Math.Max(1, (int)baked.GetAnimationFrameCount());
    }
}

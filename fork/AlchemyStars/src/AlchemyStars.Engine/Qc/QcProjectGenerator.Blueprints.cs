using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace AlchemyStars.Engine;

public static partial class QcProjectGenerator
{
    /// <summary>
    /// A CoD blueprint part export: saluki names the folder/CAST "&lt;model&gt;_&lt;model it derives from&gt;"
    /// (vm_jup_jp03_sm_pmike_bar_long_2516_vm_jup_jp03_sm_pmike_bar_long_000); new meshes or saluki-cli export-blueprint
    /// outputs carry only their own name (vm_jup_jp07_sm_uzulup_receiver_101).
    /// </summary>
    private sealed record BlueprintCast(string File, string Model, string Base);
    private sealed record BlueprintEntry(int Slot, string Folder, string Class, BlueprintCast Cast, string Lua, string BaseClass, bool IsReceiver = false, string VariantTag = "");

    private static List<BlueprintCast> BlueprintCasts(string folder, IReadOnlyDictionary<string, string>? filled) =>
        Directory.GetFiles(folder.Trim(), "*.cast", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase)
            .Select(file => (File: file, Stem: LodSuffix().Replace(Path.GetFileNameWithoutExtension(file), "")))
            // vm_ only (wm_ worldmodels are not used by MW Base attachments); LOD0 sorts first.
            .Where(item => item.Stem.StartsWith("vm_", StringComparison.OrdinalIgnoreCase)).DistinctBy(item => item.Stem, StringComparer.OrdinalIgnoreCase)
            .Select(item => (File: filled?.GetValueOrDefault(item.File) ?? item.File, item.Stem))
            .Select(item => BlueprintStem().Match(item.Stem) is { Success: true } match
                ? new BlueprintCast(item.File, match.Groups[1].Value, match.Groups[2].Value) : new BlueprintCast(item.File, item.Stem, item.Stem))
            .ToList();

    /// <summary>Blueprint addon written beside the weapon output: &lt;output&gt;_blueprints.</summary>
    public static string BlueprintOutput(string output) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(output)) + "_blueprints";

    private static string? VariantTagOf(string model) =>
        BlueprintVariant().Match(model) is { Success: true } match ? "v" + match.Groups[1].Value : null;

    /// <summary>
    /// Writes the weapon's CoD blueprint parts as a separate addon like modern_warfare_2019_sweps_assault_rifles_blueprints:
    /// one model + cosmetic ATTACHMENT per part (Base = the part it reskins, so stats, reticle, grip pose and mounts carry
    /// over) and one MW Base injector per customization slot. Special/Mastercraft blueprint receivers additionally synthesize
    /// custom DMX/PCF particle packs (muzzle, suppressed muzzle, tracer, impact, inspect flash/aura, kill burst) and wire
    /// custom inspect animations plus Akimbo/Single dual presets when applicable.
    /// </summary>
    private static List<string> WriteBlueprints(
        QcProjectRequest request,
        string weaponOutput,
        string staging,
        string weaponStem,
        string receiver,
        IReadOnlyList<(ModelPartSpec Part, string Token)[]> groups,
        string attachmentDirectory,
        string common,
        string materials,
        Dictionary<string, string> clips,
        string weaponName,
        string codWeaponId,
        Cod20Stats? stats,
        IReadOnlyList<string> singleSequences,
        MwBaseAkimboSpec? akimboSpec,
        IReadOnlySet<string> viewBones,
        List<string> notes)
    {
        var blueprints = BlueprintCasts(request.BlueprintDirectory, request.BlueprintFilled);
        var output = BlueprintOutput(weaponOutput);
        foreach (var folder in new[] { "", "anims", "meshes" }) Directory.CreateDirectory(Path.Combine(output, folder));
        var swep = "mg_" + MwBaseLua.Identifier(weaponName);
        var customization = File.ReadAllText(Path.Combine(weaponOutput, "lua", "weapons", swep, "customization.lua"));
        // SWEP.Customization tables hold no nested braces: each {...} is one slot, its 1-based position the injector Slot.
        var slots = CustomizationSlot().Matches(customization[customization.IndexOf("SWEP.Customization", StringComparison.Ordinal)..])
            .Select(slot => QuotedClass().Matches(slot.Value).Select(item => item.Groups[1].Value).ToHashSet(StringComparer.Ordinal)).ToList();
        int? SlotOf(string baseClass) => slots.FindIndex(slot => slot.Contains(baseClass)) is >= 0 and var index ? index + 1 : null;
        int? SlotContainingAny(params string[] candidates)
        {
            foreach (var c in candidates)
                if (SlotOf(c) is { } s) return s;
            return null;
        }

        // Check whether non-suppressed barrels all carry tag_silencer so blueprint muzzles follow barrel length.
        var barrelGroup = groups.FirstOrDefault(g => g.Length > 0 && string.Equals(RootBone(g[0].Part.FilePath), "tag_barrel_attach", StringComparison.OrdinalIgnoreCase));
        var muzzleOnBarrel = barrelGroup is { Length: > 0 } bg && bg
            .Where(item => !Plan([item.Part with { ParentBoneTag = "" }]).Skeleton.Bones.Any(b => string.Equals(b.Name, "tag_flash_silenced", StringComparison.OrdinalIgnoreCase)))
            .All(item => Plan([item.Part with { ParentBoneTag = "" }]).Skeleton.Bones.Any(b => string.Equals(b.Name, "tag_silencer", StringComparison.OrdinalIgnoreCase)));

        string ResolveBlueprintTitle(string model, string? variantTag) =>
            stats?.BlueprintName(model)
            ?? (variantTag is not null ? stats?.BlueprintTitle(codWeaponId, variantTag) : null)
            ?? model;

        // Gather compiled inspect_v* keys from both Akimbo and single-wield sequences.
        var allInspectKeys = new List<string>();
        if (akimboSpec?.Animations is { } akAnims)
            allInspectKeys.AddRange(akAnims.Keys.Where(k => k.StartsWith("Inspect_v", StringComparison.OrdinalIgnoreCase)));
        foreach (var seq in singleSequences)
            if (seq.StartsWith("inspect_v", StringComparison.OrdinalIgnoreCase))
                allInspectKeys.Add(MwBaseLua.BlueprintInspectLuaKey(seq));
        allInspectKeys = allInspectKeys.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        (string? Normal, string? Large) InspectKeysForVariant(string? variantTag)
        {
            if (string.IsNullOrEmpty(variantTag)) return (null, null);
            var normal = allInspectKeys.FirstOrDefault(k => k.Equals($"Inspect_{variantTag}", StringComparison.OrdinalIgnoreCase));
            var large = allInspectKeys.FirstOrDefault(k => k.Equals($"Inspect_{variantTag}_XmagLrg", StringComparison.OrdinalIgnoreCase));
            return (normal, large);
        }

        var vfxByVariant = new Dictionary<string, (GeneratedBlueprintVfx Vfx, BlueprintVfxSpec Spec, GeneratedInspectHolo? Holo, string ReceiverClass, string? InspectNormal, string? InspectLarge, bool EnableKillBurst)>(StringComparer.OrdinalIgnoreCase);

        // vm_jup_jp03_sm_pmike_rec_000 -> vm_jup_jp03_sm_pmike_: blueprint parts of this gun start with it.
        var prefix = weaponStem[..(weaponStem.LastIndexOf("_" + receiver, StringComparison.OrdinalIgnoreCase) + 1)];
        var weaponTokens = groups.SelectMany(group => group).Select(item => item.Token).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var parts = new List<(ModelPartSpec Part, string Token)>();
        var overrides = new Dictionary<string, (string Class, string Token)>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<BlueprintEntry>();
        foreach (var cast in blueprints)
        {
            var variantTag = VariantTagOf(cast.Model) ?? "";
            var title = ResolveBlueprintTitle(cast.Model, variantTag.Length > 0 ? variantTag : null);
            var name = MwBaseLua.LuaString(title);
            var header = $"-- Blueprint part {cast.Model}\n";
            // Token() would cut the blueprint number (_2516 / _101) as a variant suffix: strip the gun's prefix instead.
            var token = cast.Model.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? cast.Model[prefix.Length..] : cast.Model;
            if (prefix.Length > 0 && cast.Base.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var baseToken = VariantSuffix().Replace(cast.Base[prefix.Length..], "");
                // New meshes (mag_30_9p_v4017, receiver_101, bar_short_101) name no base: match longest known token or receiver.
                if (cast.Base == cast.Model)
                {
                    if (token.StartsWith(receiver + "_", StringComparison.OrdinalIgnoreCase) || token.Equals(receiver, StringComparison.OrdinalIgnoreCase))
                        baseToken = receiver;
                    else
                        baseToken = weaponTokens.Where(item => token.StartsWith(item + "_", StringComparison.OrdinalIgnoreCase)).MaxBy(item => item.Length) ?? baseToken;
                }
                var isReceiver = baseToken.Equals(receiver, StringComparison.OrdinalIgnoreCase);
                var baseClass = isReceiver ? "att_receiver" : $"{swep}_{MwBaseLua.Identifier(baseToken)}";
                var slot = SlotOf(baseClass);
                var extraProps = new StringBuilder();

                // Generalized root-bone fallback for blueprint parts without a direct same-named base class (e.g. pgrip_101, comp_04_101, laser_101).
                if (slot is null && !isReceiver)
                {
                    var root = RootBone(cast.File);
                    switch (root.ToLowerInvariant())
                    {
                        case "tag_pistolgrip_attach":
                            slot = SlotContainingAny("att_pistolgrip", $"{swep}_no_pgrip");
                            if (slot is not null)
                                baseClass = slots[slot.Value - 1].Contains("att_pistolgrip") ? "att_pistolgrip" : slots[slot.Value - 1].First();
                            break;
                        case "tag_silencer":
                            slot = SlotOf("att_muzzle");
                            if (slot is not null)
                            {
                                baseClass = token.Contains("comp", StringComparison.OrdinalIgnoreCase)
                                    ? (new[] { $"{swep}_compensator01", "att_vm_compensator01", "att_muzzle" }.First(c => slots[slot.Value - 1].Contains(c)))
                                    : "att_muzzle";
                                if (muzzleOnBarrel)
                                    extraProps.Append("ATTACHMENT.BonemergeToCategory = {\"Barrels\"}\n");
                            }
                            break;
                        case "tag_laser_attach":
                            slot = SlotOf("att_laser");
                            if (slot is not null)
                                baseClass = new[] { $"{swep}_laser01", "att_vm_laser01", "att_laser" }.First(c => slots[slot.Value - 1].Contains(c));
                            break;
                        case "tag_grip_attach":
                        case "tag_folding_grip":
                            slot = SlotOf("att_grip");
                            if (slot is not null) baseClass = "att_grip";
                            break;
                        case "tag_scope":
                        case "tag_reflex":
                        case "tag_holo":
                            slot = SlotOf("att_sight");
                            if (slot is not null) baseClass = "att_sight";
                            break;
                    }
                }

                if (slot is null) { notes.Add($"blueprint {cast.Model}: {baseClass} is in no slot, skipped"); continue; }
                parts.Add((new ModelPartSpec(cast.File, ModelPartKind.Attachment), token));
                var model = $"Model(\"models/{attachmentDirectory}att_{token}.mdl\")";
                var lua = new StringBuilder();
                lua.Append(header);
                lua.AppendLine($"ATTACHMENT.Base = \"{baseClass}\"");
                lua.AppendLine($"ATTACHMENT.Name = \"{name}\"");
                lua.AppendLine($"ATTACHMENT.Model = {model}");
                lua.Append(extraProps);
                if (isReceiver)
                    lua.AppendLine("ATTACHMENT.Bodygroups = {\n    [\"receiver\"] = 1,\n    [\"tag_sight\"] = 1\n}");
                lua.AppendLine("ATTACHMENT.CosmeticChange = true");

                // Special / Mastercraft blueprint VFX + custom inspect binding on the Blueprint Receiver.
                if (isReceiver && variantTag.Length > 0)
                {
                    var (inspNorm, inspLarge) = InspectKeysForVariant(variantTag);
                    var hasCustomInspect = inspNorm is not null || inspLarge is not null;
                    var vfxSpec = BlueprintVfx.ResolveSpec(request.BlueprintVfxConfig, request.BlueprintDirectory, hasCustomInspect, title);
                    if (vfxSpec is not null)
                    {
                        if (!vfxByVariant.TryGetValue(variantTag, out var gen))
                        {
                            var vfx = BlueprintVfx.GenerateBlueprintPcf(output, weaponName, variantTag, vfxSpec, request.MwBaseParticlesDirectory, request.BlueprintDirectory);
                            var holo = BlueprintVfx.GenerateInspectHoloAssets(output, weaponName, variantTag, request.BlueprintDirectory, request.SoundDirectory, notes);
                            var receiverClass = $"{swep}_{MwBaseLua.Identifier(token)}";
                            gen = (vfx, vfxSpec, holo, receiverClass, inspNorm, inspLarge, vfxSpec.EnableKillBurst);
                            vfxByVariant[variantTag] = gen;
                            notes.Add($"blueprint VFX {variantTag}: {vfx.RelativePcfPath} ({vfx.AllSystems.Count} systems, theme={vfxSpec.ThemeId})");
                        }

                        var v = gen.Vfx;
                        lua.AppendLine();
                        lua.AppendLine("local BaseClass = GetAttachmentBaseClass(ATTACHMENT.Base)");
                        lua.AppendLine("function ATTACHMENT:Stats(weapon)");
                        lua.AppendLine("    BaseClass.Stats(self, weapon)");
                        lua.AppendLine($"    weapon.Bullet.TracerName = \"{v.TracerSystem}\"");
                        lua.AppendLine($"    weapon.ParticleEffects.MuzzleFlash_Suppressed = \"{v.MuzzleSupSystem}\"");
                        lua.AppendLine($"    weapon.ParticleEffects.Inspect_Flash = \"{v.InspectFlashSystem}\"");
                        lua.AppendLine($"    weapon.ParticleEffects.Inspect_Aura = \"{v.InspectAuraSystem}\"");
                        lua.AppendLine("    local isSup = weapon.ParticleEffects.MuzzleFlash == \"mwb_suppressor_0\"");
                        lua.AppendLine($"    weapon.ParticleEffects.MuzzleFlash = isSup and \"{v.MuzzleSupSystem}\" or \"{v.MuzzleSystem}\"");
                        if (gen.InspectNormal is not null)
                            lua.AppendLine($"    weapon.BlueprintInspect = \"{gen.InspectNormal}\"");
                        if (gen.InspectLarge is not null)
                            lua.AppendLine($"    weapon.BlueprintInspectLarge = \"{gen.InspectLarge}\"");
                        if (gen.Holo is not null)
                            lua.AppendLine($"    weapon.BlueprintInspectHolo = \"{gen.Holo.HoloId}\"");
                        lua.AppendLine($"    weapon.BlueprintImpactEffect = \"{v.ImpactSystem}\"");
                        if (gen.EnableKillBurst)
                            lua.AppendLine($"    weapon.BlueprintKillEffect = \"{v.KillSystem}\"");
                        lua.AppendLine("end");
                        lua.AppendLine();
                        lua.AppendLine("function ATTACHMENT:PostProcess(weapon)");
                        lua.AppendLine("    BaseClass.PostProcess(self, weapon)");
                        lua.AppendLine($"    local isSup = weapon.ParticleEffects.MuzzleFlash == \"mwb_suppressor_0\" or weapon.ParticleEffects.MuzzleFlash == weapon.ParticleEffects.MuzzleFlash_Suppressed");
                        lua.AppendLine($"    weapon.ParticleEffects.MuzzleFlash = isSup and \"{v.MuzzleSupSystem}\" or \"{v.MuzzleSystem}\"");
                        lua.AppendLine("end");
                        lua.AppendLine();
                        var impactNs = gen.Holo?.HoloId ?? MwBaseLua.Identifier($"{weaponName}_{variantTag}");
                        lua.AppendLine("function ATTACHMENT:OnImpact(weapon, dmgInfo, tr)");
                        lua.AppendLine("    if (weapon.BlueprintImpactEffect and (IsFirstTimePredicted() or game.SinglePlayer())) then");
                        lua.AppendLine("        ParticleEffect(weapon.BlueprintImpactEffect, tr.HitPos, tr.HitNormal:Angle())");
                        lua.AppendLine("    end");
                        lua.AppendLine("    if (tr.HitPos and tr.HitNormal and (IsFirstTimePredicted() or game.SinglePlayer())) then");
                        lua.AppendLine("        if (SERVER) then");
                        lua.AppendLine($"            net.Start(\"MWB_BP_ImpactVfx_{impactNs}\", true)");
                        lua.AppendLine("                net.WriteVector(tr.HitPos)");
                        lua.AppendLine("                net.WriteVector(tr.HitNormal)");
                        lua.AppendLine("            net.SendPVS(tr.HitPos)");
                        lua.AppendLine($"        elseif (CLIENT and _G.MWB_BP_SpawnImpact_{impactNs}) then");
                        lua.AppendLine($"            _G.MWB_BP_SpawnImpact_{impactNs}(tr.HitPos, tr.HitNormal)");
                        lua.AppendLine("        end");
                        lua.AppendLine("    end");
                        lua.AppendLine("end");
                    }
                }

                var folder = isReceiver ? "receivers" : FolderOf(baseClass, weaponOutput, swep);
                if (folder == "misc" && !isReceiver)
                {
                    folder = RootBone(cast.File).ToLowerInvariant() switch
                    {
                        "tag_pistolgrip_attach" => "pistolgrips",
                        "tag_silencer" => "muzzles",
                        "tag_laser_attach" => "lasers",
                        "tag_grip_attach" or "tag_folding_grip" => "grips",
                        "tag_scope" or "tag_reflex" or "tag_holo" => "sights",
                        _ => "misc",
                    };
                }
                entries.Add(new(slot.Value, folder, $"{swep}_{MwBaseLua.Identifier(token)}", cast, lua.ToString(), baseClass, isReceiver, variantTag));
                continue;
            }
            // Shared CoD part: reskins the pack's att_cod_ class, or the weapon's own copy of it (grips: pose + barrel bonemerge).
            var packClass = AttachmentPackClass(cast.Base);
            var parent = new[] { $"{swep}_{packClass}", packClass }.FirstOrDefault(item => SlotOf(item) is not null);
            if (parent is null) { notes.Add($"blueprint {cast.Model}: {packClass} is in no slot (not in the attachment pack?), skipped"); continue; }
            var variant = "att_cod_bp_" + MwBaseLua.Identifier(ViewModelAttachmentPrefix().Replace(cast.Model, ""));
            overrides[cast.File] = (variant, packClass["att_cod_".Length..]);
            entries.Add(new(SlotOf(parent)!.Value, FolderOf(parent, weaponOutput, swep), variant, cast,
                header + $"ATTACHMENT.Base = \"{parent}\"\nATTACHMENT.Name = \"{name}\"\nATTACHMENT.Model = Model(\"models/{AttachmentPackModels}{variant}.mdl\")\n"
                + "ATTACHMENT.CosmeticChange = true\n", parent, false, variantTag));
        }

        // Write autorun PCF precache + server kill/dismemberment burst hook per generated blueprint VFX pack.
        var autorunDir = Path.Combine(output, "lua", "autorun");
        foreach (var (variantTag, gen) in vfxByVariant)
        {
            Directory.CreateDirectory(autorunDir);
            var v = gen.Vfx;
            var hookName = $"MWB_BP_KillVfx_{MwBaseLua.Identifier(weaponName)}_{variantTag}";
            var sb = new StringBuilder();
            sb.AppendLine($"-- Generated by Alchemy Stars: Blueprint VFX precache & kill burst for {swep} ({variantTag})");
            sb.AppendLine($"game.AddParticles(\"{v.RelativePcfPath}\")");
            foreach (var sys in v.AllSystems)
                sb.AppendLine($"PrecacheParticleSystem(\"{sys}\")");
            var impactNs = gen.Holo?.HoloId ?? MwBaseLua.Identifier($"{weaponName}_{variantTag}");
            sb.AppendLine($"if (SERVER) then");
            sb.AppendLine($"    util.AddNetworkString(\"MWB_BP_ImpactVfx_{impactNs}\")");
            sb.AppendLine("end");
            if (gen.EnableKillBurst)
            {
                sb.AppendLine();
                sb.AppendLine("if (SERVER) then");
                sb.AppendLine($"    local function {hookName}_OnKill(victim, attacker)");
                sb.AppendLine("        if (not IsValid(victim) or not IsValid(attacker) or not attacker:IsPlayer()) then return end");
                sb.AppendLine("        local wep = attacker:GetActiveWeapon()");
                sb.AppendLine($"        if (not IsValid(wep) or wep:GetClass() ~= \"{swep}\" or not wep.BlueprintKillEffect) then return end");
                sb.AppendLine("        ParticleEffect(wep.BlueprintKillEffect, victim:WorldSpaceCenter(), Angle(0, 0, 0))");
                sb.AppendLine("    end");
                sb.AppendLine($"    hook.Add(\"OnNPCKilled\", \"{hookName}_NPC\", function(npc, attacker) {hookName}_OnKill(npc, attacker) end)");
                sb.AppendLine($"    hook.Add(\"PlayerDeath\", \"{hookName}_PLY\", function(victim, _, attacker) {hookName}_OnKill(victim, attacker) end)");
                sb.AppendLine("end");
            }
            LuaFile.Write(Path.Combine(autorunDir, $"mw_particles_{MwBaseLua.Identifier(weaponName)}_{variantTag}.lua"), sb.ToString());
            if (gen.Holo is { } holo)
            {
                var holoFileName = $"mw_bp_inspect_holo_{MwBaseLua.Identifier(weaponName)}_{variantTag}.lua";
                var staleShared = Path.Combine(autorunDir, holoFileName);
                if (File.Exists(staleShared)) File.Delete(staleShared);
                var autorunClientDir = Path.Combine(autorunDir, "client");
                Directory.CreateDirectory(autorunClientDir);
                LuaFile.Write(
                    Path.Combine(autorunClientDir, holoFileName),
                    BuildInspectHoloLua(swep, gen.ReceiverClass, holo));
            }
        }

        var qcs = WriteAttachmentModels(output, staging, parts.Count == 0 ? [] : [[.. parts]], attachmentDirectory, common, clips);
        if (request.ConvertMaterials && parts.Count > 0)
        {
            (Vector3 Primary, Vector3 Secondary)? vfxTint = vfxByVariant.Values.FirstOrDefault() is { Spec: { Palette: var pal } }
                ? (new Vector3(pal.Primary.R / 255f, pal.Primary.G / 255f, pal.Primary.B / 255f),
                   new Vector3(pal.Secondary.R / 255f, pal.Secondary.G / 255f, pal.Secondary.B / 255f))
                : null;
            notes.AddRange(CodMaterialConverter.Convert(parts.Select(item => item.Part.FilePath), Path.Combine(output, "materials", materials.Replace('/', Path.DirectorySeparatorChar)),
                materials, VmtEnvmapStyle.MwBase, request.MaterialMaxSize, surfaceGgx: request.SurfaceGgx, vfxTint: vfxTint).Select(line => "blueprint material: " + line));
        }
        if (overrides.Count > 0)
        {
            var pack = GenerateAttachmentPack(new(overrides.Keys.ToArray(), "", output, request.MaterialMaxSize, Overrides: overrides, SurfaceGgx: request.SurfaceGgx), modelsOnly: true);
            qcs.AddRange(pack.Qcs);
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                // Optics stencil their own lens shape: point the inherited Optic table at the variant's hide model and lens.
                if (pack.Qcs.Any(qc => Path.GetFileNameWithoutExtension(qc) == entry.Class + "_hide"))
                    entries[i] = entry with { Lua = entry.Lua + $"ATTACHMENT.Optic = {{\n    HideModel = Model(\"models/{AttachmentPackModels}{entry.Class}_hide.mdl\"),\n"
                        + $"    LensHideMaterial = Material(\"{AttachmentPackMaterials}/{entry.Class}_lens\")\n}}\n" };
                else if (overrides.Values.Any(item => item.Class == entry.Class) && !pack.Qcs.Any(qc => Path.GetFileNameWithoutExtension(qc) == entry.Class))
                {
                    notes.Add($"blueprint {entry.Class}: the pack could not convert it, skipped");
                    entries[i] = entry with { Slot = 0 };
                }
            }
        }

        var modules = Path.Combine(output, "lua", "weapons", "mg_base", "modules");
        var weaponId = MwBaseLua.Identifier(weaponName);
        // Remove only our old flat injectors, never third-party Lua in the same addon.
        var injectorRoot = Path.Combine(modules, "injectors");
        if (Directory.Exists(injectorRoot))
            foreach (var old in Directory.GetFiles(injectorRoot, weaponId + "_*.lua"))
                if (File.ReadAllText(old).StartsWith($"-- Generated by Alchemy Stars: CoD blueprint parts for {swep}\n", StringComparison.Ordinal)) File.Delete(old);
        var injectors = Path.Combine(injectorRoot, weaponId);
        Directory.CreateDirectory(injectors);
        var valid = entries.Where(item => item.Slot > 0).ToArray();
        var iconDir = Directory.Exists(Path.Combine(request.BlueprintDirectory, "icons"))
            ? Path.Combine(request.BlueprintDirectory, "icons")
            : request.IconDirectory;
        foreach (var entry in valid)
        {
            var file = Path.Combine(modules, "attachmentss", weaponId, entry.Folder, entry.Class + ".lua");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var material = $"{materials.TrimEnd('/')}/icons/blueprints/{entry.Class}";
            var icon = AttachmentIcon(iconDir, entry.Cast.Model, Path.Combine(output, "materials"), material)
                ?? AttachmentIcon(request.IconDirectory, entry.Cast.Base, Path.Combine(output, "materials"), material);
            if (icon is null && entry.IsReceiver && entry.VariantTag.Length > 0 && Directory.Exists(Path.Combine(iconDir, "icon_weapon")))
            {
                var lootIcon = Path.Combine(iconDir, "icon_weapon", $"loot_icon_weapon_{codWeaponId}_{entry.VariantTag}.png");
                if (File.Exists(lootIcon))
                {
                    CodMaterialConverter.WriteIconVtf(lootIcon, Path.Combine(output, "materials", material.Replace('/', Path.DirectorySeparatorChar) + ".vtf"), 256, 128);
                    File.WriteAllText(Path.Combine(output, "materials", material.Replace('/', Path.DirectorySeparatorChar) + ".vmt"),
                        $"\"UnlitGeneric\"\n{{\n\t\"$basetexture\" \"{material}\"\n\t\"$translucent\" \"1\"\n\t\"$vertexcolor\" \"1\"\n\t\"$vertexalpha\" \"1\"\n}}\n");
                    icon = material;
                }
            }
            var isSpecial = entry.VariantTag.Length > 0 && vfxByVariant.ContainsKey(entry.VariantTag);
            var uiColor = isSpecial ? "CUSTOMIZATION_COLOR_LEGENDARY" : "CUSTOMIZATION_COLOR_RARE";
            LuaFile.Write(file, entry.Lua + $"ATTACHMENT.UIColor = {uiColor}\n"
                + (icon is null ? "" : $"ATTACHMENT.Icon = Material(\"{icon}\")\n"));
            if (icon is null) notes.Add($"blueprint {entry.Cast.Model}: no icon PNG; using the base attachment icon");
        }
        foreach (var slot in valid.GroupBy(item => (item.Slot, item.Folder)))
        {
            var list = string.Join(", ", slot.Select(item => $"\"{item.Class}\""));
            LuaFile.Write(Path.Combine(injectors, $"{weaponId}_{slot.Key.Folder}.lua"),
                $"-- Generated by Alchemy Stars: CoD blueprint parts for {swep}\n\nINJECTOR.SWEPs = {{\"{swep}\"}}\nINJECTOR.Slot = {slot.Key.Slot}\n"
                + $"INJECTOR.Attachment = {{{WrapList(list)}}}\n");
        }

        var hasAkimboPerk = slots.Count > 0 && slots[0].Contains("att_perk_akimbo");
        var presets = Path.Combine(modules, "presets", weaponId);
        foreach (var blueprint in valid.GroupBy(entry => stats?.BlueprintKey(entry.Cast.Model)
            ?? (entry.VariantTag.Length > 0 ? entry.VariantTag : entry.Cast.Model)))
        {
            if (blueprint.GroupBy(entry => entry.Slot).Any(slot => slot.Count() > 1))
            {
                notes.Add($"blueprint preset {blueprint.Key}: multiple parts in one slot, skipped");
                continue;
            }
            Directory.CreateDirectory(presets);
            var title = ResolveBlueprintTitle(blueprint.First().Cast.Model, blueprint.Key);
            var stockEntry = blueprint.FirstOrDefault(e => e.Folder == "stock");
            var hasStockPart = stockEntry is not null;
            var baseStockLua = stockEntry is null ? null
                : Path.Combine(weaponOutput, "lua", "weapons", "mg_base", "modules", "attachmentss", weaponId, "stock", stockEntry.BaseClass + ".lua");
            var stockEnablesAkimbo = baseStockLua is not null && File.Exists(baseStockLua)
                && File.ReadAllText(baseStockLua).Contains("weapon.Akimbo = true", StringComparison.Ordinal);
            var hasAkimboInspect = akimboSpec?.Animations?.Keys.Any(k => k.StartsWith($"Inspect_{blueprint.Key}", StringComparison.OrdinalIgnoreCase)) == true;

            if (stockEnablesAkimbo)
            {
                // The stock itself enables Akimbo (e.g. WSP Akimbo Brace Stock), so keep all blueprint parts for Akimbo and omit stock for Single.
                var akimboList = string.Join(", ", blueprint.OrderBy(e => e.Slot).Select(e => $"\"{e.Class}\""));
                LuaFile.Write(Path.Combine(presets, $"{swep}_bp_{MwBaseLua.Identifier(blueprint.Key)}.lua"),
                    $"-- Generated by Alchemy Stars: CoD blueprint preset (Akimbo) for {swep}\n\nPRESET.Name = \"{MwBaseLua.LuaString(title)}\"\n"
                    + $"PRESET.SWEP = \"{swep}\"\nPRESET.Attachments = {{{WrapList(akimboList)}}}\n");

                var singleList = string.Join(", ", blueprint.Where(e => e.Folder != "stock")
                    .OrderBy(e => e.Slot).Select(e => $"\"{e.Class}\""));
                LuaFile.Write(Path.Combine(presets, $"{swep}_bp_{MwBaseLua.Identifier(blueprint.Key)}_single.lua"),
                    $"-- Generated by Alchemy Stars: CoD blueprint preset (Single) for {swep}\n\nPRESET.Name = \"{MwBaseLua.LuaString(title + " (Single)")}\"\n"
                    + $"PRESET.SWEP = \"{swep}\"\nPRESET.Attachments = {{{WrapList(singleList)}}}\n");
            }
            else if (hasAkimboPerk && hasStockPart && hasAkimboInspect)
            {
                // Official MWBase rule: Akimbo conflicts with non-default Stocks, so emit dual presets.
                var akimboList = string.Join(", ", blueprint.Where(e => e.Folder != "stock")
                    .OrderBy(e => e.Slot).Select(e => $"\"{e.Class}\"").Prepend("\"att_perk_akimbo\""));
                LuaFile.Write(Path.Combine(presets, $"{swep}_bp_{MwBaseLua.Identifier(blueprint.Key)}.lua"),
                    $"-- Generated by Alchemy Stars: CoD blueprint preset (Akimbo) for {swep}\n\nPRESET.Name = \"{MwBaseLua.LuaString(title)}\"\n"
                    + $"PRESET.SWEP = \"{swep}\"\nPRESET.Attachments = {{{WrapList(akimboList)}}}\n");

                var singleList = string.Join(", ", blueprint.OrderBy(e => e.Slot).Select(e => $"\"{e.Class}\""));
                LuaFile.Write(Path.Combine(presets, $"{swep}_bp_{MwBaseLua.Identifier(blueprint.Key)}_single.lua"),
                    $"-- Generated by Alchemy Stars: CoD blueprint preset (Single) for {swep}\n\nPRESET.Name = \"{MwBaseLua.LuaString(title + " (Single)")}\"\n"
                    + $"PRESET.SWEP = \"{swep}\"\nPRESET.Attachments = {{{WrapList(singleList)}}}\n");
            }
            else
            {
                var list = string.Join(", ", blueprint.OrderBy(entry => entry.Slot).Select(entry => $"\"{entry.Class}\""));
                LuaFile.Write(Path.Combine(presets, $"{swep}_bp_{MwBaseLua.Identifier(blueprint.Key)}.lua"),
                    $"-- Generated by Alchemy Stars: CoD blueprint preset for {swep}\n\nPRESET.Name = \"{MwBaseLua.LuaString(title)}\"\n"
                    + $"PRESET.SWEP = \"{swep}\"\nPRESET.Attachments = {{{WrapList(list)}}}\n");
            }
        }
        // Older versions wrote and then deleted pack Lua, leaving an empty ARC9 directory tree.
        var arc9 = Path.Combine(output, "lua", "arc9");
        var arc9Attachments = Path.Combine(arc9, "common", "attachments");
        foreach (var variant in overrides.Values.Select(item => item.Class))
        {
            var old = Path.Combine(arc9Attachments, variant + ".lua");
            if (File.Exists(old) && File.ReadAllText(old) is var text && text.StartsWith("-- mount: ", StringComparison.Ordinal)
                && text.Contains($"ATT.Model = \"models/{AttachmentPackModels}{variant}.mdl\"", StringComparison.Ordinal)) File.Delete(old);
        }
        foreach (var folder in new[] { arc9Attachments, Path.Combine(arc9, "common"), arc9 })
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        notes.Add($"blueprints: {valid.Length} parts -> {output}");
        return qcs;
    }

    private static string BuildInspectHoloLua(string swep, string receiverClass, GeneratedInspectHolo holo)
    {
        static string LuaArray(IReadOnlyList<string> items) =>
            items.Count == 0 ? "{}" : "{" + string.Join(", ", items.Select(s => $"\"{MwBaseLua.LuaString(s)}\"")) + "}";

        var id = MwBaseLua.Identifier(holo.HoloId);
        var screenFxArr = LuaArray(holo.ScreenShaderMaterials);
        var songsArr = LuaArray(holo.SongSounds);
        var p1Arr = LuaArray(holo.Phase1Sounds);
        var p2Arr = LuaArray(holo.Phase2Sounds);
        var p3Arr = LuaArray(holo.Phase3Sounds);

        return $$"""
            -- Generated by Alchemy Stars: Custom GMod VCS shader inspect show, world impact VFX & synced audio for {{swep}} ({{holo.HoloId}})
            if (SERVER) then return end

            local HOLO_ID = "{{holo.HoloId}}"
            local SWEP_CLASS = "{{swep}}"
            local RECEIVER_CLASS = "{{receiverClass}}"

            hook.Remove("RenderScreenspaceEffects", "MWB_BP_InspectHolo_{{id}}")
            hook.Remove("HUDPaint", "MWB_BP_InspectHolo_{{id}}")

            local matReadyFx, matSetFx, matGoFx, matRibbonFx, matImpactRingFx, matImpactFlameFx = nil, nil, nil, nil, nil, nil
            local matGoBanner, matFlareStar, matBeam, matWisp, matFinaleStar = nil, nil, nil, nil, nil
            local screenFxPaths = {{screenFxArr}}
            local screenFxMats = {}
            local matsLoaded = false

            local function ensureMaterials()
                if (matsLoaded) then return end
                matsLoaded = true
                matReadyFx = Material("{{holo.ReadyShaderMaterial}}")
                matSetFx = Material("{{holo.SetShaderMaterial}}")
                matGoFx = Material("{{holo.GoShaderMaterial}}")
                matRibbonFx = Material("{{holo.RibbonShaderMaterial}}")
                matImpactRingFx = Material("{{holo.ImpactRingShaderMaterial}}")
                matImpactFlameFx = Material("{{holo.ImpactFlameShaderMaterial}}")
                matGoBanner = Material("{{holo.GoBannerMaterial}}")
                matFlareStar = Material("{{holo.FlareStarMaterial}}")
                matBeam = Material("{{holo.BeamMaterial}}")
                matWisp = Material("{{holo.WispMaterial}}")
                matFinaleStar = Material("{{holo.FinaleStarMaterial}}")
                for i, p in ipairs(screenFxPaths) do
                    screenFxMats[i] = Material(p)
                end
            end

            local songSounds = {{songsArr}}
            local phase1Sounds = {{p1Arr}}
            local phase2Sounds = {{p2Arr}}
            local phase3Sounds = {{p3Arr}}

            local activeChannels = {}
            local activePatches = {}
            local sessionGen = 0
            local isPlaying = false
            local lastFrame = -1
            local playedP2 = false
            local playedP3 = false

            local prevEyeAng = nil
            local lagYaw = 0
            local lagPitch = 0

            local activeImpacts = {}
            local MAX_IMPACTS = 16

            local function stopSounds()
                sessionGen = sessionGen + 1
                if (not isPlaying and #activeChannels == 0 and #activePatches == 0) then return end
                for i = 1, #activeChannels do
                    local ch = activeChannels[i]
                    if (ch and IsValid(ch) and ch.Stop) then
                        ch:Stop()
                    end
                end
                for i = 1, #activePatches do
                    local p = activePatches[i]
                    if (p) then p:Stop() end
                end
                activeChannels = {}
                activePatches = {}
                isPlaying = false
                lastFrame = -1
                playedP2 = false
                playedP3 = false
            end

            local function playPatchFallback(ply, path, vol)
                if (not IsValid(ply) or not CreateSound) then return end
                local patch = CreateSound(ply, path)
                if (not patch) then return end
                patch:SetSoundLevel(0)
                patch:PlayEx(vol, 100)
                activePatches[#activePatches + 1] = patch
            end

            local function playStem(ply, path, vol, gen)
                if (sound and sound.PlayFile) then
                    local ok = pcall(sound.PlayFile, "sound/" .. path, "noplay noblock", function(chan)
                        if (gen ~= sessionGen or not isPlaying) then
                            if (chan and chan.Stop) then chan:Stop() end
                            return
                        end
                        if (not chan) then
                            playPatchFallback(ply, path, vol)
                            return
                        end
                        if (chan.SetVolume) then chan:SetVolume(vol) end
                        chan:Play()
                        activeChannels[#activeChannels + 1] = chan
                    end)
                    if (not ok) then
                        playPatchFallback(ply, path, vol)
                    end
                else
                    playPatchFallback(ply, path, vol)
                end
            end

            local function playBatch(ply, list, vol, gen)
                for i = 1, #list do
                    playStem(ply, list[i], vol, gen)
                end
            end

            local function startShow(ply)
                stopSounds()
                isPlaying = true
                local gen = sessionGen
                if (#songSounds > 0) then
                    playStem(ply, songSounds[math.random(1, #songSounds)], 0.68, gen)
                end
                playBatch(ply, phase1Sounds, 0.72, gen)
            end

            local function isHoloWeapon(wep)
                return IsValid(wep)
                    and wep:GetClass() == SWEP_CLASS
                    and not wep:HasFlag("Customizing")
                    and (wep.BlueprintInspectHolo == HOLO_ID or (wep.HasAttachment and wep:HasAttachment(RECEIVER_CLASS)))
            end

            local function attachWorldPos(vm, names)
                if (not IsValid(vm) or not vm.LookupAttachment) then return nil end
                for i = 1, #names do
                    local idx = vm:LookupAttachment(names[i])
                    if (idx and idx > 0) then
                        local att = vm:GetAttachment(idx)
                        if (att and att.Pos) then
                            return att.Pos
                        end
                    end
                end
                return nil
            end

            local function vmIsBlueprintInspect(vm)
                if (not IsValid(vm)) then return false, -1 end
                if (isstring(vm.m_LastSequenceIndex) and string.find(string.lower(vm.m_LastSequenceIndex), "inspect_v", 1, true)) then
                    local seq = vm.GetSequence and vm:GetSequence() or -1
                    return true, seq
                end
                if (isstring(vm.m_LastAnim) and string.find(string.lower(vm.m_LastAnim), "inspect_v", 1, true)) then
                    local seq = vm.GetSequence and vm:GetSequence() or -1
                    return true, seq
                end
                if (vm.GetSequence and vm.GetSequenceName) then
                    local seq = vm:GetSequence()
                    if (seq and seq >= 0) then
                        local seqName = string.lower(vm:GetSequenceName(seq) or "")
                        if (string.find(seqName, "inspect_v", 1, true)) then
                            return true, seq
                        end
                    end
                end
                return false, -1
            end

            local function getInspectState(wep)
                local vmR = wep.GetViewModel and wep:GetViewModel() or nil
                local vmL = wep.GetViewModelLeft and wep:GetViewModelLeft() or nil
                local activeVm, seq = nil, -1
                local okR, seqR = vmIsBlueprintInspect(vmR)
                if (okR) then
                    activeVm, seq = vmR, seqR
                else
                    local okL, seqL = vmIsBlueprintInspect(vmL)
                    if (okL) then
                        activeVm, seq = vmL, seqL
                    end
                end
                if (not IsValid(activeVm)) then return nil end
                local animTbl = (wep.GetAnimation and isstring(activeVm.m_LastSequenceIndex)) and wep:GetAnimation(activeVm.m_LastSequenceIndex) or nil
                local dur = (animTbl and animTbl.Length and animTbl.Length > 0) and animTbl.Length
                    or ((seq >= 0 and activeVm.SequenceDuration and activeVm:SequenceDuration(seq)) or 0)
                if (dur <= 0) then dur = 375 / 30 end
                local cyc = activeVm:GetCycle() or 0
                if (cyc >= 0.995) then return nil end
                local f = cyc * dur * 30
                return vmR, vmL, f
            end

            local function matOk(m)
                return m ~= nil and not (m.IsError and m:IsError())
            end

            local function cameraBillboardAng(eyeAng, extraPitch, extraYaw, extraRoll)
                local a = Angle(eyeAng.p, eyeAng.y, eyeAng.r)
                a:RotateAroundAxis(a:Up(), -90)
                a:RotateAroundAxis(a:Forward(), 90)
                if (extraYaw and extraYaw ~= 0) then a:RotateAroundAxis(a:Right(), extraYaw) end
                if (extraPitch and extraPitch ~= 0) then a:RotateAroundAxis(a:Forward(), extraPitch) end
                if (extraRoll and extraRoll ~= 0) then a:RotateAroundAxis(a:Up(), extraRoll) end
                return a
            end

            local function drawShaderQuad3D(mat, center, rightVec, upVec, w, h)
                if (not matOk(mat) or w <= 0.01 or h <= 0.01) then return end
                local hr = rightVec * (w * 0.5)
                local hu = upVec * (h * 0.5)
                local tl = center - hr + hu
                local tr = center + hr + hu
                local br = center + hr - hu
                local bl = center - hr - hu
                render.SetMaterial(mat)
                local ok, err = pcall(function()
                    mesh.Begin(MATERIAL_QUADS, 1)
                        mesh.Position(tl); mesh.TexCoord(0, 0, 0); mesh.AdvanceVertex()
                        mesh.Position(tr); mesh.TexCoord(0, 1, 0); mesh.AdvanceVertex()
                        mesh.Position(br); mesh.TexCoord(0, 1, 1); mesh.AdvanceVertex()
                        mesh.Position(bl); mesh.TexCoord(0, 0, 1); mesh.AdvanceVertex()
                    mesh.End()
                end)
                if (not ok) then
                    ErrorNoHalt("[MWB_BP_ShaderQuad] " .. tostring(err) .. "\n")
                end
            end

            local function drawFlareStar(x, y, size, ang, r, g, b, a)
                if (not matOk(matFlareStar) or a <= 2) then return end
                surface.SetMaterial(matFlareStar)
                surface.SetDrawColor(r, g, b, math.Clamp(math.floor(a), 0, 255))
                surface.DrawTexturedRectRotated(x, y, size, size, ang)
            end

            local function drawProjectorBeam(startPos, endPos, width, alpha)
                if (not matOk(matBeam) or alpha <= 2) then return end
                render.SetMaterial(matBeam)
                render.DrawBeam(startPos, endPos, width, 0, 1, Color(255, 115, 235, math.Clamp(math.floor(alpha), 0, 255)))
                render.DrawBeam(startPos, endPos, width * 0.42, 0, 1, Color(255, 240, 255, math.Clamp(math.floor(alpha * 0.9), 0, 255)))
            end

            local function drawGoldenRibbonShader3D(pts, width, alpha, t, intensity, seed)
                if (#pts < 2 or not matOk(matRibbonFx) or alpha <= 2) then return end
                local n = #pts
                matRibbonFx:SetFloat("$c0_x", t)
                matRibbonFx:SetFloat("$c0_y", math.Clamp(alpha / 255, 0, 1))
                matRibbonFx:SetFloat("$c0_z", intensity or 1.15)
                matRibbonFx:SetFloat("$c0_w", seed or 0)
                render.SetMaterial(matRibbonFx)
                local white = Color(255, 255, 255, 255)
                render.StartBeam(n)
                for i = 1, n do
                    local u = (i - 1) / (n - 1)
                    local taper = math.pow(math.sin(u * math.pi), 0.36)
                    render.AddBeam(pts[i], width * (0.35 + 0.65 * taper), u, white)
                end
                render.EndBeam()
            end

            local function slicePolyline(fullPts, startFrac, endFrac)
                local total = #fullPts
                if (total < 2 or endFrac <= startFrac + 0.01) then return {} end
                local i0 = math.max(1, math.floor(1 + startFrac * (total - 1)))
                local i1 = math.min(total, math.ceil(1 + endFrac * (total - 1)))
                local out = {}
                for i = i0, i1 do
                    out[#out + 1] = fullPts[i]
                end
                return out
            end

            local function pulseWarmLight(ply, pos, intensity, brightnessMul)
                if (not DynamicLight or not IsValid(ply) or intensity <= 0.02) then return end
                local dl = DynamicLight(ply:EntIndex() + 901)
                if (not dl) then return end
                dl.pos = pos
                dl.r = 255
                dl.g = 148
                dl.b = 38
                dl.brightness = (brightnessMul or 2.4) * intensity
                dl.Decay = 1800
                dl.Size = 115
                dl.DieTime = CurTime() + 0.07
            end

            local function spawnImpact(pos, normal)
                if (not pos or not normal) then return end
                ensureMaterials()
                local n = normal:GetNormalized()
                if (n:LengthSqr() < 0.01) then n = Vector(0, 0, 1) end
                local ref = math.abs(n.z) < 0.9 and Vector(0, 0, 1) or Vector(1, 0, 0)
                local tRight = n:Cross(ref):GetNormalized()
                local tUp = tRight:Cross(n):GetNormalized()

                local sparks = {}
                for i = 1, 3 do
                    local dir = (n * math.Rand(0.85, 1.55) + VectorRand() * 0.95):GetNormalized()
                    sparks[i] = {
                        vel = dir * math.Rand(95, 195),
                        size = math.Rand(7, 13),
                        rot = math.Rand(0, 360)
                    }
                end

                activeImpacts[#activeImpacts + 1] = {
                    pos = pos,
                    normal = n,
                    tRight = tRight,
                    tUp = tUp,
                    t0 = CurTime(),
                    seed = math.Rand(0, 1),
                    sparks = sparks
                }
                while (#activeImpacts > MAX_IMPACTS) do
                    table.remove(activeImpacts, 1)
                end

                if (DynamicLight) then
                    local dl = DynamicLight(math.random(12000, 12999))
                    if (dl) then
                        dl.pos = pos + n * 4
                        dl.r = 255
                        dl.g = 65
                        dl.b = 215
                        dl.brightness = 2.2
                        dl.Decay = 1600
                        dl.Size = 85
                        dl.DieTime = CurTime() + 0.09
                    end
                end
            end

            _G["MWB_BP_SpawnImpact_" .. HOLO_ID] = spawnImpact
            net.Receive("MWB_BP_ImpactVfx_" .. HOLO_ID, function()
                local pos = net.ReadVector()
                local normal = net.ReadVector()
                spawnImpact(pos, normal)
            end)

            hook.Add("EntityFireBullets", "MWB_BP_MuzzleLight_{{id}}", function(ent)
                local ply = LocalPlayer()
                if (not IsValid(ply) or ent ~= ply) then return end
                local wep = ply:GetActiveWeapon()
                if (not isHoloWeapon(wep)) then return end
                local eyeAng = ply:EyeAngles()
                pulseWarmLight(ply, ply:EyePos() + eyeAng:Forward() * 18 - eyeAng:Up() * 3, 1.0, 2.6)
            end)

            local function drawWorldImpacts(eyeAng)
                if (#activeImpacts == 0) then return end
                local now = CurTime()
                local camRight = eyeAng:Right()
                local camUp = eyeAng:Up()
                local idx = 1
                while (idx <= #activeImpacts) do
                    local imp = activeImpacts[idx]
                    local dt = now - imp.t0
                    local age = dt / 0.42
                    if (age >= 1.0) then
                        table.remove(activeImpacts, idx)
                    else
                        -- Layer 1: Surface-flat high-contrast spinning pink/white vortex ring (4:27)
                        local rAge = math.Clamp(dt / 0.36, 0, 1)
                        if (rAge < 1.0 and matOk(matImpactRingFx)) then
                            local ringSz = 24 + 14 * rAge
                            matImpactRingFx:SetFloat("$c0_x", rAge)
                            matImpactRingFx:SetFloat("$c0_y", 0)
                            matImpactRingFx:SetFloat("$c0_z", 1 - rAge * rAge)
                            matImpactRingFx:SetFloat("$c0_w", imp.seed)
                            drawShaderQuad3D(matImpactRingFx, imp.pos + imp.normal * 0.45, imp.tRight, imp.tUp, ringSz, ringSz)
                        end

                        -- Layer 2: Upright camera-yaw-aligned cel-shaded hot-magenta flame plume (4:27)
                        if (matOk(matImpactFlameFx)) then
                            local upDir = math.abs(imp.normal.z) > 0.55 and Vector(0, 0, 1) or imp.normal
                            local fRight = camRight - upDir * camRight:Dot(upDir)
                            if (fRight:LengthSqr() < 0.01) then fRight = imp.tRight else fRight:Normalize() end
                            matImpactFlameFx:SetFloat("$c0_x", age)
                            matImpactFlameFx:SetFloat("$c0_y", 1)
                            matImpactFlameFx:SetFloat("$c0_z", 1 - age * age)
                            matImpactFlameFx:SetFloat("$c0_w", imp.seed)
                            drawShaderQuad3D(matImpactFlameFx, imp.pos + upDir * 13, fRight, upDir, 22, 34)
                        end

                        -- Layer 3: 3 physically bouncing golden-orange spiky starburst sparks
                        if (matOk(matFinaleStar)) then
                            local spAlpha = math.Clamp(math.floor((1 - age) * 255), 0, 255)
                            render.SetMaterial(matFinaleStar)
                            for s = 1, #imp.sparks do
                                local sp = imp.sparks[s]
                                local p = imp.pos + sp.vel * dt + Vector(0, 0, -190 * dt * dt)
                                local distAbove = (p - imp.pos):Dot(imp.normal)
                                if (distAbove < 0.5) then
                                    p = p + imp.normal * (0.5 - distAbove * 1.6)
                                end
                                render.DrawSprite(p, sp.size * (1 - age * 0.45), sp.size * (1 - age * 0.45), Color(255, 215, 145, spAlpha))
                            end
                        end

                        idx = idx + 1
                    end
                end
            end

            local function drawCircleShader3D(mat, pos, rightVec, upVec, fwdVec, diam, alpha, t, flipFlash, modeFlags, discScale)
                if (alpha <= 2 or not matOk(mat)) then return end
                mat:SetFloat("$c0_x", t)
                mat:SetFloat("$c0_y", math.Clamp(alpha / 255, 0, 1))
                mat:SetFloat("$c0_z", flipFlash or 0)
                mat:SetFloat("$c0_w", modeFlags or 0)
                if (discScale) then
                    mat:SetFloat("$c1_x", discScale)
                end
                drawShaderQuad3D(mat, pos, rightVec, upVec, diam, diam)
            end

            hook.Add("Think", "MWB_BP_InspectHolo_Sound_{{id}}", function()
                if (not isPlaying and #activeChannels == 0 and #activePatches == 0) then return end
                local ply = LocalPlayer()
                if (not IsValid(ply) or not ply:Alive()) then stopSounds(); return end
                local wep = ply:GetActiveWeapon()
                if (not isHoloWeapon(wep)) then
                    stopSounds()
                    return
                end
                local _, _, f = getInspectState(wep)
                if (not f) then stopSounds() end
            end)

            hook.Add("PostDrawTranslucentRenderables", "MWB_BP_InspectHolo_{{id}}", function(bDrawingDepth, bDrawingSkybox)
                if (bDrawingDepth or bDrawingSkybox) then return end
                local ply = LocalPlayer()
                if (not IsValid(ply) or not ply:Alive()) then stopSounds(); return end

                local eyePos = EyePos()
                local eyeAng = EyeAngles()

                -- World-space combat anime bullet impacts (normal depth test so walls occlude properly)
                if (#activeImpacts > 0) then
                    ensureMaterials()
                    drawWorldImpacts(eyeAng)
                end

                local wep = ply:GetActiveWeapon()
                if (not isHoloWeapon(wep)) then
                    stopSounds()
                    return
                end
                local vm, vmL, f = getInspectState(wep)
                if (not f) then stopSounds(); return end

                ensureMaterials()

                if (not isPlaying or f < lastFrame - 10) then
                    startShow(ply)
                end
                lastFrame = f
                if (not playedP2 and f >= 134) then
                    playedP2 = true
                    playBatch(ply, phase2Sounds, 0.78, sessionGen)
                end
                if (not playedP3 and f >= 295) then
                    playedP3 = true
                    playBatch(ply, phase3Sounds, 0.75, sessionGen)
                end

                local dt = math.Clamp(RealFrameTime(), 0.001, 0.1)
                if (prevEyeAng) then
                    local dYaw = math.AngleDifference(eyeAng.y, prevEyeAng.y)
                    local dPitch = math.AngleDifference(eyeAng.p, prevEyeAng.p)
                    lagYaw = math.Clamp(lagYaw + dYaw * 0.45, -4, 4)
                    lagPitch = math.Clamp(lagPitch + dPitch * 0.45, -4, 4)
                end
                prevEyeAng = Angle(eyeAng.p, eyeAng.y, eyeAng.r)
                local damp = math.min(1, dt * 8)
                lagYaw = lagYaw * (1 - damp)
                lagPitch = lagPitch * (1 - damp)

                local fwd = eyeAng:Forward()
                local right = eyeAng:Right()
                local up = eyeAng:Up()
                local t = CurTime()

                local muzzleR = attachWorldPos(vm, {"muzzle", "tag_flash", "tag_weapon_focus", "tag_sling"})
                    or (eyePos + fwd * 16 + right * 7 - up * 4)
                local muzzleL = (IsValid(vmL) and attachWorldPos(vmL, {"muzzle", "tag_flash", "tag_weapon_focus", "tag_sling"}))
                    or (eyePos + fwd * 16 - right * 7 - up * 4)

                cam.IgnoreZ(true)
                local ok, err = pcall(function()
                    -- Beat 0 (f=13..28): Brief warm golden glint on right gun synced to vfx_mtx_s1_inspect_anime_gun_flash
                    if (f >= 13 and f <= 28) then
                        local gInt = math.sin(math.Clamp((f - 13) / 15, 0, 1) * math.pi)
                        pulseWarmLight(ply, muzzleR, gInt * 0.9)
                    end

                    -- Beat 1 (f=32..88): Right READY! circle (GPU shader, zero square box, no pink beam, no text) + lush HDR golden treble-hook spiral ribbon (4:35)
                    if (f >= 32 and f <= 70) then
                        local reveal = math.Clamp((f - 32) / 15, 0, 1)
                        local retract = math.Clamp((f - 54) / 16, 0, 1)
                        local rAlpha = 255 * (1 - math.pow(retract, 1.8)) * math.Clamp(reveal * 2.5, 0, 1)
                        local baseOrig = eyePos + fwd * 33 - right * (lagYaw * 0.16) + up * (lagPitch * 0.12)

                        local fullMain = {}
                        for i = 0, 39 do
                            local s = i / 39
                            local rx, ry
                            if (s < 0.50) then
                                local u = s / 0.50
                                rx = 2.0 + math.sin(u * math.pi * 0.78) * 3.8
                                ry = -5.6 + u * 9.0
                            else
                                local u = (s - 0.50) / 0.50
                                local ang = -0.15 + u * math.pi * 1.52
                                rx = 2.9 + math.cos(ang) * (2.8 - u * 1.05)
                                ry = 4.0 + math.sin(ang) * (2.6 - u * 0.72)
                            end
                            fullMain[#fullMain + 1] = baseOrig + right * rx + up * ry
                        end
                        drawGoldenRibbonShader3D(slicePolyline(fullMain, retract * 0.85, reveal), 4.8, rAlpha, t, 1.25, 0.0)

                        local fullAccent = {}
                        for i = 0, 22 do
                            local s = i / 22
                            local ax = 3.2 + s * 4.8 - math.sin(s * math.pi) * 0.9
                            local ay = 5.8 + math.sin(s * math.pi * 0.85) * 1.4 - s * 0.8
                            fullAccent[#fullAccent + 1] = baseOrig + right * ax + up * ay
                        end
                        drawGoldenRibbonShader3D(slicePolyline(fullAccent, retract * 0.7, reveal), 2.2, rAlpha * 0.90, t, 1.15, 0.35)

                        if (matOk(matFlareStar)) then
                            local starPos = eyePos + fwd * 30 + right * 7.6 - up * 5.2
                            local sAng = cameraBillboardAng(eyeAng, 0, 0, 18 + t * 14)
                            cam.Start3D2D(starPos, sAng, 0.020)
                                drawFlareStar(0, 0, 118 * (0.75 + 0.25 * math.sin(t * 14)), 0, 255, 225, 165, rAlpha)
                            cam.End3D2D()
                        end
                        pulseWarmLight(ply, muzzleR, (rAlpha / 255) * 0.95)
                    end

                    if (f >= 38 and f <= 88) then
                        local bobR = math.sin(t * 2.2 + 1.1) * 0.22
                        local anchorR = eyePos + fwd * 34 + right * (8.8 - lagYaw * 0.18) + up * (3.6 + bobR + lagPitch * 0.14)
                        local circlePosR = LerpVector(0.22, anchorR, muzzleR + fwd * 18 + up * 6)
                        local popScale = 1
                        local alpha = 255
                        if (f < 45) then
                            local p = math.Clamp((f - 38) / 7, 0, 1)
                            popScale = (0.18 + 0.82 * p) * (1 + math.sin(p * math.pi) * 0.18)
                            alpha = 255 * math.Clamp(p * 1.4, 0, 1)
                        elseif (f > 80) then
                            local p = math.Clamp((88 - f) / 8, 0, 1)
                            popScale = 0.65 + 0.35 * p
                            alpha = 255 * p
                        end
                        drawCircleShader3D(matReadyFx, circlePosR, right, up, fwd, 8.4 * popScale, alpha, t + 1.1, 0, 0, 0.68)
                    end

                    -- Beat 2 (f=75..106): Left READY! circle (GPU shader) + lush twin parallel HDR golden ribbons (4:36)
                    if (f >= 75 and f <= 106) then
                        local reveal = math.Clamp((f - 75) / 13, 0, 1)
                        local fade = math.Clamp((106 - f) / 10, 0, 1)
                        local twinAlpha = 255 * fade * math.Clamp(reveal * 2.2, 0, 1)
                        local baseOrig = eyePos + fwd * 33 - right * (lagYaw * 0.16) + up * (lagPitch * 0.12)

                        local arc1, arc2 = {}, {}
                        for i = 0, 31 do
                            local s = i / 31
                            local x1 = -6.0 + math.sin(s * math.pi) * 5.2 - s * 0.3
                            local y1 = -5.4 + s * 13.0
                            arc1[#arc1 + 1] = baseOrig + right * x1 + up * y1
                            local x2 = -6.4 + math.sin(s * math.pi) * 3.9 - s * 0.15
                            local y2 = -5.0 + s * 12.2
                            arc2[#arc2 + 1] = baseOrig + right * x2 + up * y2
                        end
                        drawGoldenRibbonShader3D(slicePolyline(arc1, 0, reveal), 3.8, twinAlpha, t, 1.25, 0.2)
                        drawGoldenRibbonShader3D(slicePolyline(arc2, 0, reveal), 2.6, twinAlpha * 0.92, t, 1.15, 0.6)
                        pulseWarmLight(ply, muzzleL, (twinAlpha / 255) * 0.92)
                    end

                    if (f >= 76 and f < 100) then
                        local bobL = math.sin(t * 2.2) * 0.22
                        local anchorL = eyePos + fwd * 34 + right * (-8.2 - lagYaw * 0.18) + up * (5.2 + bobL + lagPitch * 0.14)
                        local circlePosL = LerpVector(0.22, anchorL, muzzleL + fwd * 18 + up * 6)
                        local popScale = 1
                        local alpha = 255
                        if (f < 82) then
                            local p = math.Clamp((f - 76) / 6, 0, 1)
                            popScale = (0.18 + 0.82 * p) * (1 + math.sin(p * math.pi) * 0.18)
                            alpha = 255 * math.Clamp(p * 1.4, 0, 1)
                        end
                        drawCircleShader3D(matReadyFx, circlePosL, right, up, fwd, 8.4 * popScale, alpha, t, 0, 0, 0.68)
                    end

                    -- Beat 3 (f=100..134): Dual 3D horizontal disc-flip READY! -> SET! (zero square box)
                    if (f >= 100 and f < 134) then
                        local bobL = math.sin(t * 2.2) * 0.24
                        local bobR = math.sin(t * 2.2 + 1.1) * 0.24
                        local anchorL = eyePos + fwd * 34 + right * (-9.8 - lagYaw * 0.18) + up * (7.2 + bobL + lagPitch * 0.14)
                        local anchorR = eyePos + fwd * 34 + right * (9.6 - lagYaw * 0.18) + up * (6.6 + bobR + lagPitch * 0.14)
                        local circlePosL = LerpVector(0.20, anchorL, muzzleL + fwd * 18 + up * 6)
                        local circlePosR = LerpVector(0.20, anchorR, muzzleR + fwd * 18 + up * 6)

                        local flipPitch = 0
                        local isSet = f >= 105
                        local flipFlash = 0
                        if (f >= 100 and f <= 110) then
                            if (f < 105) then
                                flipPitch = math.Clamp((f - 100) / 5, 0, 1) * 87
                            else
                                flipPitch = -87 * (1 - math.Clamp((f - 105) / 5, 0, 1))
                            end
                            flipFlash = math.sin(math.Clamp((f - 100) / 10, 0, 1) * math.pi)
                        end
                        local rad = math.rad(flipPitch)
                        local upFlip = up * math.cos(rad) + fwd * math.sin(rad)
                        local curMat = isSet and matSetFx or matReadyFx
                        drawCircleShader3D(curMat, circlePosL, right, upFlip, fwd, 8.6, 255, t, flipFlash, 0, 0.68)
                        drawCircleShader3D(curMat, circlePosR, right, upFlip, fwd, 8.6, 255, t + 1.1, flipFlash, 0, 0.68)
                    end

                    -- Beat 4 (f=134..164): GO! Showcase (4:38) — mirrored GPU GO! circles + muzzle-origin crossing X lasers + giant arched "G O !" + 8 swirling wisps
                    if (f >= 134 and f <= 164) then
                        local inP = math.Clamp((f - 134) / 7, 0, 1)
                        local outP = math.Clamp((164 - f) / 10, 0, 1)
                        local goAlpha = 255 * math.Clamp(inP * 1.6, 0, 1) * outP
                        local pop = (0.35 + 0.65 * inP) * (1 + math.sin(inP * math.pi) * 0.16)
                        local expand = f > 154 and (1 + ((f - 154) / 10) * 0.16) or 1

                        local anchorL = eyePos + fwd * 34 + right * (-9.4 - lagYaw * 0.18) + up * (8.9 + lagPitch * 0.14)
                        local anchorR = eyePos + fwd * 34 + right * (9.4 - lagYaw * 0.18) + up * (8.7 + lagPitch * 0.14)
                        local goFlash = math.sin(math.Clamp((f - 134) / 8, 0, 1) * math.pi) * 0.78

                        -- Crossing thin magenta laser X shooting straight from BOTH MUZZLE TIPS through top-center coral star
                        local starTopPos = eyePos + fwd * 34.5 + up * (9.6 + lagPitch * 0.15) - right * (lagYaw * 0.18)
                        drawProjectorBeam(muzzleL, starTopPos + (starTopPos - muzzleL):GetNormalized() * 5, 0.42, goAlpha * 0.90)
                        drawProjectorBeam(muzzleR, starTopPos + (starTopPos - muzzleR):GetNormalized() * 5, 0.42, goAlpha * 0.90)

                        -- Mirrored left (mode=-2) & right (mode=+2) GPU GO! circles with golden orbital arcs (zero square box)
                        drawCircleShader3D(matGoFx, anchorL, right, up, fwd, 9.0 * pop * expand, goAlpha, t, goFlash, -2, 0.80)
                        drawCircleShader3D(matGoFx, anchorR, right, up, fwd, 9.0 * pop * expand, goAlpha, t + 0.9, goFlash, 2, 0.80)

                        -- Center arched "G O !" banner (720x360), top-center giant coral-red 4-point star & 8 large swirling cel-shaded magenta wisps
                        local centerPos = eyePos + fwd * 35 + up * (3.8 + lagPitch * 0.15) - right * (lagYaw * 0.20)
                        local centerAng = cameraBillboardAng(eyeAng, lagPitch * 0.4, -lagYaw * 0.7, 0)
                        cam.Start3D2D(centerPos, centerAng, 0.024)
                            surface.SetAlphaMultiplier(1)
                            if (matOk(matGoBanner)) then
                                local bw = 720 * pop * expand
                                local bh = 360 * pop * expand
                                surface.SetMaterial(matGoBanner)
                                surface.SetDrawColor(255, 255, 255, math.Clamp(math.floor(goAlpha), 0, 255))
                                surface.DrawTexturedRect(-bw * 0.5, -bh * 0.5 - 24, bw, bh)
                            end
                            local topPulse = 0.88 + 0.24 * math.sin(t * 10)
                            drawFlareStar(0, -242, 275 * topPulse * pop, math.sin(t * 1.4) * 5, 255, 85, 110, goAlpha)
                            drawFlareStar(0, -242, 140 * topPulse * pop, math.sin(t * 1.4) * 5, 255, 245, 235, goAlpha * 0.88)
                            drawFlareStar(-445, 32, 130 * topPulse, -12, 255, 240, 195, goAlpha * 0.92)
                            drawFlareStar(445, -185, 102 * topPulse, 8, 255, 240, 195, goAlpha * 0.88)
                            drawFlareStar(-495, 215, 155 * topPulse, 14, 255, 175, 75, goAlpha * 0.82)

                            if (matOk(matWisp)) then
                                local wispSeeds = {
                                    {-105, 195, 128, -28, 1.0},
                                    {-42, 140, 145, 18, 1.25},
                                    { 16, 215, 116, -42, 0.9},
                                    { 64, 122, 155, 32, 1.15},
                                    {108, 192, 132, -15, 1.05},
                                    {-68, 86, 114, 48, 1.3},
                                    { 38, 66, 120, -35, 1.1},
                                    {-16, 242, 138, 12, 0.95}
                                }
                                local riseProgress = math.Clamp((f - 134) / 30, 0, 1)
                                surface.SetMaterial(matWisp)
                                surface.SetDrawColor(255, 255, 255, math.Clamp(math.floor(goAlpha * 0.96), 0, 255))
                                for wi = 1, #wispSeeds do
                                    local ws = wispSeeds[wi]
                                    local wx = ws[1] + math.sin(t * 4.5 + wi * 1.3) * 28
                                    local wy = ws[2] - riseProgress * 64 * ws[5]
                                    local wSize = ws[3] * (0.78 + 0.30 * math.sin(t * 6.0 + wi))
                                    local wRot = ws[4] + t * 55 * ((wi % 2 == 0) and 1 or -1)
                                    surface.DrawTexturedRectRotated(wx, wy, wSize, wSize, wRot)
                                end
                            end
                        cam.End3D2D()

                        pulseWarmLight(ply, eyePos + fwd * 18, (goAlpha / 255) * 0.78)
                    end

                    -- Beat 5 (f=156..303): Center 3D Anime Screen — ONE GPU shader pass (SDF HDR bloom, 22-band glitch, sheen, scanlines, CRT collapse)
                    if (f >= 156 and f <= 303) then
                        local sx, sy, sAlpha = 1, 1, 1
                        if (f < 164) then
                            local p = math.Clamp((f - 156) / 8, 0, 1)
                            local overshoot = 1 + math.sin(p * math.pi) * 0.14
                            sx = (0.18 + 0.82 * p) * overshoot
                            sy = (0.08 + 0.92 * (p * p)) * overshoot
                            sAlpha = math.Clamp(p * 1.5, 0, 1)
                        elseif (f >= 296) then
                            local p = math.Clamp((f - 296) / 7, 0, 1)
                            if (p < 0.65) then
                                local q = p / 0.65
                                sy = math.max(0.025, 1 - q * 0.975)
                                sx = 1 + q * 0.08
                            else
                                local q = (p - 0.65) / 0.35
                                sy = 0.025 * (1 - q * 0.7)
                                sx = math.max(0.01, 1.08 * (1 - q))
                                sAlpha = 1 - q
                            end
                        end

                        local hoverY = math.sin(t * 2.0) * 0.22
                        local screenPos = eyePos + fwd * 36 + up * (3.6 + hoverY + lagPitch * 0.16) - right * (lagYaw * 0.22)
                        local screenAng = cameraBillboardAng(eyeAng, lagPitch * 0.5, -lagYaw * 0.85, 0)

                        if (f <= 170) then
                            local beamAlpha = 255 * math.Clamp((170 - f) / 14, 0, 1) * 0.72
                            drawProjectorBeam(muzzleL, screenPos - right * 5.2 - up * 5.4, 1.2, beamAlpha)
                            drawProjectorBeam(muzzleR, screenPos + right * 5.2 - up * 5.4, 1.2, beamAlpha)
                        end

                        local glitchAmt = ((f >= 156 and f <= 163) or (f >= 205 and f <= 208) or (f >= 248 and f <= 251) or (f >= 295 and f <= 300)) and 1.0 or 0.0
                        local collapseFlash = f >= 297 and math.sin(math.Clamp((f - 297) / 6, 0, 1) * math.pi) or 0.0
                        local poseIdx = f < 207 and 1 or (f < 250 and 2 or 3)
                        local sMat = screenFxMats[math.min(poseIdx, #screenFxMats)]
                        if (matOk(sMat)) then
                            sMat:SetFloat("$c0_x", t)
                            sMat:SetFloat("$c0_y", glitchAmt)
                            sMat:SetFloat("$c0_z", collapseFlash)
                            sMat:SetFloat("$c0_w", sAlpha)
                            drawShaderQuad3D(sMat, screenPos, screenAng:Forward(), -screenAng:Right(), 32.0 * sx, 20.0 * sy)
                        end

                        -- 8 dramatic two-tone 4-point lens-flare stars around the screen
                        cam.Start3D2D(screenPos, screenAng, 0.024)
                            surface.SetAlphaMultiplier(1)
                            local w = 900 * sx
                            local h = 522 * sy
                            local stars = {
                                {-0.30, -0.51, 130, 255, 80, 125},
                                { 0.50, -0.34, 110, 255, 245, 200},
                                { 0.48,  0.46, 125, 255, 80, 125},
                                {-0.49,  0.04,  88, 255, 245, 200},
                                {-0.68, -0.58,  98, 255, 80, 125},
                                { 0.72, -0.54, 145, 255, 245, 200},
                                { 0.74,  0.14, 115, 255, 80, 125},
                                {-0.70,  0.44,  76, 255, 245, 200}
                            }
                            for i = 1, #stars do
                                local st = stars[i]
                                local driftX = math.sin(t * 1.8 + i * 1.4) * 14
                                local driftY = math.cos(t * 1.5 + i * 1.9) * 10
                                local pulse = 0.50 + 0.50 * math.sin(t * 5.2 + i * 2.3)
                                drawFlareStar(st[1] * w + driftX, st[2] * h + driftY, st[3] * (0.72 + 0.42 * pulse), math.sin(t * 0.8 + i) * 6, st[4], st[5], st[6], (sAlpha * 255) * (0.45 + 0.55 * pulse))
                            end
                        cam.End3D2D()
                    end

                    -- Beat 6 (f=299..336): Massive Golden-White Finale Starburst (4:44)
                    if (f >= 299 and f <= 336) then
                        local fp = math.Clamp((f - 299) / 9, 0, 1)
                        local outP = math.Clamp((336 - f) / 18, 0, 1)
                        local fAlpha = 255 * math.Clamp(fp * 2.0, 0, 1) * outP
                        local fScale
                        if (f < 308) then
                            fScale = (0.20 + 0.80 * fp) * (1 + math.sin(fp * math.pi) * 0.24)
                        else
                            fScale = 0.58 + 0.42 * outP
                        end

                        local finPos = eyePos + fwd * 35 + up * (4.2 + lagPitch * 0.14) - right * (lagYaw * 0.18)
                        local finAng = cameraBillboardAng(eyeAng, lagPitch * 0.4, -lagYaw * 0.65, 0)

                        if (f >= 300 and f <= 318) then
                            local lAlpha = 255 * math.Clamp((318 - f) / 18, 0, 1) * 0.55
                            drawProjectorBeam(muzzleL, finPos, 0.42, lAlpha)
                            drawProjectorBeam(muzzleR, finPos, 0.42, lAlpha)
                        end

                        cam.Start3D2D(finPos, finAng, 0.024)
                            surface.SetAlphaMultiplier(1)
                            if (matOk(matFinaleStar)) then
                                local sSize = 460 * fScale
                                surface.SetMaterial(matFinaleStar)
                                surface.SetDrawColor(255, 255, 255, math.Clamp(math.floor(fAlpha), 0, 255))
                                surface.DrawTexturedRectRotated(0, -18, sSize, sSize, 12 + (f - 299) * 0.18)
                            end
                            drawFlareStar(0, -18, 220 * fScale, 12, 255, 255, 250, fAlpha * 0.90)

                            local drift = math.Clamp((f - 299) / 37, 0, 1)
                            local finStars = {
                                {-380,  -30, 108, 255,  88, 108, -32,  -6},
                                { 155, -135, 118, 255,  88, 108,  18, -22},
                                { 295, -280,  92, 255, 245, 200,  34, -26},
                                { 410,  -25, 112, 255, 245, 200,  42,  -4},
                                { 465,  145, 122, 255, 220, 130,  36,  18},
                                { -95,   95,  64, 255, 252, 235, -16,  14}
                            }
                            for si = 1, #finStars do
                                local st = finStars[si]
                                local pulse = 0.65 + 0.35 * math.sin(t * 9.5 + si * 1.9)
                                local sx = st[1] + st[7] * drift
                                local sy = st[2] + st[8] * drift
                                drawFlareStar(sx, sy, st[3] * pulse * (0.65 + 0.35 * outP), math.sin(t * 1.2 + si) * 5, st[4], st[5], st[6], fAlpha * (0.55 + 0.45 * pulse))
                            end
                        cam.End3D2D()

                        if (f <= 324) then
                            pulseWarmLight(ply, eyePos + fwd * 18, (math.Clamp((324 - f) / 24, 0, 1)) * 0.85)
                        end
                    end
                end)
                cam.IgnoreZ(false)
                if (not ok) then
                    ErrorNoHalt("[MWB_BP_InspectHolo] " .. tostring(err) .. "\n")
                end
            end)
            """.Replace("\r\n", "\n") + "\n";
    }

    /// <summary>The attachmentss folder MwBaseLua put a class in (barrels, mags, sights...), "misc" when unknown.</summary>
    private static string FolderOf(string baseClass, string weaponOutput, string swep)
    {
        var own = Path.Combine(weaponOutput, "lua", "weapons", "mg_base", "modules", "attachmentss", swep[3..]);
        var file = Directory.Exists(own) ? Directory.GetFiles(own, baseClass + ".lua", SearchOption.AllDirectories).FirstOrDefault() : null;
        return file is not null ? Path.GetFileName(Path.GetDirectoryName(file)!)
            : baseClass.StartsWith("att_cod_", StringComparison.Ordinal) ? (baseClass.Contains("grip", StringComparison.Ordinal) ? "grips" : "sights") : "misc";
    }

    /// <summary>Wraps a comma list at ~120 columns like the official injectors (akilo47_receivers.lua).</summary>
    private static string WrapList(string list)
    {
        var text = new StringBuilder();
        var line = 0;
        foreach (var item in list.Split(", "))
        {
            if (line > 0 && line + item.Length > 110) { text.Append('\n'); line = 0; }
            else if (line > 0) { text.Append(' '); line++; }
            text.Append(item).Append(',');
            line += item.Length + 1;
        }
        return text.ToString().TrimEnd(',');
    }

    [GeneratedRegex(@"_(?:v)?(\d+)$", RegexOptions.IgnoreCase)] private static partial Regex BlueprintVariant();
    [GeneratedRegex(@"^(vm_.+?)_((?:att_)?vm_.+)$", RegexOptions.IgnoreCase)] private static partial Regex BlueprintStem();
    [GeneratedRegex(@"\{[^{}]*\}")] private static partial Regex CustomizationSlot();
    [GeneratedRegex("\"([^\"]+)\"")] private static partial Regex QuotedClass();
}

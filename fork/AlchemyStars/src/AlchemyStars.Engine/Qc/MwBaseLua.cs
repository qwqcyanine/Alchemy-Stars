using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace AlchemyStars.Engine;

/// <param name="Groups">Attachment groups (same root bone): token + root bone; the first entry is the default.</param>
/// <param name="Sequences">Compiled sequence name, frame count at 30 fps, and the 9031 mag-in frame if any.</param>
/// <param name="Bodygroups">Single-file layout: viewmodel bodygroup name per group (attachments switch it instead of loading a model).</param>
/// <param name="CodStats">COD20 numbers of this gun (Cod20Stats); null keeps the placeholder stats.</param>
/// <param name="CodPartMods">Per part token: its COD20 modifier scales, written into the part's ATTACHMENT:Stats.</param>
/// <param name="CodPartNames">Per part token: its COD20 display name (ATTACHMENT.Name), e.g. "Thorn-90 Barrel".</param>
/// <param name="SubCategory">Spawn menu group under "Modern Warfare"; empty = <see cref="MwBaseLua.SubCategoryOf"/>.</param>
/// <param name="Icon">vgui/entities and vgui/spawnicons icons were written (QcProjectGenerator.WeaponIcon).</param>
/// <param name="PartIcons">Per part token: material path of its CoD UI icon (ATTACHMENT.Icon).</param>
/// <param name="CodGripPoses">att_cod_* grip class -> its baked left-hand pose layer (set by the weapon's copy of that pack grip).</param>
/// <param name="PackParts">CoD attachment pack parts (category, class, mount bone) next to the output, added to the matching slots.</param>
/// <param name="MagazineRounds">Per magazine token: j_ammo bones (top round first) of the gun's magazine (j_mag1) and the offhand one (j_mag2).</param>
/// <summary>Native MW Base Akimbo (<c>SWEP.AkimboConfig</c> in <c>akimbo.lua</c>, compiled by <c>mw_loader.lua</c>).</summary>
public sealed record MwBaseAkimboSpec(
    string RightViewModel,
    string LeftViewModel,
    string? LeftWorldModel = null,
    string AdditiveSequence = "akimbo_additive_v3",
    bool NeutralSprint = true,
    bool StableLocomotion = true,
    IReadOnlyDictionary<string, (string SourceKey, string[] Sequences, int Frames, float Fps, int? MagFrame)>? Animations = null);

/// <summary>Optional native TPIK override (<c>SWEP.TPIK</c>, read by <c>sh_tpik.lua</c>).</summary>
public sealed record MwBaseTpikConfig(
    bool NoTpik = false,
    bool NoLeftHand = false,
    bool ForceLeftHand = false,
    float? PropDist = null);

public sealed record MwBaseWeapon(
    string Name,
    string ViewModel,
    string WorldModel,
    string AttachmentModels,
    IReadOnlyList<(string Token, string Root)[]> Groups,
    IReadOnlyList<(string Name, int Frames, int? MagFrame)> Sequences,
    IReadOnlyList<string> GripLayers,
    string PrintName = "",
    IReadOnlyList<string>? Bodygroups = null,
    IReadOnlyDictionary<string, (string[] Current, string[] Reserve)>? MagazineRounds = null,
    IReadOnlyList<bool>? EmptyDefaults = null,
    IReadOnlySet<string>? Suppressed = null,
    CodFireSet? Fire = null,
    IReadOnlySet<string>? Mounts = null,
    IReadOnlyDictionary<string, HashSet<string>>? BarrelMounts = null,
    bool LaserRail = false,
    IReadOnlyDictionary<string, Dictionary<string, (Vector3 P, Quaternion Q)>>? BarrelTags = null,
    IReadOnlyDictionary<string, string>? CodGripPoses = null,
    Cod20Stats.Weapon? CodStats = null,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, float>>? CodPartMods = null,
    IReadOnlyDictionary<string, string>? CodPartNames = null,
    IReadOnlyDictionary<string, string>? PartIcons = null,
    IReadOnlyList<(string Category, string Class, string Mount)>? PackParts = null,
    string SubCategory = "",
    bool Icon = false,
    MwBaseAkimboSpec? Akimbo = null,
    MwBaseTpikConfig? Tpik = null,
    string UnderbarrelGlStyle = "mike203",
    IReadOnlySet<string>? HideOnWorldModel = null,
    bool? IsRevolverOverride = null);

/// <summary>
/// Writes a drop-in MW Base (mg_base) SWEP: lua/weapons/mg_&lt;name&gt;/{shared,animations,customization}.lua plus one
/// ATTACHMENT file per part under lua/weapons/mg_base/modules/attachmentss/&lt;name&gt;/. Layout and keys follow the
/// decompiled mg_akilo47 / mg_mw2_m13se packs. Gameplay numbers are placeholders to tune.
/// </summary>
public static partial class MwBaseLua
{
    private const float Fps = 30;

    // MW Base animation key -> candidate sequences (first present wins; several = random pick).
    private static readonly (string Key, string[] Sequences)[] AnimationKeys =
    [
        ("Draw", ["draw"]), ("Holster", ["holster"]), ("Equip", ["draw_first", "draw"]),
        ("Reload", ["reload"]), ("Reload_Empty", ["reload_empty"]),
        ("Reload_Fast", ["reload_fast"]), ("Reload_Empty_Fast", ["reload_empty_fast"]),
        ("Reload_Start", ["reload_start"]), ("Reload_Loop", ["reload_loop", "insert"]), ("Reload_End", ["reload_end"]),
        ("Fire", ["fire"]), ("Fire_Last", ["fire_last"]), ("Fire_Ads", ["ads_fire", "fire_ads"]),
        ("Ads_In", ["ads_in"]), ("Ads_Out", ["ads_out"]),
        // Sprint_In holds its last frame (the sprint pose) while sprint_loop plays as a pose-parameter layer.
        ("Sprint_In", ["sprint_in"]), ("Sprint_Out", ["sprint_out"]),
        ("Super_Sprint_In", ["super_sprint_in"]), ("Super_Sprint_Out", ["super_sprint_out"]),
        ("Firemode_Auto", ["semi_off"]), ("Firemode_Semi", ["semi_on"]),
        // No inspect fallback for Inspect_Empty: task_inspect plays Inspect when it is nil, and a copy of the plain clip
        // would bypass the magazine's Inspect = Inspect_Xmag swap (empty gun with a 50 mag inspected the 30 mag).
        ("Inspect", ["inspect"]), ("Inspect_Empty", ["inspect_empty"]),
        ("Jog_Out", ["jog_out"]), ("Land", ["jog_out"]),
        ("Melee", ["melee_miss_01", "melee_miss_02", "melee_miss_03"]),
        ("Melee_Hit", ["melee_hit_01", "melee_hit_02", "melee_hit_03"]),
        // MW Base Christmas 2026 underbarrel grenade launcher (M203 / GP25 / FN40GL)
        ("GL_Idle", ["gl_idle"]), ("GL_On", ["gl_to_gl", "gl_togrenade"]), ("GL_Off", ["gl_to_idle", "gl_fromgrenade"]),
        ("GL_Draw", ["gl_draw"]), ("GL_Holster", ["gl_holster"]),
        ("GL_Fire", ["gl_fire"]), ("GL_Fire_Ads", ["gl_fire_ads"]),
        ("GL_Ads_In", ["gl_ads_up", "gl_ads_in"]), ("GL_Ads_Out", ["gl_ads_down", "gl_ads_out"]),
        ("GL_Reload", ["gl_reload"]), ("GL_Reload_Fast", ["gl_reload_fast"]),
        ("GL_Inspect", ["gl_inspect"]), ("GL_Melee", ["gl_melee"]), ("GL_Melee_Hit", ["gl_melee_hit"]),
        ("GL_Sprint_In", ["gl_sprint_in"]), ("GL_Sprint_Out", ["gl_sprint_out"]),
        ("GL_Super_Sprint_In", ["gl_super_sprint_in"]), ("GL_Super_Sprint_Out", ["gl_super_sprint_out"]),
        ("GL_Jog_Out", ["gl_jog_out"]),
        // MW Base Christmas 2026 underbarrel shotgun (12-Gauge Deputy / Masterkey)
        ("MK01_Idle", ["mk01_idle"]), ("MK01_On", ["mk01_to_mk01"]), ("MK01_Off", ["mk01_to_idle"]),
        ("MK01_Draw", ["mk01_draw"]), ("MK01_Holster", ["mk01_holster"]),
        ("MK01_Fire", ["mk01_fire"]), ("MK01_Fire_Ads", ["mk01_fire_ads"]),
        ("MK01_Ads_In", ["mk01_ads_up", "mk01_ads_in"]), ("MK01_Ads_Out", ["mk01_ads_down", "mk01_ads_out"]),
        ("MK01_Reload_Start", ["mk01_reload_start"]), ("MK01_Reload_Loop", ["mk01_reload_loop"]), ("MK01_Reload_End", ["mk01_reload_end"]),
        ("MK01_Inspect", ["mk01_inspect"]), ("MK01_Melee", ["mk01_melee"]), ("MK01_Melee_Hit", ["mk01_melee_hit"]),
        ("MK01_Sprint_In", ["mk01_sprint_in"]), ("MK01_Sprint_Out", ["mk01_sprint_out"]),
        ("MK01_Super_Sprint_In", ["mk01_super_sprint_in"]), ("MK01_Super_Sprint_Out", ["mk01_super_sprint_out"]),
        ("MK01_Jog_Out", ["mk01_jog_out"]),
    ];

    // Magazine variants CoD ships per reload/inspect clip (reload_smag, reload_xmag, reload_drum, reload_20rd, reload_50rd).
    private static readonly (string Variant, string Suffix)[] MagVariants = [("smag", "_Smag"), ("xmag", "_Xmag"), ("drum", "_Drum")];
    [GeneratedRegex(@"^reload_(smag|xmag|drum|\d+rd)$", RegexOptions.IgnoreCase)] private static partial Regex MagVariantSeq();

    // Root bone of an attachment part -> MW Base base class (category).
    private static readonly Dictionary<string, string> Bases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["tag_barrel_attach"] = "att_barrel", ["tag_mag_attach"] = "att_magazine", ["tag_stock_attach"] = "att_stock",
        ["tag_pistolgrip_attach"] = "att_pistolgrip", ["tag_grip_attach"] = "att_grip", ["tag_folding_grip"] = "att_grip",
        ["tag_scope"] = "att_sight", ["tag_silencer"] = "att_muzzle", ["tag_flash_attachment"] = "att_muzzle",
        ["tag_laser_attach"] = "att_laser", ["tag_rail_attach"] = "att_rail", ["tag_trigger_attach"] = "att_miscellaneous",
    };

    private static string? SharedCategoryOf(string baseClass) => baseClass switch
    {
        "att_sight" => "sights",
        "att_muzzle" => "muzzles",
        "att_laser" => "lasers",
        "att_grip" => "grips",
        _ => null,
    };

    private static string VariantSuffix(string variant) => variant.ToLowerInvariant() switch
    {
        "smag" => "_Smag",
        "xmag" => "_Xmag",
        "drum" => "_Drum",
        var other => "_" + other,
    };

    private static string[] DiscoverMagVariants(IReadOnlyDictionary<string, (string Name, int Frames, int? MagFrame)> sequences)
    {
        var list = new List<string>();
        foreach (var (v, _) in MagVariants)
            if (sequences.ContainsKey("reload_" + v)) list.Add(v);
        foreach (var key in sequences.Keys.Order(StringComparer.OrdinalIgnoreCase))
        {
            var m = MagVariantSeq().Match(key);
            if (!m.Success) continue;
            var v = m.Groups[1].Value.ToLowerInvariant();
            if (!list.Contains(v, StringComparer.OrdinalIgnoreCase))
                list.Add(v);
        }
        return [.. list];
    }

    private static string? FindVariantSequence(IReadOnlyDictionary<string, (string Name, int Frames, int? MagFrame)> sequences, string baseSeq, string variant)
    {
        var after = $"{baseSeq}_{variant}";
        if (sequences.ContainsKey(after)) return after;
        if (baseSeq.EndsWith("_fast", StringComparison.OrdinalIgnoreCase))
        {
            var before = $"{baseSeq[..^5]}_{variant}_fast";
            if (sequences.ContainsKey(before)) return before;
        }
        return null;
    }

    private static string? ResolveMagVariant(string token, int rounds, int? defaultMag, IReadOnlyDictionary<string, (string Name, int Frames, int? MagFrame)> sequences)
    {
        var available = DiscoverMagVariants(sequences);
        if (available.Length == 0) return null;
        if (defaultMag is { } std && rounds == std) return null;
        var exactRd = $"{rounds}rd";
        if (available.Contains(exactRd, StringComparer.OrdinalIgnoreCase)) return exactRd;
        if (token.StartsWith("drum", StringComparison.OrdinalIgnoreCase) && available.Contains("drum", StringComparer.OrdinalIgnoreCase))
            return "drum";
        if (defaultMag is { } d)
        {
            if (rounds < d)
            {
                if (available.Contains("smag", StringComparer.OrdinalIgnoreCase)) return "smag";
                var smaller = available.Where(v => v.EndsWith("rd", StringComparison.OrdinalIgnoreCase) && int.TryParse(v[..^2], out var n) && n <= rounds)
                    .OrderByDescending(v => int.Parse(v[..^2], CultureInfo.InvariantCulture)).FirstOrDefault();
                if (smaller is not null) return smaller;
                var nearestSmall = available.Where(v => v.EndsWith("rd", StringComparison.OrdinalIgnoreCase) && int.TryParse(v[..^2], out var n) && n < d)
                    .OrderBy(v => Math.Abs(int.Parse(v[..^2], CultureInfo.InvariantCulture) - rounds)).FirstOrDefault();
                if (nearestSmall is not null) return nearestSmall;
            }
            else if (rounds > d)
            {
                if (available.Contains("xmag", StringComparer.OrdinalIgnoreCase)) return "xmag";
                var larger = available.Where(v => v.EndsWith("rd", StringComparison.OrdinalIgnoreCase) && int.TryParse(v[..^2], out var n) && n >= rounds)
                    .OrderBy(v => int.Parse(v[..^2], CultureInfo.InvariantCulture)).FirstOrDefault();
                if (larger is not null) return larger;
                var nearestLarge = available.Where(v => v.EndsWith("rd", StringComparison.OrdinalIgnoreCase) && int.TryParse(v[..^2], out var n) && n > d)
                    .OrderBy(v => Math.Abs(int.Parse(v[..^2], CultureInfo.InvariantCulture) - rounds)).FirstOrDefault();
                if (nearestLarge is not null) return nearestLarge;
            }
        }
        return QcAttachments.MagVariant(rounds, defaultMag) is { } fallback && available.Contains(fallback, StringComparer.OrdinalIgnoreCase)
            ? fallback : null;
    }

    private static readonly HashSet<string> NamedDefaultBases = new(StringComparer.OrdinalIgnoreCase)
    {
        "att_barrel", "att_pistolgrip", "att_magazine", "att_stock", "att_rail",
        "att_grip", "att_sight", "att_muzzle", "att_laser",
    };

    /// <summary>Returns the lua/ root that was written.</summary>
    public static string Write(string output, MwBaseWeapon weapon)
    {
        var root = Path.Combine(output, "lua");
        var className = "mg_" + Identifier(weapon.Name);
        var swep = Path.Combine(root, "weapons", className);
        var attachments = Path.Combine(root, "weapons", "mg_base", "modules", "attachmentss", Identifier(weapon.Name));
        Directory.CreateDirectory(swep);
        Directory.CreateDirectory(attachments);
        var names = weapon.Sequences.ToDictionary(item => item.Name, StringComparer.OrdinalIgnoreCase);
        var emitAkimbo = weapon.Akimbo is not null && !names.ContainsKey("reload_loop") && !names.ContainsKey("insert");

        LuaFile.Write(Path.Combine(swep, "shared.lua"), Shared(weapon, className, emitAkimbo));
        LuaFile.Write(Path.Combine(swep, "animations.lua"), Animations(names, weapon.CodStats));
        if (emitAkimbo)
            LuaFile.Write(Path.Combine(swep, "akimbo.lua"), AkimboLua(weapon, weapon.Akimbo!));

        // Magazine capacity and smag/xmag/drum/Nrd reloads come from the part names (mag_20_9p vs the default mag_30_9p).
        var defaultMag = weapon.Groups.Select(group => QcAttachments.Capacity(group[0].Token)).FirstOrDefault(rounds => rounds is not null);
        var slots = new List<string>();
        var sharedCustomClasses = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var barrels = weapon.Groups.Where(group => Bases.GetValueOrDefault(group[0].Root) == "att_barrel").SelectMany(group => group).ToArray();
        var muzzleCarriers = barrels.Where(item => weapon.Suppressed?.Contains(item.Token) != true).ToArray();
        var muzzleOnBarrel = weapon.Bodygroups is null && muzzleCarriers.Length > 0
            && muzzleCarriers.All(item => weapon.BarrelMounts?.GetValueOrDefault(item.Token)?.Contains("tag_silencer") == true);

        foreach (var (group, index) in weapon.Groups.Select((group, index) => (group, index)))
        {
            var groupBaseClass = Bases.GetValueOrDefault(group[0].Root, "att_base");
            var mergeCategory = weapon.Bodygroups is null ? SharedCategoryOf(groupBaseClass) : null;
            var classes = new List<string>();
            if (mergeCategory is null && weapon.EmptyDefaults?[index] == true)
            {
                // Optional extras (grip tapes): a model-less first entry keeps the slot empty by default.
                var none = $"{className}_no_{Identifier(QcAttachments.SlotName(group.Select(item => item.Token)))}";
                classes.Add(none);
                // Single-file: the group's blank bodygroup comes after its parts.
                var blank = weapon.Bodygroups is { } groups ? $"ATTACHMENT.Bodygroups = {{[\"{groups[index]}\"] = {group.Length}}}\n" : "";
                LuaFile.Write(AttachmentFile(attachments, groupBaseClass, none),
                    $"ATTACHMENT.Base = \"{groupBaseClass}\"\nATTACHMENT.Name = \"None\"\n" + blank);
            }
            foreach (var ((token, rootBone), value) in group.Select((item, value) => (item, value)))
            {
                var attClass = $"{className}_{Identifier(token)}";
                classes.Add(attClass);
                var baseClass = Bases.GetValueOrDefault(rootBone, "att_base");
                // Bodygroup value = position in the group (meshes list each part in order, blank last).
                var visual = weapon.Bodygroups is { } bodygroups
                    ? $"ATTACHMENT.Bodygroups = {{[\"{bodygroups[index]}\"] = {value}}}\n"
                    : $"ATTACHMENT.Model = Model(\"{weapon.AttachmentModels}att_{token}.mdl\")\n";
                var bonemerge = mergeCategory == "muzzles" && muzzleOnBarrel ? "ATTACHMENT.BonemergeToCategory = {\"Barrels\"}\n" : "";
                var rounds = weapon.MagazineRounds is { } lists && lists.TryGetValue(token, out var list) ? list : ((string[], string[])?)null;
                var hideWorld = weapon.HideOnWorldModel?.Contains(token) == true ? "ATTACHMENT.ShowOnWorldModel = false\n" : "";
                var isFactoryDefault = mergeCategory is null && value == 0 && weapon.EmptyDefaults?[index] != true;
                var displayName = FormatAttachmentDisplayName(token, baseClass, weapon.CodPartNames?.GetValueOrDefault(token), isFactoryDefault);
                var nameLine = displayName is null ? "" : $"ATTACHMENT.Name = \"{LuaText(displayName)}\"\n";
                var isAkimboStock = emitAkimbo && baseClass == "att_stock"
                    && displayName is not null && displayName.Contains("Akimbo", StringComparison.OrdinalIgnoreCase);
                LuaFile.Write(AttachmentFile(attachments, baseClass, attClass),
                    $"ATTACHMENT.Base = \"{baseClass}\"\n{nameLine}"
                    + (weapon.PartIcons?.GetValueOrDefault(token) is { } icon ? $"ATTACHMENT.Icon = Material(\"{icon}\")\n" : "") + visual + bonemerge + hideWorld + Excluded(weapon, token, baseClass, names, isAkimboStock) + RoundLists(rounds)
                    + Stats(token, defaultMag, weapon.Suppressed?.Contains(token) == true, names, weapon.CodPartMods?.GetValueOrDefault(token), isAkimboStock));
            }
            if (mergeCategory is not null)
            {
                if (!sharedCustomClasses.TryGetValue(mergeCategory, out var list))
                    sharedCustomClasses[mergeCategory] = list = [];
                list.AddRange(classes);
            }
            else
            {
                slots.Add(Slot(classes));
            }
        }
        // Official guns keep a receiver slot (mg_akilo47 {"att_receiver"}): blueprint receivers inject into it.
        if (weapon.Bodygroups is null) slots.Add(Slot(["att_receiver"]));
        var isSingleShot = string.Equals(weapon.CodStats?.FireType?.Trim(), "Single", StringComparison.OrdinalIgnoreCase);
        slots.Insert(0, PerkSlot(attachments, className, names, emitAkimbo, !isSingleShot));
        slots.AddRange(SharedSlots(weapon, attachments, className, names, sharedCustomClasses));
        LuaFile.Write(Path.Combine(swep, "customization.lua"),
            "AddCSLuaFile()\n\n" + SuppressorStats(weapon.Fire) + "\n-- One table per slot; the first entry is equipped by default.\nSWEP.Customization = {\n"
            + string.Join("\n\n", slots) + "\n}\n\n-- NECESSARY: loads custom attachments from other authors\nrequire(\"mw_utils\")\nmw_utils.LoadInjectors(SWEP)\n");
        return root;
    }

    // MW Base suppressors (att_vm_silencer*) and integrally suppressed barrels call weapon:doSuppressorStats(); mg_base has
    // no default, so a weapon without it errors on equip. akilo47 swaps Primary.Sound to its .suppressed alias here.
    private static string SuppressorStats(CodFireSet? fire) => $$"""
        function SWEP:doSuppressorStats()
        {{(fire?.Suppressed is { } sup ? $"    self.Primary.Sound = Sound(\"{sup}\")\n" : "")}}{{(fire?.SuppressedAds is { } supAds ? $"    self.Primary.AdsSound = Sound(\"{supAds}\")\n" : "")}}    self.Reverb = {
                RoomScale = 50000,
                Sounds = {
                    Outside = {
                        Layer = Sound("Atmo_SMG_Sup.Outside"),
                        Reflection = Sound("Reflection_ARSUP.Outside")
                    },

                    Inside = {
                        Layer = Sound("Atmo_AR_Sup.Inside"),
                        Reflection = Sound("Reflection_ARSUP.Inside")
                    }
                }
            }
            self.ParticleEffects.MuzzleFlash = self.ParticleEffects.MuzzleFlash_Suppressed
        end

        """;

    /// <summary>
    /// att_magazine round lists: BulletList keeps the old count until the 9031 ResetBullets event (where j_mag1 turns into
    /// the new magazine), ReserveBulletList always shows the incoming magazine. Without them every round stays visible.
    /// </summary>
    private static string RoundLists((string[] Current, string[] Reserve)? rounds)
    {
        if (rounds is not { } lists) return "";
        static string List(string name, string[] bones) => $"ATTACHMENT.{name} = {{\n"
            + string.Concat(bones.Select((bone, index) => $"    [{index + 1}] = {{\"{bone}\"}},\n")) + "}\n";
        return "\n-- round, bone name (top round first)\n" + List("BulletList", lists.Current) + "\n" + List("ReserveBulletList", lists.Reserve);
    }

    /// <summary>
    /// Stats that follow from the part itself: magazine capacity and its smag/xmag reload/inspect animations, and the
    /// suppressed sound/flash of an integrally suppressed barrel. Handling numbers (ADS speed, range) are left to tune.
    /// </summary>
    private static string Stats(string token, int? defaultMag, bool suppressed, IReadOnlyDictionary<string, (string Name, int Frames, int? MagFrame)> sequences,
        IReadOnlyDictionary<string, float>? codMods, bool isAkimboStock = false)
    {
        var filteredMods = codMods is null ? null
            : isAkimboStock ? codMods.Where(kv => !string.Equals(kv.Key, "hip_spread_max_scale", StringComparison.OrdinalIgnoreCase))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase)
            : codMods;
        var lines = new List<string>(filteredMods is null ? [] : Cod20Stats.StatLines(filteredMods));
        if (isAkimboStock)
        {
            lines.Add("weapon.Akimbo = true");
            lines.Add("weapon.VModel = weapon.AkimboVModel or weapon.VModel");
            lines.Add("if (weapon.Cone) then");
            lines.Add("    weapon.Cone.Hip = weapon.Cone.Hip * 1.25");
            lines.Add("    weapon.Cone.Max = weapon.Cone.Max * 1.25");
            lines.Add("    weapon.Cone.Increase = weapon.Cone.Increase * 1.15");
            lines.Add("end");
            lines.Add("if (weapon.Primary and weapon.Secondary) then");
            lines.Add("    weapon.Secondary.Ammo = weapon.Primary.Ammo");
            lines.Add("end");
        }
        if (QcAttachments.Capacity(token) is { } rounds)
        {
            lines.Add($"weapon.Primary.ClipSize = {rounds}");
            if (ResolveMagVariant(token, rounds, defaultMag, sequences) is { } variant)
            {
                var suffix = VariantSuffix(variant);
                foreach (var key in MagVariantKeys(sequences, variant))
                    lines.Add($"weapon.Animations.{key} = weapon.Animations.{key}{suffix}");
            }
        }
        if (suppressed) lines.Add("weapon:doSuppressorStats()");
        if (lines.Count == 0) return "";
        return "\nlocal BaseClass = GetAttachmentBaseClass(ATTACHMENT.Base)\nfunction ATTACHMENT:Stats(weapon)\n    BaseClass.Stats(self, weapon)\n"
            + string.Concat(lines.Select(line => $"    {line}\n")) + "end\n";
    }

    /// <summary>
    /// Perk slot like the official automatic rifles (mg_mike4 / mg_kilo433 customization.lua): "att_perk" (none) first,
    /// then MW Base's shared perks. Sleight of Hand needs this weapon's fast reloads, so it gets its own attachment
    /// (attachment_vm_ar_akilo47_perk_soh). The perk slot comes first: Stats run in slot order, so a magazine's
    /// Reload = Reload_Xmag afterwards picks up the fast variant soh put there.
    /// </summary>
    private static string PerkSlot(string attachments, string className, IReadOnlyDictionary<string, (string Name, int Frames, int? MagFrame)> sequences, bool allowAkimbo, bool allowBurstPerk)
    {
        var perks = new List<string> { "att_perk" };
        var swaps = new List<string>();
        foreach (var suffix in DiscoverMagVariants(sequences).Select(VariantSuffix).Prepend(""))
        foreach (var (slow, fast) in new[] { ("reload", "reload_fast"), ("reload_empty", "reload_empty_fast") })
        {
            var variant = suffix.Length == 0 ? "" : suffix[1..].ToLowerInvariant();
            var hasSlow = variant.Length == 0 ? sequences.ContainsKey(slow) : FindVariantSequence(sequences, slow, variant) is not null;
            var hasFast = variant.Length == 0 ? sequences.ContainsKey(fast) : FindVariantSequence(sequences, fast, variant) is not null;
            if (!hasSlow || !hasFast) continue;
            var key = slow == "reload" ? "Reload" : "Reload_Empty";
            swaps.Add($"    weapon.Animations.{key}{suffix} = weapon.Animations.{key}_Fast{suffix}");
        }
        if (sequences.ContainsKey("gl_reload") && sequences.ContainsKey("gl_reload_fast"))
            swaps.Add("    weapon.Animations.GL_Reload = weapon.Animations.GL_Reload_Fast");
        if (swaps.Count > 0)
        {
            var soh = $"{className}_perk_soh";
            perks.Add(soh);
            LuaFile.Write(AttachmentFile(attachments, "att_perk", soh),
                "ATTACHMENT.Base = \"att_perk_soh\"\n\nlocal BaseClass = GetAttachmentBaseClass(ATTACHMENT.Base)\nfunction ATTACHMENT:Stats(weapon)\n    BaseClass.Stats(self, weapon)\n"
                + string.Join('\n', swaps) + "\nend\n");
        }
        // Burst rewrites Firemodes[1], which is Full Auto here (as on mike4); skip it on single-shot guns (like mg_357).
        if (allowBurstPerk) perks.Add("att_perk_mw_burst");
        perks.AddRange(["att_perk_fmj", "att_perk_ricochet", "att_perk_headshot"]);
        if (allowAkimbo) perks.Add("att_perk_akimbo");
        return Slot(perks);
    }

    private static string[] UnderbarrelClasses(MwBaseWeapon weapon, IReadOnlySet<string> mounts, IReadOnlyDictionary<string, (string Name, int Frames, int? MagFrame)> sequences)
    {
        var list = new List<string>();
        if (mounts.Contains("tag_grenade_launcher") && sequences.ContainsKey("gl_fire"))
        {
            var style = weapon.UnderbarrelGlStyle is "gpapa25" or "fn40gl" ? weapon.UnderbarrelGlStyle : "mike203";
            list.Add($"att_vm_ubgl_{style}");
            list.Add($"att_vm_ubgl_{style}_incendiary");
            list.Add($"att_vm_ubgl_{style}_smoke");
            list.Add($"att_vm_ubgl_{style}_flash");
            list.Add($"att_vm_ubgl_{style}_concussive");
            list.Add($"att_vm_ubgl_{style}_recon");
        }
        if (mounts.Contains("tag_shtgn_attach") && sequences.ContainsKey("mk01_fire"))
            list.Add("att_vm_ubsh_masterkey01");
        return [.. list];
    }

    /// <summary>
    /// Categories a barrel cannot carry (akilo47 smgbarcust: ExcludedCategories = {"Grips"}): a shared muzzle/laser/grip/underbarrel
    /// slot exists, but this barrel lacks its tag (or, barsil, is suppressed and has no muzzle thread).
    /// </summary>
    private static string Excluded(MwBaseWeapon weapon, string token, string baseClass, IReadOnlyDictionary<string, (string Name, int Frames, int? MagFrame)> sequences, bool isAkimboStock = false)
    {
        if (isAkimboStock)
            return "ATTACHMENT.ExcludedCategories = {\"Grips\", \"Underbarrels\"}\nATTACHMENT.ExcludedByCategories = {\"Grips\", \"Underbarrels\"}\n";
        if (baseClass != "att_barrel" || weapon.BarrelMounts?.GetValueOrDefault(token) is not { } tags) return "";
        var mounts = weapon.Mounts ?? new HashSet<string>();
        var sharedSet = IsPistol(weapon) ? PistolSharedAttachments : SharedAttachments;
        var excluded = sharedSet.Where(set => set.Bones.Length > 0 && set.Entries.Any(entry => mounts.Contains(entry.Bone)))
            .Where(set => !set.Entries.Any(entry => tags.Contains(entry.Bone)) || set.Category == "muzzles" && weapon.Suppressed?.Contains(token) == true)
            .Select(set => set.Category switch { "muzzles" => "Muzzle Devices", "lasers" => "Lasers", _ => "Grips" })
            .ToList();
        var hasUbgl = mounts.Contains("tag_grenade_launcher") && sequences.ContainsKey("gl_fire");
        var hasMk01 = mounts.Contains("tag_shtgn_attach") && sequences.ContainsKey("mk01_fire");
        if ((hasUbgl || hasMk01) && (weapon.Suppressed?.Contains(token) == true
            || (hasUbgl && !tags.Contains("tag_grenade_launcher"))
            || (hasMk01 && !tags.Contains("tag_shtgn_attach"))))
        {
            excluded.Add("Underbarrels");
        }
        var distinct = excluded.Distinct(StringComparer.Ordinal).ToArray();
        return distinct.Length == 0 ? "" : "ATTACHMENT.ExcludedCategories = {" + string.Join(", ", distinct.Select(item => $"\"{item}\"")) + "}\n";
    }

    /// <summary>
    /// MW Base's own sights, muzzles, lasers, grips and underbarrels (lua/weapons/mg_base/modules/attachmentss/*) for every mount
    /// the gun has, as on the official ARs and pistols. Each set is gated on the bone the shared models are rooted on.
    /// </summary>
    private static IEnumerable<string> SharedSlots(MwBaseWeapon weapon, string attachments, string className, IReadOnlyDictionary<string, (string Name, int Frames, int? MagFrame)> sequences,
        IReadOnlyDictionary<string, List<string>> sharedCustomClasses)
    {
        var mounts = weapon.Mounts ?? new HashSet<string>();
        var barrels = weapon.Groups.Where(group => Bases.GetValueOrDefault(group[0].Root) == "att_barrel").SelectMany(group => group).ToArray();
        var underbarrels = UnderbarrelClasses(weapon, mounts, sequences);
        var sharedSet = IsPistol(weapon) ? PistolSharedAttachments : SharedAttachments;
        var emittedGripSlot = false;
        var emittedCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (category, bones, entries) in sharedSet)
        {
            var present = entries.Where(entry => mounts.Contains(entry.Bone)).Select(entry => entry.Class).ToArray();
            var custom = sharedCustomClasses.TryGetValue(category, out var cList) ? cList : [];
            var isGrip = category == "grips";
            if (present.Length == 0 && custom.Count == 0 && !(isGrip && underbarrels.Length > 0)) continue;
            emittedCategories.Add(category);
            // Muzzles/lasers/grips/sights sit on barrel tags: parent them to the barrel (akilo47 attachments set this too) so a
            // longer barrel carries them forward. Only when every barrel that allows the category has the tags (barsil excludes
            // muzzles, so it does not count), or the default barrel would drop them. Single-file barrels are bodygroups of
            // the viewmodel itself (no model to parent to), so shared parts bonemerge onto the viewmodel directly.
            var bonesUsed = entries.Where(entry => present.Contains(entry.Class)).Select(entry => entry.Bone).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var requiredBones = bones.Length > 0 ? bones : [.. bonesUsed];
            var carriers = barrels.Where(item => !(category == "muzzles" && weapon.Suppressed?.Contains(item.Token) == true)).ToArray();
            var onBarrel = weapon.Bodygroups is null && carriers.Length > 0 && requiredBones.Length > 0
                && carriers.All(item => weapon.BarrelMounts?.GetValueOrDefault(item.Token)?.IsSupersetOf(requiredBones) == true);
            IEnumerable<string> classes = custom.Concat(present.Select(shared => onBarrel ? BarrelChild(attachments, className, shared, weapon, carriers.Select(item => item.Token).ToArray()) : shared));
            // CoD pack parts on a mount one of these shared parts uses, written straight into the slot.
            var pack = (weapon.PackParts ?? []).Where(part => part.Category == category && bonesUsed.Contains(part.Mount))
                .Select(part => category == "grips" ? PackGrip(attachments, className, part.Class, onBarrel, weapon) : part.Class);
            classes = classes.Concat(pack);
            if (isGrip && underbarrels.Length > 0)
            {
                classes = classes.Concat(underbarrels);
                emittedGripSlot = true;
            }
            // Integrally suppressed barrels exclude Muzzle Devices themselves (Excluded), like smgbarcust excludes Grips.
            yield return Slot(classes.Prepend(EmptyClass(category)));
        }

        foreach (var (category, custom) in sharedCustomClasses)
        {
            if (emittedCategories.Contains(category) || custom.Count == 0) continue;
            IEnumerable<string> classes = custom;
            if (category == "grips" && underbarrels.Length > 0)
            {
                classes = classes.Concat(underbarrels);
                emittedGripSlot = true;
            }
            yield return Slot(classes.Prepend(EmptyClass(category)));
        }

        if (!emittedGripSlot && underbarrels.Length > 0)
            yield return Slot(underbarrels.Prepend("att_grip"));
    }

    /// <summary>
    /// One SWEP.Customization slot laid out like the official guns (mg_akilo47): wrapped at ~120 columns, continuation lines
    /// indented like the slot, slots separated by a blank line.
    /// </summary>
    private static string Slot(IEnumerable<string> classes)
    {
        var items = classes.Select(item => $"\"{item}\"").ToArray();
        var lines = new List<string>();
        var line = new StringBuilder("    {");
        for (var i = 0; i < items.Length; i++)
        {
            var piece = items[i] + (i < items.Length - 1 ? ", " : "},");
            if (line.Length > 5 && line.Length + piece.Length > 120)
            {
                lines.Add(line.ToString().TrimEnd());
                line.Clear().Append("    ");
            }
            line.Append(piece);
        }
        if (items.Length == 0) line.Append("},");
        lines.Add(line.ToString());
        return string.Join("\n", lines);
    }

    private static string EmptyClass(string category) => category switch
    {
        "sights" => "att_sight", "muzzles" => "att_muzzle", "lasers" => "att_laser", _ => "att_grip",
    };

    /// <summary>
    /// A copy of a shared attachment placed on the weapon's barrel. Like the official akilo47 grips/lasers it also sets
    /// what the shared class cannot know: the left-hand grip pose, and the receiver's laser rail cover ("laser" bodygroup,
    /// hidden without a laser). Grips and lasers are placed by an ATTACHMENT.VElement on tag_barrel_attach (MW Base's own
    /// per-attachment offset, see mcxs_tac): the default barrel's mount tag goes in Position/Angles, every other barrel whose
    /// tag differs gets an Offsets entry. Unlike bonemerging onto the shared mount tag, each grip/laser can be nudged on its
    /// own, as CoD16-era shared models never sit right on every CoD20 handguard. Muzzles keep BonemergeToCategory Barrels.
    /// </summary>
    private static string BarrelChild(string attachments, string className, string shared, MwBaseWeapon weapon, string[] barrels)
    {
        var child = $"{className}_{shared["att_vm_".Length..]}";
        var mount = SharedAttachments.Concat(PistolSharedAttachments).SelectMany(set => set.Entries).First(entry => entry.Class == shared).Bone;
        var text = new StringBuilder($"ATTACHMENT.Base = \"{shared}\"\n");
        // The rail cover is CoD's cylinder-laser ring mount: box lasers (laser01-03) clamp on the handguard without it.
        if (BaseOf(shared) == "att_laser" && weapon.LaserRail && shared.Contains("cylinder", StringComparison.Ordinal))
            text.Append("ATTACHMENT.Bodygroups = {\n    [\"laser\"] = 1\n}\n");
        var tags = barrels.Select(token => (token, Tag: weapon.BarrelTags?.GetValueOrDefault(token)?.GetValueOrDefault(mount))).ToArray();
        // Muzzles stay bonemerged children of the barrel: mg_viewmodel:FindAttachment("muzzle") takes the deepest child
        // with that attachment, so a VElement muzzle (a sibling of the barrel) lost to the barrel's bare-tip muzzle.
        if (BaseOf(shared) is "att_grip" or "att_laser" && tags.FirstOrDefault().Tag is { } home)
        {
            var (position, angles) = VElementOf(home);
            text.Append($"-- Placed on the barrel tag (MW Base VElement): tune Position/Angles per attachment, then re-equip.\n"
                + $"ATTACHMENT.VElement = {{\n    Bone = \"tag_barrel_attach\",\n    Position = {position},\n    Angles = {angles}");
            var offsets = tags.Skip(1).Where(item => item.Tag is { } tag && (Vector3.Distance(tag.P, home.P) > 1e-3f || MathF.Abs(Quaternion.Dot(tag.Q, home.Q)) < 0.99999f))
                .Select(item => (Class: $"{className}_{Identifier(item.token)}", Delta: VElementOf(item.Tag!.Value, home))).ToArray();
            if (offsets.Length > 0)
                text.Append(",\n    Offsets = {\n" + string.Join(",\n", offsets.Select(item => $"        [\"{item.Class}\"] = {{{item.Delta.Position}, {item.Delta.Angles}}}")) + "\n    }");
            text.Append("\n}\n");
        }
        else text.Append("ATTACHMENT.BonemergeToCategory = {\"Barrels\"}\n");
        if (GripPose(shared, weapon.GripLayers) is { } pose)
            text.Append($"\nlocal BaseClass = GetAttachmentBaseClass(ATTACHMENT.Base)\n\nfunction ATTACHMENT:PostProcess(weapon)\n    BaseClass.PostProcess(self, weapon)\n    weapon:SetGripPoseParameter(\"{pose}\")\nend\n");
        LuaFile.Write(AttachmentFile(attachments, BaseOf(shared), child), text.ToString());
        return child;
    }

    /// <summary>
    /// MW Base VElement fields for a tag in tag_barrel_attach space (inches). SWEP:MoveVElement turns Angle() by roll about
    /// forward, then by Angles.y about the new right, then by Angles.p about the new up, so the frame is
    /// Rx(r) * Ry(-y) * Rz(p) (checked in Gmod 2026-10-17: y = 30 gives QAngle pitch -30, p = 30 gives yaw 30), and Position
    /// is x along the final right, y along forward, z along up.
    /// </summary>
    internal static (string Position, string Angles) VElementOf((Vector3 P, Quaternion Q) tag, (Vector3 P, Quaternion Q)? relativeTo = null)
    {
        var (p, q) = tag;
        if (relativeTo is { } baseTag)
        {
            // Offsets add to Position/Angles component-wise; report the difference of the two VElements.
            var (bp, ba) = VElementParts(baseTag);
            var (tp, ta) = VElementParts(tag);
            return (Vec(tp - bp), Ang(ta - ba));
        }
        var (position, angles) = VElementParts((p, q));
        return (Vec(position), Ang(angles));
        static string Vec(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"Vector({v.X:0.####}, {v.Y:0.####}, {v.Z:0.####})");
        static string Ang(Vector3 a) => string.Create(CultureInfo.InvariantCulture, $"Angle({a.X:0.##}, {a.Y:0.##}, {a.Z:0.##})");
    }

    /// <summary>VElement Position (x right, y forward, z up, in the rotated frame) and Angles (p, y, r) for a barrel-space tag.</summary>
    private static (Vector3 Position, Vector3 Angles) VElementParts((Vector3 P, Quaternion Q) tag)
    {
        var m = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(tag.Q));
        // Rows are the tag's forward / left / up in barrel space; as columns they form R = Rx(a) * Ry(b) * Rz(c).
        Vector3 forward = new(m.M11, m.M12, m.M13), left = new(m.M21, m.M22, m.M23), up = new(m.M31, m.M32, m.M33);
        var b = MathF.Asin(Math.Clamp(up.X, -1, 1));
        var a = MathF.Atan2(-up.Y, up.Z);
        var c = MathF.Atan2(-left.X, forward.X);
        const float Deg = 180 / MathF.PI;
        var position = new Vector3(-Vector3.Dot(tag.P, left), Vector3.Dot(tag.P, forward), Vector3.Dot(tag.P, up));
        return (position, new Vector3(c * Deg, -b * Deg, a * Deg));
    }

    /// <summary>
    /// Left-hand pose per shared grip, as the official akilo47 grips set it (angled -> grip_ang_offset, vertical/bipod ->
    /// grip_vert_offset, stubby -> grip_vert_pro_offset); a pose the weapon did not compile falls back to grip_vert_offset.
    /// </summary>
    /// <summary>
    /// The weapon's own copy of a CoD pack grip: bonemerged onto the barrel like its shared grips, with the left-hand pose
    /// baked from that grip's tag_ik_loc_le_foregrip. The pack class itself when it needs neither.
    /// </summary>
    private static string PackGrip(string attachments, string className, string grip, bool onBarrel, MwBaseWeapon weapon)
    {
        var layers = weapon.GripLayers;
        // CoD's stop grips keep the idle hand: no grip pose (QcProjectGenerator.IsStopGrip).
        var pose = grip.Contains("grip_stop", StringComparison.Ordinal) ? null
            : weapon.CodGripPoses?.GetValueOrDefault(grip) is { } own && layers.Contains(own) ? own
            : grip.Contains("angled", StringComparison.Ordinal) && layers.Contains("grip_ang_offset") ? "grip_ang_offset"
            : layers.Contains("grip_vert_offset") ? "grip_vert_offset" : null;
        if (!onBarrel && pose is null) return grip;
        var child = $"{className}_{grip}";
        var text = new StringBuilder($"ATTACHMENT.Base = \"{grip}\"\n");
        if (onBarrel) text.Append("ATTACHMENT.BonemergeToCategory = {\"Barrels\"}\n");
        if (pose is not null)
            text.Append($"\nlocal BaseClass = GetAttachmentBaseClass(ATTACHMENT.Base)\n\nfunction ATTACHMENT:PostProcess(weapon)\n    BaseClass.PostProcess(self, weapon)\n    weapon:SetGripPoseParameter(\"{pose}\")\nend\n");
        LuaFile.Write(AttachmentFile(attachments, "att_grip", child), text.ToString());
        return child;
    }

    private static string? GripPose(string shared, IReadOnlyList<string> layers)
    {
        if (BaseOf(shared) != "att_grip") return null;
        var pose = shared.Contains("angledgrip", StringComparison.Ordinal) ? "grip_ang_offset"
            : shared.Contains("stubbygrip", StringComparison.Ordinal) ? "grip_vert_pro_offset" : "grip_vert_offset";
        return layers.Contains(pose) ? pose : layers.Contains("grip_vert_offset") ? "grip_vert_offset" : null;
    }

    private static string BaseOf(string shared) => SharedAttachments.Concat(PistolSharedAttachments).First(set => set.Entries.Any(entry => entry.Class == shared)).Category switch
    {
        "sights" => "att_sight", "muzzles" => "att_muzzle", "lasers" => "att_laser", _ => "att_grip",
    };

    /// <summary>Mount bone of a shared MW Base part (att_vm_holo_west01 -> tag_holo), null for anything else.</summary>
    internal static string? SharedMount(string shared) =>
        SharedAttachments.Concat(PistolSharedAttachments).SelectMany(set => set.Entries).FirstOrDefault(entry => entry.Class == shared).Bone;

    private static readonly (string Category, string[] Bones, (string Class, string Bone)[] Entries)[] PistolSharedAttachments =
    [
        ("sights", [], [
            ("att_vm_minireddot01", "tag_reflex"), ("att_vm_minireddot02", "tag_reflex"), ("att_vm_minireddot03", "tag_reflex"),
        ]),
        ("muzzles", ["tag_silencer"], [
            ("att_vm_flashhider01_pstl", "tag_silencer"), ("att_vm_compensator01_pstl", "tag_silencer"),
            ("att_vm_muzzlebrake01_pstl", "tag_silencer"),
            ("att_vm_silencer01_pstl", "tag_silencer"), ("att_vm_silencer02_pstl", "tag_silencer"),
            ("att_vm_silencer04_pstl", "tag_silencer"), ("att_vm_oil_filter_suppressor", "tag_silencer"),
        ]),
        ("lasers", ["tag_laser_attach"], [
            ("att_vm_laser01_pstl", "tag_laser_attach"), ("att_vm_laser02_pstl", "tag_laser_attach"),
            ("att_vm_laser03_pstl", "tag_laser_attach"),
        ]),
    ];

    // Root bone of each shared model, read from its .mdl in modern_wokefare_base (attachments/*.mdl, bone 0).
    private static readonly (string Category, string[] Bones, (string Class, string Bone)[] Entries)[] SharedAttachments =
    [
        ("sights", [], [
            ("att_vm_reflex_east01", "tag_reflex"), ("att_vm_reflex_west03", "tag_reflex"), ("att_vm_minireddot01_tall", "tag_reflex"),
            ("att_vm_minireddot02_tall", "tag_reflex"), ("att_vm_holo_west01", "tag_holo"), ("att_vm_holo_east01", "tag_holo"),
            ("att_vm_reflex_02", "tag_holo"), ("att_vm_2x_west02_holo", "tag_holo"), ("att_vm_hybrid_west01", "tag_hybrid"),
            ("att_vm_thermal_east01_hybrid", "tag_hybrid"), ("att_vm_4x_west01_tall", "tag_acog_2"), ("att_vm_4x_east01_tall", "tag_acog_2"),
            ("att_vm_thermal_west01", "tag_thermal"), ("att_vm_scope_mike14", "tag_scope"),
        ]),
        ("muzzles", ["tag_silencer"], [
            ("att_vm_flashhider01", "tag_silencer"), ("att_vm_flashhider02", "tag_silencer"), ("att_vm_compensator01", "tag_silencer"),
            ("att_vm_compensator02", "tag_silencer"), ("att_vm_muzzlebrake01", "tag_silencer"), ("att_vm_muzzlebrake02", "tag_silencer"),
            ("att_vm_breacher01", "tag_silencer"), ("att_vm_silencer01", "tag_silencer"), ("att_vm_silencer02", "tag_silencer"),
            ("att_vm_silencer03", "tag_silencer"), ("att_vm_silencer04", "tag_silencer"),
        ]),
        ("lasers", ["tag_laser_attach"], [
            ("att_vm_laser01", "tag_laser_attach"), ("att_vm_laser01_cylinder", "tag_laser_attach"), ("att_vm_laser02", "tag_laser_attach"),
            ("att_vm_laser02_cylinder", "tag_laser_attach"), ("att_vm_laser03", "tag_laser_attach"),
        ]),
        ("grips", ["tag_grip_attach", "tag_folding_grip"], [
            ("att_vm_angledgrip01", "tag_grip_attach"), ("att_vm_angledgrip02", "tag_grip_attach"), ("att_vm_vertgrip01", "tag_folding_grip"),
            ("att_vm_vertgrip02", "tag_folding_grip"), ("att_vm_vertgrip03", "tag_folding_grip"), ("att_vm_stubbygrip01", "tag_folding_grip"),
            ("att_vm_stubbygrip02", "tag_folding_grip"), ("att_vm_bipodgrip", "tag_folding_grip"),
        ]),
    ];

    // Base class -> subfolder, as in the official akilo47 pack (attachmentss/akilo47/barrels, mags, stock...).
    // mw_assets/attachments.lua loads attachmentss recursively and names classes by file, so folders are only for people.
    private static readonly Dictionary<string, string> Folders = new(StringComparer.Ordinal)
    {
        ["att_barrel"] = "barrels", ["att_magazine"] = "mags", ["att_stock"] = "stock", ["att_pistolgrip"] = "pistolgrips",
        ["att_grip"] = "grips", ["att_sight"] = "sights", ["att_muzzle"] = "muzzles", ["att_laser"] = "lasers", ["att_perk"] = "perks",
        ["att_rail"] = "rails", ["att_miscellaneous"] = "misc",
        ["att_underbarrel"] = "underbarrels", ["att_underbarrel_gl"] = "underbarrels", ["att_underbarrel_shotgun"] = "underbarrels",
    };

    /// <summary>
    /// Chooses an English MWBase attachment display name: authentic CoD localized text first,
    /// omit (null) on factory defaults whose base class already supplies "Default Barrel" etc. (official mg_357 style),
    /// otherwise a clean humanized English label (never raw tokens like bar_hvy or pgrip_ass).
    /// </summary>
    public static string? FormatAttachmentDisplayName(string token, string baseClass, string? codName, bool isFactoryDefault)
    {
        if (!string.IsNullOrWhiteSpace(codName))
            return codName.Trim();
        if (isFactoryDefault)
        {
            if (NamedDefaultBases.Contains(baseClass))
                return null;
            return "Default " + HumanizeAttachmentToken(token, baseClass);
        }
        return HumanizeAttachmentToken(token, baseClass);
    }

    /// <summary>Formats a raw CoD part token into readable English (e.g. bar_hvylong -> "Heavy Long Barrel").</summary>
    public static string HumanizeAttachmentToken(string token, string baseClass)
    {
        if (QcAttachments.Capacity(token) is { } cap)
        {
            if (token.StartsWith("drum", StringComparison.OrdinalIgnoreCase))
                return $"{cap} Round Drum";
            return $"{cap} Round Mag";
        }

        var numbered = Regex.Match(token, @"^(silencer|suppressor|grip|pgrip)(\d+)$", RegexOptions.IgnoreCase);
        if (numbered.Success)
        {
            var label = numbered.Groups[1].Value.ToLowerInvariant() switch
            {
                "silencer" or "suppressor" => "Suppressor",
                "grip" => "Foregrip",
                _ => "Grip",
            };
            return $"{label} {numbered.Groups[2].Value}";
        }

        var rawParts = token.Split('_', StringSplitOptions.RemoveEmptyEntries);
        if (rawParts.Length == 0) return token;

        string? noun = null;
        var modifiers = new List<string>();
        foreach (var raw in rawParts)
        {
            var p = raw.ToLowerInvariant();
            switch (p)
            {
                case "bar": case "barrel": noun ??= "Barrel"; break;
                case "barsil": noun ??= "Barrel"; modifiers.Add("Suppressed"); break;
                case "barshort": noun ??= "Barrel"; modifiers.Add("Short"); break;
                case "barlong": noun ??= "Barrel"; modifiers.Add("Long"); break;
                case "barhvy": noun ??= "Barrel"; modifiers.Add("Heavy"); break;
                case "barlight": noun ??= "Barrel"; modifiers.Add("Light"); break;
                case "pgrip": case "pistolgrip": noun ??= "Grip"; break;
                case "grip": noun ??= "Grip"; break;
                case "stock": case "stk": noun ??= "Stock"; break;
                case "trig": case "trigger": noun ??= "Trigger"; break;
                case "mag": case "magazine": noun ??= "Mag"; break;
                case "xmag": noun ??= "Extended Mag"; break;
                case "smag": noun ??= "Compact Mag"; break;
                case "drum": noun ??= "Drum Mag"; break;
                case "cylinder": case "cyl": noun ??= "Cylinder"; break;
                case "hvy": modifiers.Add("Heavy"); break;
                case "hvylong": modifiers.Add("Heavy Long"); break;
                case "heavylong": modifiers.Add("Heavy Long"); break;
                case "heavy": modifiers.Add("Heavy"); break;
                case "light": modifiers.Add("Light"); break;
                case "short": case "sht": modifiers.Add("Short"); break;
                case "long": case "lng": modifiers.Add("Long"); break;
                case "med": modifiers.Add("Medium"); break;
                case "sil": case "sup": case "suppressed": modifiers.Add("Suppressed"); break;
                case "tac": modifiers.Add("Tactical"); break;
                case "ass": modifiers.Add("Assault"); break;
                case "aim": case "precision": modifiers.Add("Precision"); break;
                case "stippled": modifiers.Add("Stippled"); break;
                case "vert": modifiers.Add("Vertical"); break;
                case "ang": case "angled": modifiers.Add("Angled"); break;
                default:
                    if (p.Length == 1 && char.IsAsciiLetter(p[0])) modifiers.Add(p.ToUpperInvariant());
                    else if (p.All(char.IsAsciiDigit)) modifiers.Add(p);
                    else modifiers.Add(char.ToUpperInvariant(p[0]) + p[1..]);
                    break;
            }
        }

        noun ??= baseClass switch
        {
            "att_barrel" => "Barrel",
            "att_pistolgrip" or "att_grip" => "Grip",
            "att_stock" => "Stock",
            "att_magazine" => "Mag",
            "att_rail" => "Rail",
            "att_sight" => "Sight",
            "att_muzzle" => "Muzzle",
            "att_laser" => "Laser",
            _ => null,
        };

        if (modifiers.Count == 0)
            return noun ?? char.ToUpperInvariant(token[0]) + token[1..];
        if (noun is not null)
            modifiers.Add(noun);
        return string.Join(' ', modifiers);
    }

    private static string AttachmentFile(string attachments, string baseClass, string attClass)
    {
        var folder = Path.Combine(attachments, Folders.GetValueOrDefault(baseClass, "misc"));
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, attClass + ".lua");
    }

    /// <summary>Base keys (Reload, Inspect...) whose sequence has a compiled _&lt;variant&gt; version.</summary>
    private static IEnumerable<string> MagVariantKeys(IReadOnlyDictionary<string, (string Name, int Frames, int? MagFrame)> sequences, string variant) =>
        AnimationKeys.Where(entry => entry.Key.StartsWith("Reload", StringComparison.Ordinal) || entry.Key.StartsWith("Inspect", StringComparison.Ordinal))
            .Where(entry => entry.Sequences.Length > 0 && FindVariantSequence(sequences, entry.Sequences[0], variant) is not null)
            .Select(entry => entry.Key);

    /// <summary>Converts a compiled blueprint inspect sequence name (inspect_v101_xmaglrg) to MWBase key (Inspect_v101_XmagLrg).</summary>
    public static string BlueprintInspectLuaKey(string seqName)
    {
        var lower = seqName.ToLowerInvariant();
        if (!lower.StartsWith("inspect_v", StringComparison.Ordinal)) return seqName;
        var rest = lower["inspect_".Length..];
        var us = rest.IndexOf('_');
        if (us < 0) return "Inspect_" + rest;
        var ver = rest[..us];
        var mag = rest[(us + 1)..] switch
        {
            "xmaglrg" => "XmagLrg",
            "xmag" => "Xmag",
            "smag" => "Smag",
            "drum" => "Drum",
            var other => other,
        };
        return $"Inspect_{ver}_{mag}";
    }

    private static string Animations(IReadOnlyDictionary<string, (string Name, int Frames, int? MagFrame)> sequences, Cod20Stats.Weapon? cod)
    {
        var text = new StringBuilder("AddCSLuaFile()\n\n-- Generated by Alchemy Stars. Lengths are seconds at Fps 30; tune per feel.\nSWEP.Animations = {\n");
        text.AppendLine("    [\"Idle\"] = {\n        Sequences = {\"idle\"},\n        Fps = 30,\n        Events = {\n            {Time = 0, Callback = function(self) self:EnableGrip() end},\n        }\n    },\n");
        var ubIdle = sequences.ContainsKey("gl_idle") ? "gl_idle" : sequences.ContainsKey("mk01_idle") ? "mk01_idle" : null;
        if (ubIdle is not null)
            text.AppendLine($"    [\"Underbarrel_Idle\"] = {{\n        Sequences = {{\"{ubIdle}\"}},\n        Fps = 30\n    }},\n");
        // Each base key, then its _Smag/_Xmag/_Drum/_Nrd copies (Reload_Drum -> reload_drum), plus blueprint inspect_v* sequences.
        var entries = AnimationKeys
            .Concat(DiscoverMagVariants(sequences).SelectMany(variant => MagVariantKeys(sequences, variant)
                .Select(key => (Key: key + VariantSuffix(variant), Sequences: new[] { FindVariantSequence(sequences, AnimationKeys.First(entry => entry.Key == key).Sequences[0], variant)! }))))
            .Concat(sequences.Keys.Where(k => k.StartsWith("inspect_v", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(k => (Key: BlueprintInspectLuaKey(k), Sequences: new[] { k })));
        foreach (var (key, candidates) in entries)
        {
            var present = candidates.Where(sequences.ContainsKey).ToArray();
            if (present.Length == 0 && key == "Reload_Empty" && sequences.ContainsKey("reload"))
                present = ["reload"];
            else if (present.Length == 0 && key == "Reload_Empty_Fast" && sequences.ContainsKey("reload_fast"))
                present = ["reload_fast"];
            if (present.Length == 0) continue;
            if (key is not ("Melee" or "Melee_Hit")) present = present[..1];
            var first = sequences[present[0]];
            var isUb = key.StartsWith("GL_", StringComparison.Ordinal) || key.StartsWith("MK01_", StringComparison.Ordinal);
            var isUbOff = key is "GL_Off" or "MK01_Off";
            var isUbNoNext = key is "GL_Idle" or "GL_Holster" or "GL_Sprint_In" or "GL_Super_Sprint_In"
                or "MK01_Idle" or "MK01_Holster" or "MK01_Sprint_In" or "MK01_Super_Sprint_In"
                or "MK01_Reload_Start" or "MK01_Reload_Loop";
            text.AppendLine($"    [\"{key}\"] = {{");
            text.AppendLine($"        Sequences = {{{string.Join(", ", present.Select(name => $"\"{name}\""))}}},");
            // CoD ADS time: MW Base aims over Length*30/Fps, so Fps = 30 * clip length / ads time.
            text.AppendLine(key is "Ads_In" or "Ads_Out" && cod is { AdsMs: > 0 }
                ? $"        Fps = {(Math.Max(1, first.Frames) / (cod.AdsMs / 1000f)).ToString("0.##", CultureInfo.InvariantCulture)},"
                : "        Fps = 30,");
            // Melee Length only gates the next swing/shot (task_melee); official guns use 0.6 miss / 0.3 hit, not the clip length.
            // Sprint_Out / Super_Sprint_Out Length is only the sprint-to-fire lock (task SprintOut); official guns use 0.3.
            var length = key is "Melee" or "GL_Melee" or "MK01_Melee" ? "0.6"
                : key is "Melee_Hit" or "GL_Melee_Hit" or "MK01_Melee_Hit" ? "0.3"
                : key is "Sprint_Out" or "Super_Sprint_Out" or "GL_Sprint_Out" or "GL_Super_Sprint_Out" or "MK01_Sprint_Out" or "MK01_Super_Sprint_Out" ? "0.3"
                : Seconds(first.Frames);
            text.AppendLine($"        Length = {length},");
            if ((key.StartsWith("Reload", StringComparison.Ordinal) && key is not ("Reload_Start" or "Reload_End"))
                || key is "GL_Reload" or "GL_Reload_Fast" or "MK01_Reload_Loop")
                text.AppendLine($"        MagLength = {Seconds(first.MagFrame ?? (int)(first.Frames * 0.6f))},");
            if (key is "Melee" or "GL_Melee" or "MK01_Melee") text.AppendLine("        Size = 15,\n        Range = 40,");
            if (key == "Melee_Hit") text.AppendLine("        Damage = 50,");
            else if (key is "GL_Melee_Hit" or "MK01_Melee_Hit") text.AppendLine("        Damage = 45,");
            if (isUb)
            {
                if (isUbOff) text.AppendLine("        NextSequence = \"Idle\",");
                else if (!isUbNoNext) text.AppendLine("        NextSequence = \"Underbarrel_Idle\",");
            }
            else if (key is not ("Sprint_In" or "Super_Sprint_In" or "Holster" or "Reload_Start" or "Reload_Loop"))
                text.AppendLine("        NextSequence = \"Idle\",");
            if (key.StartsWith("Inspect_v", StringComparison.OrdinalIgnoreCase))
                text.AppendLine("        IsBlueprintInspect = true,");
            var events = new List<string>();
            if (key is "Melee" or "Melee_Hit")
            {
                events.Add("{Time = 0, Callback = function(self) self:DisableGrip() end}");
                // Melee sounds are QC 5004 events (QcProjectGenerator.AddMeleeSounds): current MW Base never runs these Events.
                events.Add($"{{Time = {Seconds((int)(first.Frames * 0.8f))}, Callback = function(self) self:EnableGrip() end}}");
            }
            else if (key is "Equip" or "Sprint_In" or "Sprint_Out" or "Jog_Out" or "Land" or "GL_Off" or "MK01_Off")
                events.Add("{Time = 0, Callback = function(self) self:EnableGrip() end}");
            else if (key == "GL_Ads_In")
                events.Add("{Time = 0, Callback = function(self) self:DoSound(Sound(\"MW_ADS.Up\")) end}");
            else if (key == "GL_Ads_Out")
                events.Add("{Time = 0, Callback = function(self) self:DoSound(Sound(\"MW_ADS.Down\")) end}");
            if (events.Count > 0)
                text.AppendLine("        Events = {\n" + string.Concat(events.Select(item => $"            {item},\n")) + "        }");
            text.AppendLine("    },\n");
        }
        return text.AppendLine("}").ToString();
    }

    // Placeholders (tune by feel) unless COD20 numbers are known for the gun.
    private static (int Near, int Far, float DropOff, float Effective, float Rpm, float Hip, float VerticalMin, float VerticalMax,
        float Shake, float Headshot, float Limb) Base(MwBaseWeapon weapon) =>
        weapon.CodStats is { } cod ? Cod20Stats.Base(cod) : (28, 15, 15, 35, 800, 0.4f, 0.8f, 1.0f, 1.2f, 1, 1);

    private static string LuaText(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static string Num(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Spawn menu groups of the MW Base weapon packs (SWEP.SubCategory), plus Marksman Rifles for CoD's dm_ class.</summary>
    public static readonly string[] SubCategories =
        ["Assault Rifles", "Battle Rifles", "Submachine Guns", "Shotguns", "Light Machine Guns", "Marksman Rifles", "Sniper Rifles",
            "Pistols", "Handguns", "Machine Pistols", "Specials/Explosives", "Melee"];

    /// <summary>The group from CoD's class segment in the weapon name (jup_jp03_sm_pmike -> sm -> Submachine Guns); "Generated" otherwise.</summary>
    public static string SubCategoryOf(string weaponName) =>
        weaponName.ToLowerInvariant().Split('_').Select(segment => segment switch
        {
            "ar" => "Assault Rifles", "br" => "Battle Rifles", "sm" => "Submachine Guns", "sh" => "Shotguns", "lm" => "Light Machine Guns",
            "dm" => "Marksman Rifles", "sn" => "Sniper Rifles", "pi" => "Pistols", "la" => "Specials/Explosives", "me" => "Melee", _ => null,
        }).FirstOrDefault(group => group is not null) ?? "Generated";

    private static string ResolvedSubCategory(MwBaseWeapon weapon)
    {
        if (weapon.SubCategory.Length > 0) return weapon.SubCategory;
        var byName = SubCategoryOf(weapon.Name);
        if (byName != "Generated") return byName;
        return weapon.CodStats?.WeapClass?.ToLowerInvariant() switch
        {
            "pistol" => "Pistols",
            "smg" => "Submachine Guns",
            "rifle" => "Assault Rifles",
            "mg" => "Light Machine Guns",
            "spread" => "Shotguns",
            "sniper" => "Sniper Rifles",
            _ => byName,
        };
    }

    private static bool IsPistol(MwBaseWeapon weapon)
    {
        var sub = ResolvedSubCategory(weapon);
        var cls = weapon.CodStats?.WeapClass?.ToLowerInvariant();
        return sub is "Pistols" or "Handguns" or "Machine Pistols" || cls == "pistol";
    }

    private static bool IsRevolver(MwBaseWeapon weapon)
    {
        if (weapon.IsRevolverOverride is { } explicitVal) return explicitVal;
        if (!IsPistol(weapon)) return false;
        if (weapon.Groups.SelectMany(g => g).Any(item =>
                item.Token.StartsWith("cylinder", StringComparison.OrdinalIgnoreCase)
                || item.Token.StartsWith("cyl", StringComparison.OrdinalIgnoreCase)))
            return true;
        var lower = weapon.Name.ToLowerInvariant();
        return lower.Contains("rsierra", StringComparison.Ordinal)
            || lower.Contains("cpapa", StringComparison.Ordinal)
            || lower.Contains("swhiskey", StringComparison.Ordinal)
            || lower.Contains("revolver", StringComparison.Ordinal);
    }

    private static (int Slot, string HoldType, string Ammo, string MuzzleFx, string Shell, string Atmo, string Reflection, string WmBone, string WmAngles, string WmPos) ClassDefaults(MwBaseWeapon weapon)
    {
        var sub = ResolvedSubCategory(weapon);
        var cls = weapon.CodStats?.WeapClass?.ToLowerInvariant();
        var usePistolOffset = weapon.Mounts?.Contains("tag_pistol_offset") == true;
        if (IsRevolver(weapon))
            return (1, "Revolver", "357", "mwb_muzzle_pl_5", "mwb_shelleject_50bmg", "Atmo_Pistol_Mag", "Reflection_Pistol",
                "tag_pistol_offset", "Angle(0, 90, -90)", "Vector(4.5, -3, -2.5)");
        if (IsPistol(weapon))
            return (1, "Pistol", "Pistol", "mwb_muzzle_pl_0", "mwb_shelleject_45", "Atmo_Pistol", "Reflection_Pistol",
                usePistolOffset ? "tag_pistol_offset" : "tag_sling",
                usePistolOffset ? "Angle(0, 0, 180)" : "Angle(0, 95, -90)",
                usePistolOffset ? "Vector(12, -1.5, -3)" : "Vector(3, -6, -3.5)");
        if (sub == "Shotguns" || cls == "spread")
            return (3, "Shotgun", "Buckshot", "mwb_muzzle_sg_0", "mwb_shelleject_12g", "Atmo_Shotgun", "Reflection_Shotgun", "tag_sling", "Angle(0, 95, -90)", "Vector(3, -6, -3.5)");
        if (sub is "Marksman Rifles" or "Sniper Rifles" || cls == "sniper")
            return (3, "Rifle", "SniperPenetratedRound", "mwb_muzzle_sr_0", "mwb_shelleject_338", "Atmo_Sniper", "Reflection_Sniper", "tag_sling", "Angle(0, 95, -90)", "Vector(3, -6, -3.5)");
        if (sub == "Light Machine Guns" || cls == "mg")
            return (2, "Rifle", "Ar2", "mwb_muzzle_lmg_0", "mwb_shelleject_762", "Atmo_LMG", "Reflection_AR", "tag_sling", "Angle(0, 95, -90)", "Vector(3, -6, -3.5)");
        if (sub is "Assault Rifles" or "Battle Rifles" || cls == "rifle")
            return (2, "Rifle", "Ar2", "mwb_muzzle_ar_1", "mwb_shelleject_556", "Atmo_AR2", "Reflection_AR", "tag_sling", "Angle(0, 95, -90)", "Vector(3, -6, -3.5)");
        return (2, "Rifle", "SMG1", "mwb_muzzle_smg_0", "mwb_shelleject_9mm", "Atmo_SMG", "Reflection_AR", "tag_sling", "Angle(0, 95, -90)", "Vector(3, -6, -3.5)");
    }

    private static string AkimboLua(MwBaseWeapon weapon, MwBaseAkimboSpec ak)
    {
        var sb = new StringBuilder();
        sb.AppendLine("AddCSLuaFile()");
        sb.AppendLine();
        sb.AppendLine("SWEP.AkimboConfig = {");
        sb.AppendLine($"    RightViewModel = Model(\"{ak.RightViewModel}\"),");
        sb.AppendLine($"    LeftViewModel = Model(\"{ak.LeftViewModel}\"),");
        sb.AppendLine($"    AdditiveSequence = \"{LuaString(ak.AdditiveSequence)}\",");
        sb.AppendLine($"    NeutralSprint = {(ak.NeutralSprint ? "true" : "false")},");
        sb.AppendLine($"    StableLocomotion = {(ak.StableLocomotion ? "true" : "false")},");
        if (!string.IsNullOrEmpty(ak.LeftWorldModel))
        {
            var isPistolOffset = weapon.Mounts?.Contains("tag_pistol_offset") == true;
            var wmBone = isPistolOffset ? "tag_pistol_offset" : "tag_sling";
            var leftOffsetsPos = isPistolOffset ? "Vector(1.0, -2.8, 0.25)" : "Vector(0, 0, 0)";
            var leftOffsetsAng = isPistolOffset ? "Angle(0, 0, 0)" : "Angle(0, 95, -90)";
            var rightOffsetsPos = isPistolOffset ? "Vector(13.0, -1.3, -3.25)" : "Vector(3, -6, -3.5)";
            sb.AppendLine();
            sb.AppendLine("    WorldModel = {");
            sb.AppendLine("        Models = {");
            sb.AppendLine($"            [\"{weapon.WorldModel}\"] = \"{ak.LeftWorldModel}\"");
            sb.AppendLine("        },");
            sb.AppendLine("        Offsets = {");
            sb.AppendLine($"            Bone = \"{wmBone}\",");
            sb.AppendLine($"            Angles = {leftOffsetsAng},");
            sb.AppendLine($"            Pos = {leftOffsetsPos}");
            sb.AppendLine("        },");
            sb.AppendLine("        RightOffsets = {");
            sb.AppendLine($"            Pos = {rightOffsetsPos}");
            sb.AppendLine("        }");
            sb.AppendLine("    },");
        }
        if (ak.Animations is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("    Animations = {");
            var idx = 0;
            foreach (var (key, entry) in ak.Animations)
            {
                idx++;
                var seqs = string.Join(", ", entry.Sequences.Select(s => $"\"{s}\""));
                var fps = entry.Fps > 0 ? entry.Fps : Fps;
                var len = (Math.Max(1, entry.Frames) / fps).ToString("0.####", CultureInfo.InvariantCulture);
                var magPart = entry.MagFrame is { } mf
                    ? $", {(Math.Max(1, mf) / fps).ToString("0.####", CultureInfo.InvariantCulture)}"
                    : "";
                var comma = idx < ak.Animations.Count ? "," : "";
                sb.AppendLine($"        {key} = {{\"{entry.SourceKey}\", {{{seqs}}}, {len}, {Num(fps)}{magPart}}}{comma}");
            }
            sb.AppendLine("    }");
        }
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static string Shared(MwBaseWeapon weapon, string className, bool emitAkimbo)
    {
        var d = ClassDefaults(weapon);
        var fireType = weapon.CodStats?.FireType?.Trim() ?? "";
        var isSingleShot = string.Equals(fireType, "Single", StringComparison.OrdinalIgnoreCase);
        var isBurst = string.Equals(fireType, "Burst", StringComparison.OrdinalIgnoreCase) && weapon.CodStats is { BurstCount: > 1 };
        var isRevolver = IsRevolver(weapon);
        var clipSize = weapon.Groups.Select(group => QcAttachments.Capacity(group[0].Token)).FirstOrDefault(rounds => rounds is not null)
            ?? (weapon.CodStats is { ClipSize: > 0 } cs ? cs.ClipSize : 30);
        var numBullets = Math.Max(1, weapon.CodStats?.ShotCount ?? 1);
        var automatic = !isSingleShot && !isBurst;
        var burstRounds = isBurst ? weapon.CodStats!.BurstCount : 1;
        var burstDelay = isBurst ? "0.2" : "0";
        var canChamber = !isRevolver;
        var firemodesBlock = isSingleShot
            ? """
                SWEP.Firemodes = {
                    [1] = {
                        Name = "Semi Auto",
                        OnSet = function()
                            return nil
                        end
                    },
                }
                """
            : isBurst
                ? $$$"""
                    SWEP.Firemodes = {
                        [1] = {
                            Name = "{{{burstRounds}}}-Round Burst",
                            OnSet = function(self)
                                self.Primary.Automatic = false
                                self.Primary.BurstRounds = {{{burstRounds}}}
                                self.Primary.BurstDelay = 0.2

                                return "Firemode_Burst"
                            end
                        },

                        [2] = {
                            Name = "Semi Auto",
                            OnSet = function(self)
                                self.Primary.Automatic = false
                                self.Primary.BurstRounds = 1
                                self.Primary.BurstDelay = 0

                                return "Firemode_Semi"
                            end
                        },
                    }
                    """
                : """
                    SWEP.Firemodes = {
                        [1] = {
                            Name = "Full Auto",
                            OnSet = function()
                                return "Firemode_Auto"
                            end
                        },

                        [2] = {
                            Name = "Semi Auto",
                            OnSet = function(self)
                                self.Primary.Automatic = false

                                return "Firemode_Semi"
                            end
                        },
                    }
                    """;

        var tpikBlock = weapon.Tpik is { } tpik
            ? "\nSWEP.TPIK = {\n"
                + $"    NoTPIK = {(tpik.NoTpik ? "true" : "false")},\n"
                + $"    NoLeftHand = {(tpik.NoLeftHand ? "true" : "false")},\n"
                + $"    ForceLeftHand = {(tpik.ForceLeftHand ? "true" : "false")}"
                + (tpik.PropDist is { } pd ? $",\n    PropDist = {Num(pd)}\n" : "\n")
                + "}\n"
            : "";
        var akimboInclude = emitAkimbo ? "\ninclude(\"akimbo.lua\")\n" : "";

        return $$$"""
        AddCSLuaFile()

        include("animations.lua")
        include("customization.lua")

        -- Generated by Alchemy Stars from CAST assets. Gameplay values below are placeholders.
        SWEP.Base = "mg_base"
        SWEP.GripPoseParameters = {{{{string.Join(", ", weapon.GripLayers.Select(item => $"\"{item}\""))}}}}

        SWEP.PrintName = "{{{LuaString(weapon.PrintName.Length > 0 ? weapon.PrintName : weapon.Name)}}}"
        SWEP.Category = "Modern Warfare"
        SWEP.SubCategory = "{{{LuaString(ResolvedSubCategory(weapon))}}}"{{{(weapon.Icon ? $"\nif (CLIENT) then\n    SWEP.WepSelectIcon = surface.GetTextureID(\"VGUI/spawnicons/icon_cac_{className}\")\nend" : "")}}}
        SWEP.Spawnable = true
        SWEP.VModel = Model("{{{weapon.ViewModel}}}")
        SWEP.WorldModel = Model("{{{weapon.WorldModel}}}")

        SWEP.Slot = {{{d.Slot}}}
        SWEP.HoldType = "{{{d.HoldType}}}"

        SWEP.Primary.Sound = Sound("{{{weapon.Fire?.Fire ?? "Weapon_SMG1.Single"}}}"){{{(weapon.Fire?.FireAds is { } ads ? $"\nSWEP.Primary.AdsSound = Sound(\"{ads}\")" : "")}}}
        SWEP.Primary.Ammo = "{{{d.Ammo}}}"
        SWEP.Primary.ClipSize = {{{clipSize}}}
        SWEP.Primary.Automatic = {{{(automatic ? "true" : "false")}}}
        SWEP.Primary.BurstRounds = {{{burstRounds}}}
        SWEP.Primary.BurstDelay = {{{burstDelay}}}
        SWEP.Primary.RPM = {{{Num(Base(weapon).Rpm)}}}
        SWEP.CanChamberRound = {{{(canChamber ? "true" : "false")}}}

        SWEP.ParticleEffects = {
            ["MuzzleFlash"] = "{{{d.MuzzleFx}}}",
            ["MuzzleFlash_Suppressed"] = "mwb_suppressor_0",{{{(isRevolver ? "" : "\n            [\"Ejection\"] = \"mwb_shell_eject\",")}}}
        }

        SWEP.Reverb = {
            RoomScale = 50000,
            Sounds = {
                Outside = {
                    Layer = Sound("{{{d.Atmo}}}.Outside"),
                    Reflection = Sound("{{{d.Reflection}}}.Outside")
                },

                Inside = {
                    Layer = Sound("{{{d.Atmo}}}.Inside"),
                    Reflection = Sound("{{{d.Reflection}}}.Inside")
                },
            }
        }

        {{{firemodesBlock}}}

        SWEP.Cone = {
            Hip = {{{Num(Base(weapon).Hip)}}},
            TacStance = 0.15,
            Ads = 0,
            Increase = 0.08,
            TacStanceMultiplier = 0.8,
            AdsMultiplier = 0,
            Max = 1.5
        }

        SWEP.Recoil = {
            Vertical = {{{{Num(Base(weapon).VerticalMin)}}}, {{{Num(Base(weapon).VerticalMax)}}}},
            Horizontal = {-0.6, 0.6},
            Shake = {{{Num(Base(weapon).Shake)}}},
            AdsMultiplier = 0.5,
            Seed = {{{Seed(className)}}}
        }

        SWEP.Bullet = {
            Damage = {{{{Base(weapon).Near}}}, {{{Base(weapon).Far}}}},
            DropOffStartRange = {{{Num(Base(weapon).DropOff)}}},
            EffectiveRange = {{{Num(Base(weapon).Effective)}}},
            Range = 150,
            Tracer = false,
            NumBullets = {{{numBullets}}},
            PhysicsMultiplier = 1,
            HeadshotMultiplier = {{{Num(Base(weapon).Headshot)}}},
            LimbMultiplier = {{{Num(Base(weapon).Limb)}}},
            Penetration = {
                DamageMultiplier = 0.8,
                MaxCount = 3,
                Thickness = 10
            },
        }

        SWEP.Zoom = {
            IdleSway = 0.1,
            FovMultiplier = 0.95,
            ViewModelFovMultiplier = 1,
            Blur = {
                EyeFocusDistance = 8
            }
        }

        -- w_ is rigged like the official w_mcharlie / w_glock; align via tag_sling or tag_pistol_offset.
        SWEP.WorldModelOffsets = {
            Bone = "{{{d.WmBone}}}",
            Angles = {{{d.WmAngles}}},
            Pos = {{{d.WmPos}}}
        }

        SWEP.ViewModelOffsets = {
            Aim = {
                Angles = Angle(0, 0, 0),
                Pos = Vector(0, 0, 0)
            },

            Idle = {
                Angles = Angle(0, 0, 0),
                Pos = Vector(0, 0, 0)
            },

            Inspection = {
                Bone = "{{{d.WmBone}}}",
                X = {
                    [0] = {Pos = Vector(0, 2, -2), Angles = Angle(30, 0, -30)},
                    [1] = {Pos = Vector(0, 0, 0), Angles = Angle(0, 0, 0)}
                },
                Y = {
                    [0] = {Pos = Vector(2, 0, 0), Angles = Angle(-30, -30, 0)},
                    [1] = {Pos = Vector(-4, 0, 0), Angles = Angle(0, 30, 0)}
                }
            }
        }

        SWEP.Shell = "{{{d.Shell}}}"

        SWEP.BlueprintInspect = false
        SWEP.BlueprintInspectLarge = false
        SWEP.BlueprintInspectHolo = false
        SWEP.BlueprintImpactEffect = false
        SWEP.BlueprintKillEffect = false

        local function hasBlueprintInspect(self, key)
            if (not key) then return false end
            if (self:IsAkimbo()) then
                return self.AkimboAnimations ~= nil and self.AkimboAnimations[key] ~= nil
            end
            local anim = self.Animations and self.Animations[key]
            return anim ~= nil and anim.IsBlueprintInspect == true
        end

        function SWEP:GetTranslatedAnimIndex(seqIndex)
            local base = baseclass.Get("mg_base")
            local translated = base and base.GetTranslatedAnimIndex and base.GetTranslatedAnimIndex(self, seqIndex) or seqIndex
            if (translated == "Inspect" and not self:HasFlag("Customizing")) then
                local maxClip = (self.Primary and self.Primary.ClipSize) or self:GetMaxClip1() or 0
                if (self.BlueprintInspectLarge and maxClip >= 45 and hasBlueprintInspect(self, self.BlueprintInspectLarge)) then
                    return self.BlueprintInspectLarge
                end
                if (self.BlueprintInspect and hasBlueprintInspect(self, self.BlueprintInspect)) then
                    return self.BlueprintInspect
                end
            end
            return translated
        end
        """ + tpikBlock + akimboInclude + "\n";
    }

    private static string Seconds(int frames) => (Math.Max(1, frames) / Fps).ToString("0.###", CultureInfo.InvariantCulture);

    private static int Seed(string text) => (int)(text.Aggregate(17u, (hash, c) => hash * 31 + c) % 100000);

    /// <summary>Lua/file-safe lowercase identifier.</summary>
    public static string Identifier(string text) =>
        new string(text.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray()).Trim('_');

    /// <summary>Escapes text for a double-quoted Lua string (display names like 9mm "PM").</summary>
    public static string LuaString(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "\\n");
}

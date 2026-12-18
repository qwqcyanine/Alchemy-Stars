using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace AlchemyStars.Engine;

/// <summary>CoD attachment pack entry discovered for CW 2.5 (category, class, mount bone, optional local reticle position &amp; aim key).</summary>
public sealed record Cw25PackPart(string Category, string Class, string Mount, Vector3? ReticleLocal = null, string? AimKey = null,
    Vector3? BackupReticleLocal = null, float BackupRollDeg = 0f);

/// <param name="Groups">Attachment bodygroups in meshes.qc order (bodygroup index = position + 1): token + root bone per part.</param>
/// <param name="Sequences">Compiled sequence -> frame count at 30 fps, mag seat/checkpoint frame, QC body (for 5004 foley extraction).</param>
/// <param name="Sight">Solved CW 2.5 IronsightPos / IronsightAng (applied in CW_VM's rotate-then-translate order).</param>
/// <param name="WmCenter">Bounding-box center of the worldmodel receiver mesh (inches) for dropped weapons.</param>
/// <param name="GripPoses">att_cod_* grip class -> baked left-hand grip pose parameter name.</param>
/// <param name="GripLayers">All grip pose parameter names compiled into the viewmodel.</param>
/// <param name="OpticSights">Per-sight AimKey -> solved CW 2.5 (Pos, Ang) so every CoD pack optic aligns with the eye.</param>
/// <param name="SightBodygroupIndex">1-based Source bodygroup index of "tag_sight" when present on the viewmodel, or null.</param>
public sealed record Cw25Weapon(
    string Name,
    string ViewModel,
    string WorldModel,
    bool IncludeHands,
    IReadOnlyList<(string Token, string Root)[]> Groups,
    IReadOnlyDictionary<string, (int Frames, int? MagFrame, string Body)> Sequences,
    (Vector3 Pos, Vector3 Ang)? Sight = null,
    Vector3? WmCenter = null,
    string PrintName = "",
    IReadOnlyCollection<string>? Sounds = null,
    IReadOnlyList<bool>? EmptyDefaults = null,
    IReadOnlySet<string>? Suppressed = null,
    CodFireSet? Fire = null,
    Cod20Stats.Weapon? CodStats = null,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, float>>? CodPartMods = null,
    IReadOnlyDictionary<string, string>? CodPartNames = null,
    IReadOnlyDictionary<string, string>? PartIcons = null,
    IReadOnlyList<Cw25PackPart>? PackParts = null,
    IReadOnlySet<string>? Mounts = null,
    string SubCategory = "",
    string Category = "",
    IReadOnlyDictionary<string, Vector3>? MuzzleOffsets = null,
    IReadOnlyDictionary<string, string>? GripPoses = null,
    IReadOnlyList<string>? GripLayers = null,
    IReadOnlyDictionary<string, (Vector3 Pos, Vector3 Ang)>? OpticSights = null,
    int? SightBodygroupIndex = null,
    int? StrapBodygroupIndex = null,
    int? HandguardBodygroupIndex = null,
    int? RailLaserBodygroupIndex = null,
    bool HasLaserTop = false,
    bool HasLaserSide = false,
    IReadOnlyDictionary<string, (Vector3 Pos, Vector3 Ang)>? BackupSights = null,
    (Vector3 Pos, Vector3 Ang)? WmOffset = null,
    string? SelectIcon = null,
    IReadOnlyDictionary<string, string>? SlotIcons = null,
    string? ParticlePcf = null,
    bool IronReticle = false,
    bool IntegratedM203 = false,
    (Vector3 Pos, Vector3 Ang)? M203Sight = null,
    Cw25AkimboSpec? Akimbo = null);

/// <summary>
/// Writes a standalone Customizable Weaponry 2.5 SWEP (lua/weapons/cw_&lt;name&gt;/{shared,sh_sounds}.lua)
/// and bodygroup attachment registrations (lua/cw/shared/attachments/cw_&lt;name&gt;_atts.lua).
/// </summary>
public static partial class Cw25Lua
{
    private const float Fps = 30;

    private static readonly (string Variant, string Suffix)[] MagVariants = [("smag", "_smag"), ("xmag", "_xmag")];

    private static readonly Dictionary<string, string> SlotHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["tag_barrel_attach"] = "Barrel",
        ["tag_mag_attach"] = "Magazine",
        ["tag_stock_attach"] = "Stock",
        ["tag_pistolgrip_attach"] = "Grip",
        ["tag_grip_attach"] = "Underbarrel",
        ["tag_scope"] = "Sight",
        ["tag_laser_attach"] = "Rail",
        ["tag_silencer"] = "Muzzle",
    };

    private static readonly Dictionary<string, string> PackHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sights"] = "Sight",
        ["muzzles"] = "Muzzle",
        ["grips"] = "Foregrip",
    };

    /// <summary>Returns the lua/ root that was written.</summary>
    public static string Write(string output, Cw25Weapon weapon)
    {
        var root = Path.Combine(output, "lua");
        var id = MwBaseLua.Identifier(weapon.Name);
        var className = "cw_" + id;
        var swepDir = Path.Combine(root, "weapons", className);
        var attsDir = Path.Combine(root, "cw", "shared", "attachments");
        Directory.CreateDirectory(swepDir);
        Directory.CreateDirectory(attsDir);

        var soundsFile = Path.Combine(swepDir, "sh_sounds.lua");
        if (!File.Exists(soundsFile))
            LuaFile.Write(soundsFile, $"-- Generated by Alchemy Stars: {weapon.Name} sounds\n");

        var bgNames = new string[weapon.Groups.Count];
        var attsLua = new StringBuilder($"-- Generated by Alchemy Stars: bodygroup attachments for {className}.\n");
        var defaultMag = weapon.Groups.Select(group => QcAttachments.Capacity(group[0].Token)).FirstOrDefault(rounds => rounds is not null);
        var slots = new List<(string Header, List<string> Atts, string? Exclusions)>();
        var suppressedAtts = new List<string>();
        var barrelMuzzleMoves = new List<(string AttName, Vector3 Offset)>();

        for (var group = 0; group < weapon.Groups.Count; group++)
        {
            var parts = weapon.Groups[group];
            var bgIndex = group + 1; // 0 is receiver
            var empty = weapon.EmptyDefaults is { } flags && group < flags.Count && flags[group];
            var slotAtts = new List<string>();
            var defaultIndex = empty ? parts.Length : 0;
            var groupShort = parts.MinBy(part => part.Token.Length).Token.Split('_')[0];
            bgNames[group] = groupShort;

            for (var part = empty ? 0 : 1; part < parts.Length; part++)
            {
                var token = parts[part].Token;
                var attName = $"bg_{id}_{MwBaseLua.Identifier(token)}";
                slotAtts.Add(attName);

                var isSuppressed = weapon.Suppressed?.Contains(token) == true;
                if (isSuppressed) suppressedAtts.Add(attName);
                if (weapon.MuzzleOffsets?.TryGetValue(token, out var muzzleDelta) == true)
                    barrelMuzzleMoves.Add((attName, muzzleDelta));

                var display = MwBaseLua.LuaString(weapon.CodPartNames?.GetValueOrDefault(token) ?? token);
                var shortName = MwBaseLua.LuaString(ShortName(weapon.CodPartNames?.GetValueOrDefault(token) ?? token));
                var capacity = QcAttachments.Capacity(token);
                var magVariant = capacity is { } r ? QcAttachments.MagVariant(r, defaultMag) : null;
                var icon = weapon.PartIcons?.GetValueOrDefault(token);
                var mods = weapon.CodPartMods?.GetValueOrDefault(token);

                attsLua.AppendLine("do")
                    .AppendLine("    local att = {}")
                    .AppendLine($"    att.name = \"{attName}\"")
                    .AppendLine($"    att.displayName = \"{display}\"")
                    .AppendLine($"    att.displayNameShort = \"{shortName}\"")
                    .AppendLine("    att.isBG = true");
                if (isSuppressed) attsLua.AppendLine("    att.isSuppressor = true");
                var statBlock = StatModifiersBlock(mods);
                if (statBlock.Length > 0) attsLua.AppendLine($"    att.statModifiers = {statBlock}");
                if (icon is not null)
                    attsLua.AppendLine($"    if CLIENT then\n        att.displayIcon = surface.GetTextureID(\"{icon}\")\n    end");

                attsLua.AppendLine("    function att:attachFunc()")
                    .AppendLine($"        self:setBodygroup({bgIndex}, {part})");
                if (isSuppressed)
                {
                    attsLua.AppendLine("        self:updateSoundTo(self.FireSoundSuppressed, CustomizableWeaponry.sounds.SUPPRESSED)")
                        .AppendLine("        self.dt.Suppressed = true");
                }
                if (capacity is { } rounds)
                {
                    attsLua.AppendLine("        self:unloadWeapon()")
                        .AppendLine($"        self.Primary.ClipSize = {rounds}")
                        .AppendLine($"        self.Primary.ClipSize_Orig = {rounds}");
                    if (magVariant is not null)
                    {
                        var suffix = MagVariants.First(item => item.Variant == magVariant).Suffix;
                        if (weapon.Sequences.ContainsKey("reload" + suffix))
                        {
                            attsLua.AppendLine($"        self.Animations.reload = \"reload{suffix}\"");
                            var (frames, magFrame, _) = weapon.Sequences["reload" + suffix];
                            attsLua.AppendLine($"        self.ReloadTime = {Num((magFrame ?? (int)(frames * 0.6f)) / Fps)}")
                                .AppendLine($"        self.ReloadHalt = {Num(frames / Fps)}");
                        }
                        if (weapon.Sequences.ContainsKey("reload_empty" + suffix))
                        {
                            attsLua.AppendLine($"        self.Animations.reload_empty = \"reload_empty{suffix}\"");
                            var (frames, magFrame, _) = weapon.Sequences["reload_empty" + suffix];
                            attsLua.AppendLine($"        self.ReloadTime_Empty = {Num((magFrame ?? (int)(frames * 0.6f)) / Fps)}")
                                .AppendLine($"        self.ReloadHalt_Empty = {Num(frames / Fps)}");
                        }
                    }
                }
                attsLua.AppendLine("    end");

                attsLua.AppendLine("    function att:detachFunc()")
                    .AppendLine($"        self:setBodygroup({bgIndex}, {defaultIndex})");
                if (isSuppressed)
                {
                    attsLua.AppendLine("        self:restoreSound()")
                        .AppendLine("        self.dt.Suppressed = false");
                }
                if (capacity is not null)
                {
                    attsLua.AppendLine("        self:unloadWeapon()")
                        .AppendLine("        self.Primary.ClipSize = self.Primary.ClipSize_ORIG_REAL")
                        .AppendLine("        self.Primary.ClipSize_Orig = self.Primary.ClipSize_ORIG_REAL");
                    if (magVariant is not null)
                    {
                        var baseReload = weapon.Sequences.GetValueOrDefault("reload");
                        var baseEmpty = weapon.Sequences.GetValueOrDefault("reload_empty");
                        if (weapon.Sequences.ContainsKey("reload" + (magVariant == "smag" ? "_smag" : "_xmag")) && baseReload.Frames > 0)
                        {
                            attsLua.AppendLine("        self.Animations.reload = \"reload\"")
                                .AppendLine($"        self.ReloadTime = {Num((baseReload.MagFrame ?? (int)(baseReload.Frames * 0.6f)) / Fps)}")
                                .AppendLine($"        self.ReloadHalt = {Num(baseReload.Frames / Fps)}");
                        }
                        if (weapon.Sequences.ContainsKey("reload_empty" + (magVariant == "smag" ? "_smag" : "_xmag")) && baseEmpty.Frames > 0)
                        {
                            attsLua.AppendLine("        self.Animations.reload_empty = \"reload_empty\"")
                                .AppendLine($"        self.ReloadTime_Empty = {Num((baseEmpty.MagFrame ?? (int)(baseEmpty.Frames * 0.6f)) / Fps)}")
                                .AppendLine($"        self.ReloadHalt_Empty = {Num(baseEmpty.Frames / Fps)}");
                        }
                    }
                }
                attsLua.AppendLine("    end")
                    .AppendLine("    CustomizableWeaponry:registerAttachment(att)")
                    .AppendLine("end\n");
            }

            if (slotAtts.Count > 0)
            {
                var header = SlotHeaders.GetValueOrDefault(parts[0].Root, parts[0].Token);
                slots.Add((header, slotAtts, null));
            }
        }

        // Sling strap bodygroup ("strap") starts at submodel 0 (blank) and stays hidden by default:
        // CoD zero-g/spline sling straps stretch in Source without per-weapon cloth simulation.

        // Pack slots: sights, muzzles, grips mounted on bones this weapon actually carries.
        var packParts = (weapon.PackParts ?? []).Where(part => weapon.Mounts?.Contains(part.Mount) == true).ToArray();
        var attachmentModels = new StringBuilder();
        foreach (var packGroup in packParts.GroupBy(part => part.Category, StringComparer.OrdinalIgnoreCase))
        {
            var header = PackHeaders.GetValueOrDefault(packGroup.Key, packGroup.Key);
            var list = packGroup.Select(part => part.Class).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string? exclusions = packGroup.Key.Equals("muzzles", StringComparison.OrdinalIgnoreCase) && suppressedAtts.Count > 0
                ? string.Join(", ", suppressedAtts.Select(a => $"{a} = true"))
                : null;
            slots.Add((header, list, exclusions));

            foreach (var part in packGroup)
            {
                var animFlag = part.Class.Contains("vmh", StringComparison.OrdinalIgnoreCase) ? ", animated = true" : "";
                attachmentModels.AppendLine($"        [\"{part.Class}\"] = {{model = \"models/cod_attachments/{part.Class}.mdl\", bone = \"{part.Mount}\", pos = Vector(0, 0, 0), angle = Angle(0, 0, 0), size = Vector(1, 1, 1){animFlag}}},");
            }
        }

        if (weapon.HandguardBodygroupIndex is { } hgBg)
        {
            var hgAttName = $"att_{id}_no_handguard";
            var sideLaserName = $"att_{id}_peq_side";
            var hgIcon = weapon.SlotIcons?.GetValueOrDefault("rail_cover");
            attsLua.AppendLine("do")
                .AppendLine("    local att = {}")
                .AppendLine($"    att.name = \"{hgAttName}\"")
                .AppendLine("    att.displayName = \"Remove Rail Cover\"")
                .AppendLine("    att.displayNameShort = \"No Cover\"")
                .AppendLine("    att.isBG = true");
            if (hgIcon is not null)
                attsLua.AppendLine($"    if CLIENT then\n        att.displayIcon = surface.GetTextureID(\"{hgIcon}\")\n    end");
            attsLua.AppendLine("    function att:attachFunc()")
                .AppendLine($"        self:setBodygroup({hgBg}, 1)")
                .AppendLine("    end")
                .AppendLine("    function att:detachFunc()")
                .AppendLine($"        if not (self.ActiveAttachments and self.ActiveAttachments[\"{sideLaserName}\"]) then")
                .AppendLine($"            self:setBodygroup({hgBg}, 0)")
                .AppendLine("        end")
                .AppendLine("    end")
                .AppendLine("    CustomizableWeaponry:registerAttachment(att)")
                .AppendLine("end\n");
            slots.Add(("Rail Cover", [hgAttName], null));
        }

        if (weapon.RailLaserBodygroupIndex is { } laserBg && (weapon.HasLaserTop || weapon.HasLaserSide))
        {
            var emitterBone = weapon.Mounts?.Contains("tag_laser") == true ? "tag_laser" : "tag_flash";
            var laserAtts = new List<string>();
            void EmitPeq(string suffix, string display, string shortName, int bgIndex, bool hidesHandguard)
            {
                var attName = $"att_{id}_{suffix}";
                var hgAttName = $"att_{id}_no_handguard";
                laserAtts.Add(attName);
                var peqIcon = weapon.SlotIcons?.GetValueOrDefault("laser") ?? "atts/anpeq15";
                attsLua.AppendLine("do")
                    .AppendLine("    local att = {}")
                    .AppendLine($"    att.name = \"{attName}\"")
                    .AppendLine($"    att.displayName = \"{display}\"")
                    .AppendLine($"    att.displayNameShort = \"{shortName}\"")
                    .AppendLine("    att.laserRange = 4096")
                    .AppendLine("    att.laserBeamRange = 75")
                    .AppendLine("    att.colorType = CustomizableWeaponry.colorableParts.COLOR_TYPE_BEAM")
                    .AppendLine("    att.laserAimViewPunch = true")
                    .AppendLine("    att.highReadySpreadBoost = 0.2")
                    .AppendLine("    att.statModifiers = {HipSpreadMult = -0.2, MaxSpreadIncMult = -0.15}")
                    .AppendLine("    if CLIENT then")
                    .AppendLine($"        att.displayIcon = surface.GetTextureID(\"{peqIcon}\")")
                    .AppendLine("        att.reticle = \"cw2/reticles/aim_reticule\"")
                    .AppendLine("    end")
                    .AppendLine("    function att:attachFunc()")
                    .AppendLine($"        self:setBodygroup({laserBg}, {bgIndex})");
                if (hidesHandguard && weapon.HandguardBodygroupIndex is { } hgIdx)
                    attsLua.AppendLine($"        self:setBodygroup({hgIdx}, 1)");
                attsLua.AppendLine("    end")
                    .AppendLine("    function att:detachFunc()")
                    .AppendLine($"        self:setBodygroup({laserBg}, 0)");
                if (hidesHandguard && weapon.HandguardBodygroupIndex is { } hgIdx2)
                    attsLua.AppendLine($"        if not (self.ActiveAttachments and self.ActiveAttachments[\"{hgAttName}\"]) then self:setBodygroup({hgIdx2}, 0) end");
                attsLua.AppendLine("    end")
                    .AppendLine("    CustomizableWeaponry.laser.register(att)")
                    .AppendLine("    CustomizableWeaponry:registerAttachment(att)")
                    .AppendLine("end\n");
                attachmentModels.AppendLine($"        [\"{attName}\"] = {{model = \"models/props_junk/PopCan01a.mdl\", bone = \"{emitterBone}\", pos = Vector(0, 0, 0), angle = Angle(0, 0, 0), size = Vector(0.0001, 0.0001, 0.0001)}},");
            }

            if (weapon.HasLaserTop) EmitPeq("peq_top", "PEQ-15 (Top)", "PEQ Top", 1, hidesHandguard: false);
            if (weapon.HasLaserSide) EmitPeq("peq_side", "PEQ-15 (Side)", "PEQ Side", weapon.HasLaserTop ? 2 : 1, hidesHandguard: true);
            slots.Add(("Rail", laserAtts, null));
        }

        // Muzzle position dependencies when a longer/shorter barrel shifts tag_silencer in its parent frame.
        // CW 2.5 positionAttachmentModel adds Forward*x + Right*y + Up*z; source bone local Y = -Right, hence (x, -y, z).
        var posDeps = new StringBuilder();
        if (barrelMuzzleMoves.Count > 0)
        {
            foreach (var muzzle in packParts.Where(part => part.Category.Equals("muzzles", StringComparison.OrdinalIgnoreCase)))
            {
                posDeps.AppendLine($"        [\"{muzzle.Class}\"] = {{");
                foreach (var (attName, offset) in barrelMuzzleMoves)
                    posDeps.AppendLine($"            [\"{attName}\"] = Vector({Num(offset.X)}, {Num(-offset.Y)}, {Num(offset.Z)}),");
                posDeps.AppendLine("        },");
            }
        }

        var hasCodTraits = weapon.CodStats is not null || weapon.Sequences.ContainsKey("reload_fast");
        var codAmmoAtts = new List<string>();
        var codPerkAtts = new List<string>();
        var codMagAtts = new List<string>();
        if (hasCodTraits)
        {
            void EmitTrait(string attName, string iconKey, string display, string shortName, string statModifiers, string? clientDesc, string attachBody, string detachBody, List<string> targetList)
            {
                targetList.Add(attName);
                var traitIcon = weapon.SlotIcons?.GetValueOrDefault(iconKey);
                attsLua.AppendLine("do")
                    .AppendLine("    local att = {}")
                    .AppendLine($"    att.name = \"{attName}\"")
                    .AppendLine($"    att.displayName = \"{display}\"")
                    .AppendLine($"    att.displayNameShort = \"{shortName}\"")
                    .AppendLine($"    att.statModifiers = {statModifiers}");
                if (traitIcon is not null || !string.IsNullOrEmpty(clientDesc))
                {
                    attsLua.AppendLine("    if CLIENT then");
                    if (traitIcon is not null)
                        attsLua.AppendLine($"        att.displayIcon = surface.GetTextureID(\"{traitIcon}\")");
                    if (!string.IsNullOrEmpty(clientDesc))
                        attsLua.AppendLine($"        att.description = {{[1] = {{t = \"{clientDesc}\", c = CustomizableWeaponry.textColors.POSITIVE}}}}");
                    attsLua.AppendLine("    end");
                }
                if (!string.IsNullOrEmpty(attachBody))
                {
                    attsLua.AppendLine("    function att:attachFunc()")
                        .AppendLine(attachBody)
                        .AppendLine("    end")
                        .AppendLine("    function att:detachFunc()")
                        .AppendLine(detachBody)
                        .AppendLine("    end");
                }
                attsLua.AppendLine("    CustomizableWeaponry:registerAttachment(att)")
                    .AppendLine("end\n");
            }

            var fastRelSeq = ResolveSeq(weapon.Sequences, "reload_fast", "reload_fast_legendary");
            var fastRelEmptySeq = ResolveSeq(weapon.Sequences, "reload_empty_fast", "reload_empty_fast_legendary");
            var hasFastRel = fastRelSeq is not null;
            var hasFastRelEmpty = fastRelEmptySeq is not null;
            var baseRelKey = ResolveSeq(weapon.Sequences, "reload", "reload_legendary") ?? "reload";
            var (baseRelTime, baseRelHalt) = ReloadTimings(weapon.Sequences, baseRelKey, 1.65f, 2.1f);
            var (fastRelTime, fastRelHalt) = hasFastRel ? ReloadTimings(weapon.Sequences, fastRelSeq!, baseRelTime * 0.72f, baseRelHalt * 0.75f) : (baseRelTime, baseRelHalt);
            var (fastEmptyTime, fastEmptyHalt) = hasFastRelEmpty ? ReloadTimings(weapon.Sequences, fastRelEmptySeq!, fastRelTime, fastRelHalt) : (fastRelTime, fastRelHalt);

            var dexAttach = new StringBuilder();
            var dexDetach = new StringBuilder();
            if (hasFastRel)
            {
                dexAttach.AppendLine("        self._codFastReload = true")
                    .AppendLine("        self._reload_Orig = self._reload_Orig or self.Animations.reload")
                    .AppendLine($"        self.Animations.reload = \"{fastRelSeq}\"")
                    .AppendLine("        self._ReloadTime_Orig = self._ReloadTime_Orig or self.ReloadTime")
                    .AppendLine("        self._ReloadHalt_Orig = self._ReloadHalt_Orig or self.ReloadHalt")
                    .AppendLine($"        self.ReloadTime = {Num(fastRelTime)}")
                    .Append($"        self.ReloadHalt = {Num(fastRelHalt)}");
                dexDetach.AppendLine("        self._codFastReload = false")
                    .AppendLine("        self.Animations.reload = self._reload_Orig or self.Animations.reload")
                    .AppendLine("        if self._ReloadTime_Orig then self.ReloadTime = self._ReloadTime_Orig end")
                    .Append("        if self._ReloadHalt_Orig then self.ReloadHalt = self._ReloadHalt_Orig end");
            }
            if (hasFastRelEmpty)
            {
                if (dexAttach.Length > 0) { dexAttach.AppendLine(); dexDetach.AppendLine(); }
                dexAttach.AppendLine("        self._reload_empty_Orig = self._reload_empty_Orig or self.Animations.reload_empty")
                    .AppendLine($"        self.Animations.reload_empty = \"{fastRelEmptySeq}\"")
                    .AppendLine("        self._ReloadTime_Empty_Orig = self._ReloadTime_Empty_Orig or self.ReloadTime_Empty")
                    .AppendLine("        self._ReloadHalt_Empty_Orig = self._ReloadHalt_Empty_Orig or self.ReloadHalt_Empty")
                    .AppendLine($"        self.ReloadTime_Empty = {Num(fastEmptyTime)}")
                    .Append($"        self.ReloadHalt_Empty = {Num(fastEmptyHalt)}");
                dexDetach.AppendLine("        self.Animations.reload_empty = self._reload_empty_Orig or self.Animations.reload_empty")
                    .AppendLine("        if self._ReloadTime_Empty_Orig then self.ReloadTime_Empty = self._ReloadTime_Empty_Orig end")
                    .Append("        if self._ReloadHalt_Empty_Orig then self.ReloadHalt_Empty = self._ReloadHalt_Empty_Orig end");
            }
            if (hasFastRel || hasFastRelEmpty)
            {
                dexAttach.AppendLine().Append("        if self.updateCodAnimations then self:updateCodAnimations() end");
                dexDetach.AppendLine().Append("        if self.updateCodAnimations then self:updateCodAnimations() end");
            }

            var iw7Atts = weapon.CodStats is { Attachments: { Length: > 0 } list } && weapon.CodStats.Name.StartsWith("iw7_", StringComparison.OrdinalIgnoreCase)
                ? list : null;
            // Dexterity is an IW7 perk (faster reload); only offered when the gun has CoD's fast reload clips to show it.
            if (iw7Atts is null || hasFastRel)
                EmitTrait($"att_{id}_perk_dexterity", "dexterity", "Dexterity", "Dexterity",
                    hasFastRel ? "{}" : "{ReloadSpeedMult = 0.25}",
                    hasFastRel ? "Faster tactical & empty reload (Sleight of Hand)." : null,
                    dexAttach.ToString(), dexDetach.ToString(), codPerkAtts);
            if (iw7Atts is not null)
            {
                // IW7 Gunsmith attachments this gun really has (iw7_weapons.json "attachments"), with the game's own modifiers
                // (attachment_mods): FMJ penetrate x2, High Caliber/Faraday Slug damage x1.12 / head x1.35, Ram Servo/Ricochet
                // penetrate x2 + ricochet, Overclock penetrate x3 / damage +25%, Rifled Barrel/Particle Amp range x1.25,
                // Quickdraw ADS x1.35 / draw x1.2, Laser hip spread x0.65, Stock ADS move speed x1.25, Extended Mags clip x1.5,
                // Fusion Mag clip x1.2 + 3x energy auto-recharge, Ballistic CPU sway/spread reduction, Auto Sear full-auto,
                // Rapid Fire ROF +15%, Grip recoil x0.85, Marksman sniper/marksman recoil -25%.
                bool Has(params string[] prefixes) => iw7Atts.Any(a => prefixes.Any(p => a.StartsWith(p, StringComparison.OrdinalIgnoreCase)));
                var isEnergyWep = IsEnergy(weapon);
                const string ClipAttach = "        self:unloadWeapon()\n        local base = self.Primary.ClipSize_ORIG_REAL or self.Primary.ClipSize_Orig or self.Primary.ClipSize\n        local ext = math.Round(base * 1.5)\n        self.Primary.ClipSize = ext\n        self.Primary.ClipSize_Orig = ext";
                const string FusionClipAttach = "        self.CodFusionMag = true\n        self:unloadWeapon()\n        local base = self.Primary.ClipSize_ORIG_REAL or self.Primary.ClipSize_Orig or self.Primary.ClipSize\n        local ext = math.Round(base * 1.2)\n        self.Primary.ClipSize = ext\n        self.Primary.ClipSize_Orig = ext";
                const string ClipDetach = "        self:unloadWeapon()\n        local orig = self.Primary.ClipSize_ORIG_REAL or self.Primary.ClipSize_Orig\n        if orig then\n            self.Primary.ClipSize = orig\n            self.Primary.ClipSize_Orig = orig\n        end";
                const string FusionClipDetach = "        self.CodFusionMag = nil\n        self:unloadWeapon()\n        local orig = self.Primary.ClipSize_ORIG_REAL or self.Primary.ClipSize_Orig\n        if orig then\n            self.Primary.ClipSize = orig\n            self.Primary.ClipSize_Orig = orig\n        end";

                if (iw7Atts.Contains("fmj", StringComparer.OrdinalIgnoreCase) || Has("mod_fmje"))
                    EmitTrait($"att_{id}_ammo_fmj", "fmj", "FMJ", "FMJ", "{}",
                        "Double bullet penetration.",
                        "        self.PenMod_Orig = self.PenMod_Orig or self.PenMod or 1\n        self.PenMod = self.PenMod_Orig * 2\n        self.CanPenetrate = true",
                        "        if self.PenMod_Orig then self.PenMod = self.PenMod_Orig end",
                        codAmmoAtts);
                if (Has("highcal"))
                    EmitTrait($"att_{id}_ammo_highcal", "highcal",
                        isEnergyWep ? "Faraday Slug" : "Hollow Point",
                        isEnergyWep ? "Faraday" : "Hollow Pt",
                        "{DamageMult = 0.12}",
                        "+35% Headshot damage.",
                        "        self.CodHeadMult = 1.35", "        self.CodHeadMult = nil", codAmmoAtts);
                if (Has("reflect"))
                    EmitTrait($"att_{id}_ammo_reflect", "reflect", "Ram Servo", "Ram Servo", "{}",
                        "Energy shots ricochet off hard surfaces & x2 penetration.",
                        "        self.RicochetMaxDot_Orig = self.RicochetMaxDot_Orig or self.RicochetMaxDot\n        self.RicochetMaxDot = 0.85\n        self.CanRicochet = true\n        self.PenMod_Orig = self.PenMod_Orig or self.PenMod or 1\n        self.PenMod = self.PenMod_Orig * 2",
                        "        if self.RicochetMaxDot_Orig then self.RicochetMaxDot = self.RicochetMaxDot_Orig end\n        if self.PenMod_Orig then self.PenMod = self.PenMod_Orig end", codAmmoAtts);
                if (Has("overclock"))
                    EmitTrait($"att_{id}_ammo_overclock", "overclock", "Overclock", "Overclock", "{DamageMult = 0.25}",
                        "3x energy penetration & increased damage.",
                        "        self.PenMod_Orig = self.PenMod_Orig or self.PenMod or 1\n        self.PenMod = self.PenMod_Orig * 3",
                        "        if self.PenMod_Orig then self.PenMod = self.PenMod_Orig end", codAmmoAtts);

                if (iw7Atts.Contains("xmags", StringComparer.OrdinalIgnoreCase) || Has("xmags_"))
                    EmitTrait($"att_{id}_mag_xmags", "extmag", "Extended Mags", "Ext. Mags", "{ReloadSpeedMult = -0.05}",
                        "+50% Magazine capacity.", ClipAttach, ClipDetach, codMagAtts);
                if (Has("xmagse", "mod_xmagse"))
                    EmitTrait($"att_{id}_mag_fusion", "fusion", "Fusion Mag", "Fusion", "{}",
                        "+20% Cell capacity & 3x faster automatic energy recharge.",
                        FusionClipAttach, FusionClipDetach, codMagAtts);

                if (Has("fastaim"))
                    EmitTrait($"att_{id}_perk_quickdraw", "quickdraw", "Quickdraw", "Quickdraw", "{DrawSpeedMult = 0.2}",
                        "+35% Aim down sight speed.",
                        "        if CLIENT then\n            self.ApproachSpeed_Orig = self.ApproachSpeed_Orig or self.ApproachSpeed\n            self.ApproachSpeed = self.ApproachSpeed_Orig * 1.35\n        end",
                        "        if CLIENT and self.ApproachSpeed_Orig then self.ApproachSpeed = self.ApproachSpeed_Orig end", codPerkAtts);
                if (Has("stock"))
                    EmitTrait($"att_{id}_perk_stock", "stock", "Stock", "Stock", "{VelocitySensitivityMult = -0.2}",
                        "+25% Movement speed while aiming.", "", "", codPerkAtts);
                if (Has("hipaim"))
                    EmitTrait($"att_{id}_perk_laser", "laser", "Laser Sight", "Laser", "{HipSpreadMult = -0.35}",
                        "Tighter hip fire spread.", "", "", codPerkAtts);
                if (Has("barrelrange"))
                    EmitTrait($"att_{id}_perk_rifling", isEnergyWep ? "particleamp" : "rifled",
                        isEnergyWep ? "Particle Amp" : "Rifled Barrel",
                        isEnergyWep ? "Part. Amp" : "Rifled",
                        "{}",
                        "+25% Effective damage range.",
                        "        self.EffectiveRange_Orig = self.EffectiveRange_Orig or self.EffectiveRange or 1600\n        self.EffectiveRange = self.EffectiveRange_Orig * 1.25",
                        "        if self.EffectiveRange_Orig then self.EffectiveRange = self.EffectiveRange_Orig end", codPerkAtts);
                if (Has("cpu"))
                    EmitTrait($"att_{id}_perk_cpu", "cpu", "Ballistic CPU", "Bal. CPU", "{AimSpreadMult = -0.25, MaxSpreadIncMult = -0.2}",
                        "Stabilizes sniper sway and tightens aimed accuracy.",
                        "        self.AimBreathingEnabled_Orig = self.AimBreathingEnabled\n        self.AimBreathingEnabled = false",
                        "        self.AimBreathingEnabled = self.AimBreathingEnabled_Orig", codPerkAtts);
                if (Has("firetypeauto"))
                    EmitTrait($"att_{id}_perk_autosear", "autofire", "Auto Sear", "Auto Sear", "{RecoilMult = 0.1}",
                        "Converts weapon to fully automatic fire.",
                        "        self._codOrigAuto = self.Primary.Automatic\n        self._codOrigModes = self.FireModes\n        self.Primary.Automatic = true\n        self.FireModes = {\"auto\", \"semi\"}\n        if self.CycleFiremodes then self.FireMode = \"auto\" end",
                        "        if self._codOrigAuto ~= nil then self.Primary.Automatic = self._codOrigAuto end\n        if self._codOrigModes then self.FireModes = self._codOrigModes end", codPerkAtts);
                if (Has("rof"))
                    EmitTrait($"att_{id}_perk_rof", "rof", "Rapid Fire", "Rapid Fire", "{FireDelayMult = -0.15, HipSpreadMult = 0.1}",
                        "Increased rate of fire.", "", "", codPerkAtts);
                var hasGripModels = (weapon.PackParts ?? []).Any(p => p.Category.Equals("grips", StringComparison.OrdinalIgnoreCase) && weapon.Mounts?.Contains(p.Mount) == true);
                if (Has("griphide") && !hasGripModels)
                    EmitTrait($"att_{id}_perk_grip", "grip", "Grip", "Grip", "{RecoilMult = -0.15}",
                        "-15% Recoil.", "", "", codPerkAtts);
                if (string.Equals(weapon.CodStats?.WeapClass, "sniper", StringComparison.OrdinalIgnoreCase)
                    || weapon.Name.Contains("m1c", StringComparison.OrdinalIgnoreCase))
                    EmitTrait($"att_{id}_perk_marksman", "marksman", "Marksman", "Marksman", "{RecoilMult = -0.25, MaxSpreadIncMult = -0.15}",
                        "Reduced sniper recoil & flinch.", "", "", codPerkAtts);
            }
            else
            {
            EmitTrait($"att_{id}_perk_quickdraw", "quickdraw", "Quickdraw", "Quickdraw", "{DrawSpeedMult = 0.25, OverallMouseSensMult = 0.1}",
                "Faster ADS handling and weapon draw.", "", "", codPerkAtts);
            EmitTrait($"att_{id}_perk_extmag", "extmag", "Extended Mags", "Ext. Mags", "{ReloadSpeedMult = -0.1}",
                "Increases magazine capacity by 50%.",
                "        self:unloadWeapon()\n        local base = self.Primary.ClipSize_ORIG_REAL or self.Primary.ClipSize_Orig or self.Primary.ClipSize\n        local ext = math.Round(base * 1.5)\n        self.Primary.ClipSize = ext\n        self.Primary.ClipSize_Orig = ext",
                "        self:unloadWeapon()\n        local orig = self.Primary.ClipSize_ORIG_REAL or self.Primary.ClipSize_Orig\n        if orig then\n            self.Primary.ClipSize = orig\n            self.Primary.ClipSize_Orig = orig\n        end",
                codPerkAtts);
            EmitTrait($"att_{id}_perk_rifled", "rifled", "Rifled Barrel", "Rifled", "{AimSpreadMult = -0.1, HipSpreadMult = 0.05}",
                "+25% Effective damage range.",
                "        self.EffectiveRange_Orig = self.EffectiveRange_Orig or self.EffectiveRange or 1600\n        self.EffectiveRange = self.EffectiveRange_Orig * 1.25\n        if self.DamageFallOff then\n            self.DamageFallOff_Orig = self.DamageFallOff_Orig or self.DamageFallOff\n            self.DamageFallOff = self.DamageFallOff_Orig * 0.85\n        end",
                "        if self.EffectiveRange_Orig then self.EffectiveRange = self.EffectiveRange_Orig end\n        if self.DamageFallOff_Orig then self.DamageFallOff = self.DamageFallOff_Orig end",
                codPerkAtts);
            EmitTrait($"att_{id}_ammo_fmj", "fmj", "FMJ", "FMJ", "{DamageMult = 0.05, RecoilMult = 0.06}",
                "+75% Material penetration power.",
                "        self.PenMod_Orig = self.PenMod_Orig or self.PenMod or 1\n        self.PenMod = self.PenMod_Orig * 1.75\n        self.CanPenetrate = true",
                "        if self.PenMod_Orig then self.PenMod = self.PenMod_Orig end",
                codAmmoAtts);
            EmitTrait($"att_{id}_ammo_hollowpoint", "hollowpoint", "Faraday Slug", "Faraday", "{DamageMult = 0.12, RecoilMult = 0.1}",
                "Increased ballistic lethality at close-mid range.",
                "        self.EffectiveRange_Orig = self.EffectiveRange_Orig or self.EffectiveRange or 1600\n        self.EffectiveRange = self.EffectiveRange_Orig * 0.9",
                "        if self.EffectiveRange_Orig then self.EffectiveRange = self.EffectiveRange_Orig end",
                codAmmoAtts);
            }
        }
        if (codMagAtts.Count > 0) slots.Add(("Magazine", codMagAtts, null));
        if (weapon.IntegratedM203)
        {
            var ugblAttName = $"att_{id}_ugbl";
            attsLua.AppendLine("do")
                .AppendLine("    local att = {}")
                .AppendLine($"    att.name = \"{ugblAttName}\"")
                .AppendLine("    att.displayName = \"Integrated 40MM GL\"")
                .AppendLine("    att.displayNameShort = \"40MM GL\"")
                .AppendLine("    att.isGrenadeLauncher = true")
                .AppendLine("    att.isBG = true")
                .AppendLine("    if CLIENT then")
                .AppendLine("        att.displayIcon = surface.GetTextureID(\"atts/m203\")")
                .AppendLine("        att.description = {")
                .AppendLine("            [1] = {t = \"Built-in 40MM underbarrel grenade launcher.\", c = CustomizableWeaponry.textColors.POSITIVE},")
                .AppendLine("            [2] = {t = \"Press [E + RMB] to toggle GL mode. Tap slot key to cycle 40MM HE / Buckshot / Smoke.\", c = CustomizableWeaponry.textColors.POSITIVE}")
                .AppendLine("        }")
                .AppendLine("    end")
                .AppendLine("    function att:attachFunc()")
                .AppendLine("        self.ActiveAttachments = self.ActiveAttachments or {}")
                .AppendLine("        self.ActiveAttachments[\"md_m203\"] = true")
                .AppendLine("    end")
                .AppendLine("    function att:detachFunc()")
                .AppendLine("        self.ActiveAttachments = self.ActiveAttachments or {}")
                .AppendLine($"        self.ActiveAttachments[\"{ugblAttName}\"] = true")
                .AppendLine("        self.ActiveAttachments[\"md_m203\"] = true")
                .AppendLine("        if self.Attachments then")
                .AppendLine("            for _, cat in pairs(self.Attachments) do")
                .AppendLine($"                if cat.atts and cat.atts[1] == \"{ugblAttName}\" then cat.last = 1 end")
                .AppendLine("            end")
                .AppendLine("        end")
                .AppendLine("        if SERVER and CustomizableWeaponry and CustomizableWeaponry.grenadeTypes and CustomizableWeaponry.grenadeTypes.cycleGrenades then")
                .AppendLine("            CustomizableWeaponry.grenadeTypes.cycleGrenades(self)")
                .AppendLine("        end")
                .AppendLine("    end")
                .AppendLine("    CustomizableWeaponry:registerAttachment(att)")
                .AppendLine("end\n");
            slots.Add(("40MM", [ugblAttName], null));
        }
        if (weapon.Akimbo is { } akimbo)
        {
            var akimboAttName = $"att_{id}_akimbo";
            var akimboExcl = $"{akimboAttName} = true";
            for (var i = 0; i < slots.Count; i++)
            {
                var (hdr, list, ex) = slots[i];
                if (hdr is "Sight" or "Muzzle" or "Foregrip" or "Underbarrel")
                {
                    var mergedEx = string.IsNullOrEmpty(ex) ? akimboExcl : $"{ex}, {akimboExcl}";
                    slots[i] = (hdr, list, mergedEx);
                }
            }
            var akIcon = weapon.SlotIcons?.GetValueOrDefault("akimbo");
            var isShoot = akimbo.Mode == "shoot";
            var akDisplay = isShoot ? "Akimbo" : "Dual Shock Batons";
            var akShort = isShoot ? "Akimbo" : "Batons";
            attsLua.AppendLine("do")
                .AppendLine("    local att = {}")
                .AppendLine($"    att.name = \"{akimboAttName}\"")
                .AppendLine($"    att.displayName = \"{akDisplay}\"")
                .AppendLine($"    att.displayNameShort = \"{akShort}\"")
                .AppendLine("    att.isBG = true")
                .AppendLine("    if CLIENT then");
            if (akIcon is not null)
                attsLua.AppendLine($"        att.displayIcon = surface.GetTextureID(\"{akIcon}\")");
            if (isShoot)
            {
                attsLua.AppendLine("        att.description = {")
                    .AppendLine("            [1] = {t = \"Splits into dual-wield full-auto pistols (original IW7 models & anims).\", c = CustomizableWeaponry.textColors.POSITIVE},")
                    .AppendLine("            [2] = {t = \"Doubles magazine capacity. LMB fires left, RMB fires right.\", c = CustomizableWeaponry.textColors.POSITIVE},")
                    .AppendLine("            [3] = {t = \"Disables aiming down sights and optic/muzzle attachments.\", c = CustomizableWeaponry.textColors.NEGATIVE}")
                    .AppendLine("        }");
            }
            else
            {
                attsLua.AppendLine("        att.description = {")
                    .AppendLine("            [1] = {t = \"Splits into dual electric shock batons (original IW7 melee mode).\", c = CustomizableWeaponry.textColors.POSITIVE},")
                    .AppendLine("            [2] = {t = \"LMB swings left baton, RMB swings right baton (85 shock damage).\", c = CustomizableWeaponry.textColors.POSITIVE},")
                    .AppendLine("            [3] = {t = \"Disables shooting, aiming down sights, and optic/muzzle attachments.\", c = CustomizableWeaponry.textColors.NEGATIVE}")
                    .AppendLine("        }");
            }
            attsLua.AppendLine("    end")
                .AppendLine("    function att:attachFunc()")
                .AppendLine("        if self.enableCodAkimbo then self:enableCodAkimbo() end")
                .AppendLine("    end")
                .AppendLine("    function att:detachFunc()")
                .AppendLine("        if self.disableCodAkimbo then self:disableCodAkimbo() end")
                .AppendLine("    end")
                .AppendLine("    CustomizableWeaponry:registerAttachment(att)")
                .AppendLine("end\n");
            slots.Add(("Conversion", [akimboAttName], null));
        }

        LuaFile.Write(Path.Combine(attsDir, className + "_atts.lua"), attsLua.ToString());
        LuaFile.Write(Path.Combine(swepDir, "shared.lua"), SharedLua(weapon, className, defaultMag, slots, attachmentModels.ToString(), posDeps.ToString(), codAmmoAtts, codPerkAtts));
        Directory.CreateDirectory(Path.Combine(root, "autorun"));
        LuaFile.Write(Path.Combine(root, "autorun", "cw_cod_iw7_common.lua"), CommonAutorunLua);
        return root;
    }

    /// <summary>
    /// Shared by every generated IW7 weapon: the energy cell ammo pool, and energy shots (SWEP.CodEnergy) drawn with the
    /// pulse tracer and pulse impact instead of bullets. Same content from every weapon, so the last writer wins harmlessly.
    /// </summary>
    private const string CommonAutorunLua = """
        -- Generated by Alchemy Stars: shared runtime for the CW 2.5 Infinite Warfare weapons.
        AddCSLuaFile()

        game.AddAmmoType({
            name = "CodEnergyCell",
            dmgtype = DMG_BULLET,
            tracer = TRACER_LINE_AND_WHIZ,
            plydmg = 0,
            npcdmg = 0,
            force = 1200,
            maxcarry = 600,
            minsplash = 4,
            maxsplash = 8
        })

        local codKindCache = {}
        local function codResolveWeaponKind(wepClass, wepObj)
            if wepClass and codKindCache[wepClass] ~= nil then
                return codKindCache[wepClass]
            end
            local tbl = (istable(wepObj) and wepObj)
                or (IsEntity(wepObj) and IsValid(wepObj) and wepObj)
                or (wepClass and weapons.GetStored(wepClass))
            local cls = tostring(wepClass or (tbl and tbl.ClassName) or (IsEntity(wepObj) and IsValid(wepObj) and wepObj:GetClass()) or "")
            local isIw7 = (tbl and (tbl.CodIW7 or tbl.CodEnergy)) or string.StartWith(cls, "cw_iw7_")
            local kind = 0
            if isIw7 then
                local isEnergy = tbl and tbl.CodEnergy and true or false
                local isMulti = tbl and (tbl.Shots or 1) > 1
                if isEnergy then
                    kind = isMulti and 4 or 2
                else
                    kind = isMulti and 3 or 1
                end
            end
            if cls ~= "" and weapons.GetStored(cls) then
                codKindCache[cls] = kind
            end
            return kind
        end

        local function installCodPhysBulletCallback()
            if not (CustomizableWeaponry and CustomizableWeaponry.callbacks and CustomizableWeaponry.callbacks.addNew) then return end
            if CustomizableWeaponry._codFinalizePhysCallbackInstalled then return end
            CustomizableWeaponry._codFinalizePhysCallbackInstalled = true
            CustomizableWeaponry.callbacks:addNew("finalizePhysicalBullet", "CodIW7FinalizePhysBullet", function(wep, bullet)
                local kind = codResolveWeaponKind(bullet and bullet.weapon, wep)
                if kind == 2 or kind == 4 then
                    bullet.isTracer = true
                end
            end)
        end
        installCodPhysBulletCallback()
        hook.Add("Initialize", "CodIW7PhysBulletSharedInit", installCodPhysBulletCallback)

        if CLIENT then
            language.Add("CodEnergyCell_ammo", "Energy Cells")

            local beamMat = Material("effects/laser1")
            local coreMat = Material("trails/laser")
            local glowMat = Material("sprites/light_glow02_add")
            local COD_MUZZLE_BLEND = 384
            local codParticleEmitter
            local codArrivalBolts = {}

            local function getCodEmitter(pos)
                if not IsValid(codParticleEmitter) then
                    codParticleEmitter = ParticleEmitter(pos or EyePos(), false)
                else
                    codParticleEmitter:SetPos(pos or EyePos())
                end
                return codParticleEmitter
            end

            local function spawnCodEnergyImpact(hitPos, hitNormal)
                if not hitPos then return end
                local nrm = hitNormal or Vector(0, 0, 1)
                local em = getCodEmitter(hitPos)
                if IsValid(em) then
                    local flash = em:Add("sprites/light_glow02_add", hitPos + nrm * 1.5)
                    if flash then
                        flash:SetDieTime(0.075)
                        flash:SetStartAlpha(235)
                        flash:SetEndAlpha(0)
                        flash:SetStartSize(6)
                        flash:SetEndSize(22)
                        flash:SetColor(75, 220, 255)
                    end
                    for i = 1, 7 do
                        local sp = em:Add("effects/spark", hitPos + nrm * 1.2)
                        if sp then
                            local dir = (nrm + VectorRand() * 0.85):GetNormalized()
                            sp:SetVelocity(dir * math.Rand(95, 240))
                            sp:SetGravity(Vector(0, 0, -280))
                            sp:SetCollide(true)
                            sp:SetBounce(0.55)
                            sp:SetDieTime(math.Rand(0.11, 0.22))
                            sp:SetStartAlpha(255)
                            sp:SetEndAlpha(0)
                            sp:SetStartSize(2.3)
                            sp:SetEndSize(0.4)
                            sp:SetStartLength(9)
                            sp:SetEndLength(2)
                            sp:SetColor(55, 210, 255)
                        end
                    end
                end
            end

            local function emitCodInFlightWake(headPos, norm, kind, bullet, now)
                if now < (bullet._codNextWake or 0) then return end
                local isEnergy = (kind == 2 or kind == 4)
                bullet._codNextWake = now + (isEnergy and 0.013 or 0.02)
                local em = getCodEmitter(headPos)
                if not IsValid(em) then return end
                local p = em:Add(isEnergy and "effects/spark" or "sprites/light_glow02_add", headPos - norm * math.Rand(4, 24))
                if p then
                    p:SetVelocity(VectorRand() * (isEnergy and 26 or 12) - norm * (isEnergy and 40 or 20))
                    p:SetDieTime(isEnergy and 0.085 or 0.055)
                    p:SetStartAlpha(isEnergy and 205 or 135)
                    p:SetEndAlpha(0)
                    p:SetStartSize(isEnergy and 3.0 or 2.0)
                    p:SetEndSize(0)
                    if isEnergy then
                        p:SetStartLength(7)
                        p:SetEndLength(1)
                        p:SetColor(65, 215, 255)
                    else
                        p:SetColor(255, 175, 70)
                    end
                end
            end

            local function codTracerBlend(bullet, pos)
                local offset = bullet.tracerOffset
                if not offset or not bullet.initialShotPosition then return end
                local travelled = pos:Distance(bullet.initialShotPosition)
                if travelled >= COD_MUZZLE_BLEND then return end
                local weight = 1 - travelled / COD_MUZZLE_BLEND
                pos.x = pos.x + offset.x * weight
                pos.y = pos.y + offset.y * weight
                pos.z = pos.z + offset.z * weight
            end

            local function drawCodBoltSegment(tailPos, headPos, kind, fade)
                local isEnergy = (kind == 2 or kind == 4)
                local scale = (kind == 3 or kind == 4) and 0.68 or 1.0
                if isEnergy then
                    render.SetMaterial(beamMat)
                    render.DrawBeam(tailPos, headPos, 10.2 * scale, 0, 1, Color(20, 150, 255, math.Round(215 * fade)))
                    render.DrawBeam(tailPos, headPos, 5.5 * scale, 0, 1, Color(70, 215, 255, math.Round(245 * fade)))
                    render.SetMaterial(coreMat)
                    render.DrawBeam(tailPos, headPos, 2.4 * scale, 0, 1, Color(230, 252, 255, math.Round(255 * fade)))
                    render.SetMaterial(glowMat)
                    render.DrawSprite(headPos, 21 * scale, 21 * scale, Color(45, 195, 255, math.Round(210 * fade)))
                    render.DrawSprite(headPos, 9 * scale, 9 * scale, Color(235, 253, 255, math.Round(255 * fade)))
                else
                    render.SetMaterial(beamMat)
                    render.DrawBeam(tailPos, headPos, 4.6 * scale, 0, 1, Color(255, 138, 28, math.Round(220 * fade)))
                    render.SetMaterial(coreMat)
                    render.DrawBeam(tailPos, headPos, 1.7 * scale, 0, 1, Color(255, 242, 195, math.Round(250 * fade)))
                    render.SetMaterial(glowMat)
                    render.DrawSprite(headPos, 11 * scale, 11 * scale, Color(255, 180, 75, math.Round(195 * fade)))
                    render.DrawSprite(headPos, 5 * scale, 5 * scale, Color(255, 248, 220, math.Round(245 * fade)))
                end
            end

            local scratchHead, scratchTail = Vector(), Vector()
            local function renderCodArrivalBolts(now)
                local n = #codArrivalBolts
                if n == 0 then return end
                local w = 1
                for r = 1, n do
                    local b = codArrivalBolts[r]
                    local frac = (now - b.t0) / b.life
                    if frac < 1 then
                        frac = math.max(frac, 0)
                        local startLead = math.min(b.len, b.segLen * 0.65)
                        local headDist = Lerp(frac, startLead, b.len)
                        local tailDist = math.max(0, headDist - b.segLen)
                        scratchTail.x = b.sx + b.dx * tailDist
                        scratchTail.y = b.sy + b.dy * tailDist
                        scratchTail.z = b.sz + b.dz * tailDist
                        scratchHead.x = b.sx + b.dx * headDist
                        scratchHead.y = b.sy + b.dy * headDist
                        scratchHead.z = b.sz + b.dz * headDist
                        drawCodBoltSegment(scratchTail, scratchHead, b.kind, 1 - frac * 0.45)
                        codArrivalBolts[w] = b
                        w = w + 1
                    end
                end
                for i = w, n do codArrivalBolts[i] = nil end
            end

            -- Replace CW 2.5's physical bullet tracer visual with IW7 energy plasma bolts & UNSA ballistic particles.
            local function installCodCw25PhysBullets()
                if not (CustomizableWeaponry and CustomizableWeaponry.renderTracerBullets and CustomizableWeaponry.onPhysicalBulletHit) then
                    return false
                end
                installCodPhysBulletCallback()
                CustomizableWeaponry._codOrigOnPhysicalBulletHit = CustomizableWeaponry._codOrigOnPhysicalBulletHit or CustomizableWeaponry.onPhysicalBulletHit
                CustomizableWeaponry._codOrigRenderTracerBullets = CustomizableWeaponry._codOrigRenderTracerBullets or CustomizableWeaponry.renderTracerBullets

                local origHit = CustomizableWeaponry._codOrigOnPhysicalBulletHit
                function CustomizableWeaponry:onPhysicalBulletHit(bullet, trace, oldPosition, oldDirection)
                    if bullet and not bullet.isShrapnel and trace and oldPosition then
                        local kind = codResolveWeaponKind(bullet.weapon, bullet.weaponEntity)
                        if kind > 0 then
                            if bullet.clumpSpread and bullet.clumpSpread > 0 then
                                kind = (kind == 2 or kind == 4) and 4 or 3
                            end
                            local sx, sy, sz = oldPosition.x, oldPosition.y, oldPosition.z
                            local hitPos = trace.HitPos or bullet.position or oldPosition
                            local sVec = Vector(sx, sy, sz)
                            local eVec = Vector(hitPos.x, hitPos.y, hitPos.z)
                            if bullet.tracerOffset then
                                codTracerBlend(bullet, sVec)
                                codTracerBlend(bullet, eVec)
                            end
                            local diff = eVec - sVec
                            local len = diff:Length()
                            if len > 2 and #codArrivalBolts < 192 then
                                local dir = diff / len
                                local maxSeg = (kind == 2) and 340 or ((kind == 4) and 195 or ((kind == 3) and 165 or 265))
                                local speed = math.max(bullet.velocity or 42000, 28000)
                                codArrivalBolts[#codArrivalBolts + 1] = {
                                    sx = sVec.x, sy = sVec.y, sz = sVec.z,
                                    dx = dir.x, dy = dir.y, dz = dir.z,
                                    len = len,
                                    segLen = math.min(len, maxSeg),
                                    kind = kind,
                                    t0 = UnPredictedCurTime(),
                                    life = math.Clamp(len / speed, 0.022, 0.048)
                                }
                            end
                            if (kind == 2 or kind == 4) and trace.Hit and not trace.HitSky then
                                spawnCodEnergyImpact(hitPos, trace.HitNormal)
                            end
                        end
                    end
                    return origHit(self, bullet, trace, oldPosition, oldDirection)
                end

                local origRender = CustomizableWeaponry._codOrigRenderTracerBullets
                local tickDt = engine.TickInterval()
                local codSavedFlags = {}
                function CustomizableWeaponry:renderTracerBullets()
                    local now = UnPredictedCurTime()
                    renderCodArrivalBolts(now)

                    local buffer = self.physicalBulletBuffer
                    if not buffer or next(buffer) == nil then return end

                    local viewer = self.spectate and self.spectate.getViewedPlayer and self.spectate.getViewedPlayer() or LocalPlayer()
                    local realTime = RealTime()
                    local hasNonIw7 = false
                    local savedCount = 0

                    for ply, data in pairs(buffer) do
                        if IsValid(ply) then
                            for i = 1, #data do
                                local bullet = data[i]
                                local kind = (not bullet.isShrapnel) and codResolveWeaponKind(bullet.weapon, bullet.weaponEntity) or 0
                                if kind > 0 then
                                    savedCount = savedCount + 1
                                    local entry = codSavedFlags[savedCount]
                                    if not entry then
                                        entry = {}
                                        codSavedFlags[savedCount] = entry
                                    end
                                    entry.b = bullet
                                    entry.tr = bullet.isTracer
                                    entry.sh = bullet.isShrapnel
                                    entry.kind = (bullet.clumpSpread and bullet.clumpSpread > 0) and ((kind == 2 or kind == 4) and 4 or 3) or kind
                                    bullet.isTracer = false
                                    bullet.isShrapnel = true
                                else
                                    hasNonIw7 = true
                                end
                            end
                        end
                    end

                    if hasNonIw7 then
                        origRender(self)
                    end

                    for idx = 1, savedCount do
                        local entry = codSavedFlags[idx]
                        local bullet = entry.b
                        local kind = entry.kind
                        bullet.isTracer = entry.tr
                        bullet.isShrapnel = entry.sh
                        entry.b = nil

                        if kind == 2 or kind == 4 or bullet.isTracer or bullet.player == viewer then
                            local pos = bullet.position
                            local norm = bullet.direction
                            local prev = bullet.previousPosition
                            if prev then
                                local frac = math.Clamp((realTime - (bullet.lastStepTime or realTime)) / tickDt, 0, 1)
                                scratchHead.x = prev.x + (pos.x - prev.x) * frac
                                scratchHead.y = prev.y + (pos.y - prev.y) * frac
                                scratchHead.z = prev.z + (pos.z - prev.z) * frac
                            else
                                scratchHead.x, scratchHead.y, scratchHead.z = pos.x, pos.y, pos.z
                            end

                            local initPos = bullet.initialShotPosition or scratchHead
                            local travelled = scratchHead:Distance(initPos)
                            if travelled > 1.5 then
                                local maxLen = (kind == 2) and 340 or ((kind == 4) and 195 or ((kind == 3) and 165 or 265))
                                local segLen = math.min(travelled, maxLen)
                                scratchTail.x = scratchHead.x - norm.x * segLen
                                scratchTail.y = scratchHead.y - norm.y * segLen
                                scratchTail.z = scratchHead.z - norm.z * segLen
                                if bullet.tracerOffset then
                                    codTracerBlend(bullet, scratchHead)
                                    codTracerBlend(bullet, scratchTail)
                                end
                                drawCodBoltSegment(scratchTail, scratchHead, kind, 1)
                                emitCodInFlightWake(scratchHead, norm, kind, bullet, now)
                            end
                        end
                    end
                end
                return true
            end

            installCodCw25PhysBullets()
            hook.Add("Initialize", "CodIW7PhysBulletsInit", installCodCw25PhysBullets)
            hook.Add("InitPostEntity", "CodIW7PhysBulletsPostInit", installCodCw25PhysBullets)
            hook.Add("PostDrawOpaqueRenderables", "CodIW7ArrivalBoltsFallback", function(depth, sky, sky3d)
                if depth or sky or sky3d then return end
                if CustomizableWeaponry and not CustomizableWeaponry._codOrigRenderTracerBullets then
                    installCodCw25PhysBullets()
                end
                if not (CustomizableWeaponry and CustomizableWeaponry.physicalBulletsEnabled) and #codArrivalBolts > 0 then
                    renderCodArrivalBolts(UnPredictedCurTime())
                end
            end)

            local function resolveTracerStart(data)
                local pos = data:GetStart()
                local ent = data:GetEntity()
                local att = data:GetAttachment()
                if not IsValid(ent) then return pos end
                if ent:IsWeapon() then
                    local owner = ent:GetOwner()
                    if owner == LocalPlayer() and not owner:ShouldDrawLocalPlayer() and IsValid(ent.CW_VM) then
                        local mId = ent.CW_VM:LookupAttachment("muzzle")
                        local m = (mId and mId > 0) and ent.CW_VM:GetAttachment(mId) or (att and att > 0 and ent.CW_VM:GetAttachment(att))
                        if m and m.Pos then return m.Pos end
                    elseif IsValid(ent.WMEnt) then
                        local mId = ent.WMEnt:LookupAttachment("muzzle")
                        local m = mId and mId > 0 and ent.WMEnt:GetAttachment(mId)
                        if m and m.Pos then return m.Pos end
                    end
                    local wm = att and att > 0 and ent:GetAttachment(att)
                    if wm and wm.Pos then return wm.Pos end
                end
                return pos
            end

            -- Fallback Hitscan Effects (used only when cw_physical_bullets is set to 0).
            do
                local EFFECT = {}
                function EFFECT:Init(data)
                    self.StartPos = resolveTracerStart(data)
                    self.EndPos = data:GetOrigin()
                    local diff = self.EndPos - self.StartPos
                    self.Length = diff:Length()
                    if self.Length < 1 then self.DieTime = 0 return end
                    self.Dir = diff / self.Length
                    self.Speed = 62000
                    self.SegLen = math.Clamp(self.Length * 0.68, 220, 620)
                    self.Life = math.Clamp(self.Length / self.Speed, 0.022, 0.06)
                    self.StartTime = UnPredictedCurTime()
                    self.DieTime = self.StartTime + self.Life
                    self:SetRenderBoundsWS(self.StartPos, self.EndPos)
                end
                function EFFECT:Think()
                    return (self.DieTime or 0) > UnPredictedCurTime()
                end
                function EFFECT:Render()
                    if not self.Dir then return end
                    local frac = math.Clamp((UnPredictedCurTime() - self.StartTime) / self.Life, 0, 1)
                    local startLead = math.min(self.Length, 320)
                    local headDist = Lerp(frac, startLead, self.Length)
                    local tailDist = math.max(0, headDist - self.SegLen)
                    local p0 = self.StartPos + self.Dir * tailDist
                    local p1 = self.StartPos + self.Dir * headDist
                    drawCodBoltSegment(p0, p1, 2, 1 - frac * 0.45)
                end
                effects.Register(EFFECT, "cod_iw7_energy_tracer")
            end

            do
                local EFFECT = {}
                function EFFECT:Init(data)
                    self.StartPos = resolveTracerStart(data)
                    self.EndPos = data:GetOrigin()
                    local diff = self.EndPos - self.StartPos
                    self.Length = diff:Length()
                    if self.Length < 1 then self.DieTime = 0 return end
                    self.Dir = diff / self.Length
                    self.Speed = 56000
                    self.SegLen = math.Clamp(self.Length * 0.58, 180, 480)
                    self.Life = math.Clamp(self.Length / self.Speed, 0.018, 0.052)
                    self.StartTime = UnPredictedCurTime()
                    self.DieTime = self.StartTime + self.Life
                    self:SetRenderBoundsWS(self.StartPos, self.EndPos)
                end
                function EFFECT:Think()
                    return (self.DieTime or 0) > UnPredictedCurTime()
                end
                function EFFECT:Render()
                    if not self.Dir then return end
                    local frac = math.Clamp((UnPredictedCurTime() - self.StartTime) / self.Life, 0, 1)
                    local startLead = math.min(self.Length, 280)
                    local headDist = Lerp(frac, startLead, self.Length)
                    local tailDist = math.max(0, headDist - self.SegLen)
                    local p0 = self.StartPos + self.Dir * tailDist
                    local p1 = self.StartPos + self.Dir * headDist
                    drawCodBoltSegment(p0, p1, 1, 1 - frac * 0.45)
                end
                effects.Register(EFFECT, "cod_iw7_ballistic_tracer")
            end
        end

        hook.Add("EntityFireBullets", "CodIW7EnergyShots", function(ent, data)
            local physWep = CustomizableWeaponry and CustomizableWeaponry.physicalBulletWeapon
            local isPhysImpact = (physWep ~= nil) or (data.BULLET_STRUCT ~= nil) or (data.Tracer == 0 and (data.Distance or 9999) <= 32)
            local wep = physWep or data.wep
            if not wep and IsValid(ent) and ent.GetActiveWeapon then
                wep = ent:GetActiveWeapon()
            end
            if not wep or (IsEntity(wep) and not IsValid(wep)) then return end
            local cls = IsEntity(wep) and wep:GetClass() or (istable(wep) and wep.ClassName) or ""
            local kind = codResolveWeaponKind(cls, wep)
            if kind == 0 then return end
            if IsEntity(wep) then
                wep.CodLastShot = CurTime()
            end
            local isEnergy = (kind == 2 or kind == 4)
            if isPhysImpact then
                -- Physical bullet impact step at the surface: suppress post-impact muzzle tracer!
                data.Tracer = 0
                data.TracerName = nil
                if isEnergy then
                    local callback = data.Callback
                    data.Callback = function(attacker, tr, dmg)
                        if IsFirstTimePredicted() and tr.Hit and not tr.HitSky then
                            local fx = EffectData()
                            fx:SetOrigin(tr.HitPos + tr.HitNormal)
                            fx:SetNormal(tr.HitNormal)
                            util.Effect("AR2Impact", fx)
                        end
                        dmg:SetDamageType(bit.bor(dmg:GetDamageType(), DMG_ENERGYBEAM))
                        if callback then return callback(attacker, tr, dmg) end
                    end
                end
                return true
            end
            if isEnergy then
                data.Tracer = 1
                data.TracerName = "cod_iw7_energy_tracer"
                local callback = data.Callback
                data.Callback = function(attacker, tr, dmg)
                    if IsFirstTimePredicted() and tr.Hit and not tr.HitSky then
                        local fx = EffectData()
                        fx:SetOrigin(tr.HitPos + tr.HitNormal)
                        fx:SetNormal(tr.HitNormal)
                        util.Effect("AR2Impact", fx)
                    end
                    dmg:SetDamageType(bit.bor(dmg:GetDamageType(), DMG_ENERGYBEAM))
                    if callback then return callback(attacker, tr, dmg) end
                end
                return true
            else
                data.Tracer = (data.Num and data.Num > 1) and 2 or 1
                data.TracerName = "cod_iw7_ballistic_tracer"
                return true
            end
        end)

        -- High Caliber: IW7 head_mult 1.35.
        local function codHeadScale(target, hitgroup, dmg)
            if hitgroup ~= HITGROUP_HEAD then return end
            local attacker = dmg:GetAttacker()
            local wep = IsValid(attacker) and attacker.GetActiveWeapon and attacker:GetActiveWeapon()
            if IsValid(wep) and wep.CodHeadMult then dmg:ScaleDamage(wep.CodHeadMult) end
        end
        hook.Add("ScalePlayerDamage", "CodIW7HighCal", codHeadScale)
        hook.Add("ScaleNPCDamage", "CodIW7HighCal", codHeadScale)

        -- Energy weapon auto-recharge (IW7 energy weapons slowly recharge from reserve after 1.5 s pause; Fusion Mag 3x faster).
        if SERVER then
            hook.Add("Think", "CodIW7FusionMag", function()
                local now = CurTime()
                for _, ply in ipairs(player.GetAll()) do
                    local wep = ply:GetActiveWeapon()
                    if not IsValid(wep) then continue end
                    local rate = wep.CodFusionMag and 0.15 or wep.CodAutoRecharge
                    if rate and now - (wep.CodLastShot or 0) > 1.5
                        and now >= (wep._codNextRecharge or 0)
                        and not (wep.isReloading and wep:isReloading()) then
                        local clip, max = wep:Clip1(), wep.Primary.ClipSize or 0
                        local ammo = wep:GetPrimaryAmmoType()
                        if clip < max and ply:GetAmmoCount(ammo) > 0 then
                            wep:SetClip1(clip + 1)
                            ply:RemoveAmmo(1, ammo)
                            wep._codNextRecharge = now + rate
                        end
                    end
                end
            end)
        end

        -- Shared projectile entity for IW7 launchers (Spartan SA3 rocket, P-LAW plasma bolt, Howitzer 40mm, Venom-X bio pod).
        do
            local ENT = {}
            ENT.Type = "anim"
            ENT.Base = "base_anim"
            ENT.PrintName = "IW7 Launcher Projectile"
            ENT.Spawnable = false

            if SERVER then
                function ENT:Initialize()
                    local kind = self.ProjKind or "rocket"
                    if kind == "rocket" then
                        self:SetModel("models/weapons/w_missile_closed.mdl")
                    elseif kind == "plasma" then
                        self:SetModel("models/Combine_Helicopter/helicopter_bomb01.mdl")
                        self:SetModelScale(0.2, 0)
                        self:SetRenderMode(RENDERMODE_TRANSADD)
                        self:SetColor(Color(90, 220, 255, 255))
                    else
                        self:SetModel("models/Items/AR2_Grenade.mdl")
                        if kind == "bio" then
                            self:SetColor(Color(110, 255, 80, 255))
                        end
                    end

                    self:PhysicsInitSphere(3, "metal")
                    self:SetMoveType(MOVETYPE_VPHYSICS)
                    self:SetSolid(SOLID_VPHYSICS)
                    self:SetCollisionGroup(COLLISION_GROUP_PROJECTILE)

                    local phys = self:GetPhysicsObject()
                    if IsValid(phys) then
                        phys:Wake()
                        phys:SetMass(2)
                        phys:EnableDrag(false)
                        phys:EnableGravity(kind == "grenade" or kind == "bio")
                    end

                    if kind == "plasma" then
                        util.SpriteTrail(self, 0, Color(80, 210, 255, 220), true, 12, 0, 0.3, 0.08, "trails/laser")
                    elseif kind == "bio" then
                        util.SpriteTrail(self, 0, Color(110, 255, 70, 220), true, 10, 0, 0.35, 0.08, "trails/plasma")
                    else
                        util.SpriteTrail(self, 0, Color(200, 200, 200, 170), false, 8, 22, 0.45, 0.06, "trails/smoke")
                    end

                    self.DieTime = CurTime() + 8
                end

                function ENT:StopLaunchAudio()
                    if self._audioStopped then return end
                    self._audioStopped = true
                    local lw = self.LaunchWeapon
                    if IsValid(lw) then
                        if self.LaunchSound and self.LaunchSound ~= "" then lw:StopSound(self.LaunchSound) end
                        if lw.FireSound and lw.FireSound ~= "" then lw:StopSound(lw.FireSound) end
                        if lw.FireSoundSuppressed and lw.FireSoundSuppressed ~= "" then lw:StopSound(lw.FireSoundSuppressed) end
                        lw:StopSound("iw7_lockon.fire")
                        lw:StopSound("iw7_lockon.fire_ads")
                    end
                end

                function ENT:OnRemove()
                    self:StopLaunchAudio()
                end

                function ENT:Detonate(hitPos, hitNormal)
                    if self._detonated then return end
                    self._detonated = true
                    self:StopLaunchAudio()

                    local pos = hitPos or self:GetPos()
                    local norm = hitNormal or Vector(0, 0, 1)
                    local attacker = IsValid(self.Attacker) and self.Attacker or self
                    local dmg = self.BlastDamage or 190
                    local radius = self.BlastRadius or 230
                    local kind = self.ProjKind or "rocket"

                    local fx = EffectData()
                    fx:SetOrigin(pos)
                    fx:SetNormal(norm)
                    fx:SetScale(1)
                    if kind == "plasma" then
                        util.Effect("cball_explode", fx, true, true)
                        util.Effect("HelicopterMegaBomb", fx, true, true)
                    elseif kind == "bio" then
                        util.Effect("AntlionGib", fx, true, true)
                    end
                    util.Effect("Explosion", fx, true, true)

                    local dmgInfo = DamageInfo()
                    dmgInfo:SetAttacker(attacker)
                    dmgInfo:SetInflictor(IsValid(self.Inflictor) and self.Inflictor or self)
                    dmgInfo:SetDamage(dmg)
                    local dtype = DMG_BLAST
                    if kind == "plasma" then dtype = bit.bor(DMG_BLAST, DMG_ENERGYBEAM)
                    elseif kind == "bio" then dtype = bit.bor(DMG_BLAST, DMG_ACID) end
                    dmgInfo:SetDamageType(dtype)
                    util.BlastDamageInfo(dmgInfo, pos, radius)
                    util.ScreenShake(pos, 8, 120, 0.55, radius * 2.5)
                    self:Remove()
                end

                function ENT:PhysicsCollide(data)
                    if self._detonated then return end
                    local hit = data.HitEntity
                    local hitActor = IsValid(hit) and (hit:IsPlayer() or hit:IsNPC() or hit:IsNextBot())
                    if self.ProjKind == "bio" and not hitActor and not self._fuseArmed then
                        self._fuseArmed = true
                        self.FuseTime = CurTime() + 0.45
                        self:EmitSound("Weapon_SMG1.Special1", 75, 130)
                        return
                    end
                    self._pendingPos = data.HitPos
                    self._pendingNorm = -data.HitNormal
                    self.FuseTime = 0
                end

                function ENT:Think()
                    if self._detonated then return end
                    local now = CurTime()
                    if self.FuseTime and now >= self.FuseTime then
                        self:Detonate(self._pendingPos, self._pendingNorm)
                        return
                    end
                    if self.DieTime and now >= self.DieTime then
                        self:Detonate()
                        return
                    end
                    if (self.ProjKind == "rocket" or self.ProjKind == "plasma") and self.LaunchVel then
                        local phys = self:GetPhysicsObject()
                        if IsValid(phys) then phys:SetVelocity(self.LaunchVel) end
                    end
                    self:NextThink(now)
                    return true
                end
            end

            scripted_ents.Register(ENT, "cw_cod_iw7_proj")
        end

        if CLIENT then
            local codSpareMagBones = {
                "j_mag2", "j_mag2__left", "j_mag2__right",
                "magazine1_jnt", "magazine1_jnt__left", "magazine1_jnt__right",
                "j_magfront2", "j_magrear2", "j_mag_front2", "j_mag_rear2",
                "j_mag_front2__left", "j_mag_rear2__right", "j_mag_front2__right", "j_mag_rear2__left",
                "j_mag_left2", "j_mag_right2",
                "j_bullets_packed_2", "j_bullet_stack_secondary", "j_round2",
                "j_b_loader", "j_b_loader_top"
            }
            local codUnitVec = Vector(1, 1, 1)

            local function codGetBoneMap(vm)
                local mdl = vm:GetModel() or ""
                if vm._codBoneMapMdl == mdl and vm._codBoneMap then
                    return vm._codBoneMap
                end
                local map = {
                    spare = {}, fhrAmmo = {}, beltRounds = {}, m2187Shells = {},
                    magBullets = {}, magBulletsSec = {}, magBulletsLeft = {}, magBulletsRight = {}, chainedBelt = {}
                }
                map.sightFront = vm:LookupBone("tag_sight_on2")
                map.rocket = vm:LookupBone("j_rocket")
                map.mag1 = vm:LookupBone("j_mag1")
                map.mag2 = vm:LookupBone("j_mag2")
                for _, name in ipairs(codSpareMagBones) do
                    local id = vm:LookupBone(name)
                    if id then
                        map.spare[#map.spare + 1] = { id = id, name = name }
                    end
                end
                map.ammoLoose = vm:LookupBone("j_ammo_loose")
                map.bulletLoose = vm:LookupBone("j_bullet_loose")
                map.grenadeLoose = vm:LookupBone("j_grenade_loose")
                local lr = vm:LookupBone("j_loose_round")
                if lr then
                    -- On lockon, m1, m1c, and mag, j_mag1 is parented to j_loose_round; only hide j_loose_round when it is a leaf loose bullet.
                    local hasImportantChild = false
                    for b = 0, (vm:GetBoneCount() or 0) - 1 do
                        if b ~= lr and vm:GetBoneParent(b) == lr then
                            local cn = tostring(vm:GetBoneName(b) or "")
                            if cn ~= "j_ammo_loose" and cn ~= "j_bullet_loose" and cn ~= "j_grenade_loose" and cn ~= "j_bullet1" and cn ~= "j_bullet1_spent" and cn ~= "j_shell" then
                                hasImportantChild = true
                                break
                            end
                        end
                    end
                    if not hasImportantChild then
                        map.looseRoundLeaf = lr
                    end
                end
                for i = 1, 5 do
                    map.fhrAmmo[i] = vm:LookupBone("j_ammo" .. i)
                    map.m2187Shells[i] = vm:LookupBone("j_mag_shell_" .. i)
                end
                map.fhrSpringBase = vm:LookupBone("j_mag_spring_base")
                map.fhrSpringEnd = vm:LookupBone("j_mag_spring_end")
                map.pistolMagSpring = vm:LookupBone("j_pistol_mag_spring")
                for i = 1, 30 do
                    local suffix = string.format("%02d", i)
                    local bMain = vm:LookupBone("j_b_" .. suffix)
                    if bMain then map.magBullets[#map.magBullets + 1] = bMain else break end
                end
                if #map.magBullets >= 2 and vm:GetBoneParent(map.magBullets[2]) == map.magBullets[1] then
                    map.chainedBelt = map.magBullets
                    map.magBullets = {}
                end
                for i = 1, 30 do
                    local bSec = vm:LookupBone(string.format("j_b_s_%02d", i))
                    if bSec then map.magBulletsSec[#map.magBulletsSec + 1] = bSec else break end
                end
                for i = 1, 15 do
                    local bL = vm:LookupBone(string.format("j_b_left_%02d", i))
                    local bR = vm:LookupBone(string.format("j_b_right_%02d", i))
                    if bL then map.magBulletsLeft[#map.magBulletsLeft + 1] = bL end
                    if bR then map.magBulletsRight[#map.magBulletsRight + 1] = bR end
                end
                for i = 1, 7 do
                    map.beltRounds[i] = vm:LookupBone("j_round" .. i)
                end
                map.looseRound2 = vm:LookupBone("j_loose_round2")
                map.bullet1 = vm:LookupBone("j_bullet1")
                map.bullet1Spent = vm:LookupBone("j_bullet1_spent")
                map.bulletsPacked = vm:LookupBone("j_bullets_packed")
                map.kbsBullet = vm:LookupBone("j_bullet")
                map.longshotAmmo = vm:LookupBone("j_ammo")
                map.shell = vm:LookupBone("j_shell")
                map.m1Clip = vm:LookupBone("j_clip")
                map.m1Round = map.m1Clip and vm:LookupBone("j_round") or nil
                vm._codBoneMapMdl = mdl
                vm._codBoneMap = map
                return map
            end

            local function setBoneVis(vm, boneId, vis)
                if boneId then
                    vm:ManipulateBoneScale(boneId, vis and codUnitVec or vector_origin)
                end
            end

            function CodIW7UpdateViewModelBones(wep, vm)
                if not IsValid(wep) or not IsValid(vm) then return end
                local map = codGetBoneMap(vm)

                if map.sightFront then
                    local hideSight = not wep.CodAkimbo and wep.codHasSightAttachment and wep:codHasSightAttachment()
                    setBoneVis(vm, map.sightFront, not hideSight)
                end

                -- Hide stray epic-variant micro-rocket mesh on Mauler receiver.
                if map.rocket then
                    setBoneVis(vm, map.rocket, false)
                end

                local cls = tostring(wep:GetClass() or "")
                local seq = string.lower(tostring(vm:GetSequenceName(vm:GetSequence()) or wep.Sequence or ""))
                local isGlReload = string.find(seq, "gl_reload", 1, true) ~= nil
                local isRechamber = string.find(seq, "rechamber", 1, true) ~= nil
                local isFireLast = string.find(seq, "fire_last", 1, true) ~= nil
                local isReload = (not isGlReload) and (
                    string.find(seq, "reload", 1, true) ~= nil
                    or string.find(seq, "insert", 1, true) ~= nil
                    or (cls == "cw_iw7_ba50cal" and isRechamber)
                )

                -- Howitzer (iw7_nrg) swaps j_mag1 (stowed reload grenade) and j_mag2 (active breech grenade).
                if cls == "cw_iw7_nrg" then
                    setBoneVis(vm, map.mag1, isReload)
                    setBoneVis(vm, map.mag2, true)
                else
                    for i = 1, #map.spare do
                        setBoneVis(vm, map.spare[i].id, isReload)
                    end
                end

                setBoneVis(vm, map.ammoLoose, isReload)
                setBoneVis(vm, map.bulletLoose, isReload)
                setBoneVis(vm, map.grenadeLoose, isGlReload)
                setBoneVis(vm, map.looseRoundLeaf, isReload or isRechamber)

                local clip = wep:Clip1() or 0
                local maxClip = math.max((wep.Primary and wep.Primary.ClipSize) or clip, 1)
                local cycle = vm:GetCycle() or 0
                local displayClip = (isReload and not wep.ShotgunReload and cycle >= 0.32) and maxClip or clip

                -- FHR-40 smoked top magazine: 5 individual front feed rounds (j_ammo1..5) + 25-round top brass strip (j_mag_spring_base / j_mag_spring_end).
                if map.fhrAmmo[5] then
                    setBoneVis(vm, map.fhrAmmo[1], displayClip >= 5)
                    setBoneVis(vm, map.fhrAmmo[2], displayClip >= 4)
                    setBoneVis(vm, map.fhrAmmo[3], displayClip >= 3)
                    setBoneVis(vm, map.fhrAmmo[4], displayClip >= 2)
                    setBoneVis(vm, map.fhrAmmo[5], displayClip >= 1)
                    if map.fhrSpringBase then
                        if displayClip <= 5 then
                            vm:ManipulateBoneScale(map.fhrSpringBase, vector_origin)
                            if map.fhrSpringEnd then
                                vm:ManipulateBonePosition(map.fhrSpringEnd, vector_origin)
                                vm:ManipulateBoneScale(map.fhrSpringEnd, vector_origin)
                            end
                        else
                            local springFrac = math.Clamp((displayClip - 5) / math.max(maxClip - 5, 1), 0.06, 1)
                            local scVec = Vector(springFrac, 1, 1)
                            vm:ManipulateBoneScale(map.fhrSpringBase, scVec)
                            if map.fhrSpringEnd then
                                vm:ManipulateBonePosition(map.fhrSpringEnd, Vector((1 - springFrac) * 7.519, 0, 0))
                                vm:ManipulateBoneScale(map.fhrSpringEnd, scVec)
                            end
                        end
                    end
                end

                -- Translucent dual magazines: Karma-45 (j_b_01..25 + j_b_s_01..25; 01 = bottom, 25 = top feed lips).
                local nMain, nSec = #map.magBullets, #map.magBulletsSec
                if nMain > 0 and nSec > 0 then
                    local tot = nMain + nSec
                    local shown = (displayClip <= 0) and 0 or ((displayClip >= maxClip) and tot or math.Clamp(math.ceil(displayClip / maxClip * tot), 1, tot))
                    local showMain = math.ceil(shown * 0.5)
                    local showSec = math.floor(shown * 0.5)
                    for i = 1, nMain do
                        setBoneVis(vm, map.magBullets[i], i > (nMain - showMain))
                    end
                    for i = 1, nSec do
                        setBoneVis(vm, map.magBulletsSec[i], i > (nSec - showSec))
                    end
                elseif nMain > 0 then
                    -- Single translucent magazine / drum: UDM (j_b_01..20 + follower spring) & Reaver (j_b_01..16).
                    local shown = (displayClip <= 0) and 0 or ((displayClip >= maxClip) and nMain or math.Clamp(math.ceil(displayClip / maxClip * nMain), 1, nMain))
                    for i = 1, nMain do
                        setBoneVis(vm, map.magBullets[i], i > (nMain - shown))
                    end
                    if map.pistolMagSpring then
                        vm:ManipulateBonePosition(map.pistolMagSpring, Vector(0, 0, (nMain - shown) * 0.315))
                    end
                end

                -- VPR (iw7_crdb) dual translucent magazines (j_b_left_01..09 + j_b_right_01..09; 01 = outer bottom, 09 = inner feed lip).
                local nLeft, nRight = #map.magBulletsLeft, #map.magBulletsRight
                if nLeft > 0 and nRight > 0 then
                    local tot = nLeft + nRight
                    local shown = (displayClip <= 0) and 0 or ((displayClip >= maxClip) and tot or math.Clamp(math.ceil(displayClip / maxClip * tot), 1, tot))
                    local showL = math.ceil(shown * 0.5)
                    local showR = math.floor(shown * 0.5)
                    for i = 1, nLeft do
                        setBoneVis(vm, map.magBulletsLeft[i], i > (nLeft - showL))
                    end
                    for i = 1, nRight do
                        setBoneVis(vm, map.magBulletsRight[i], i > (nRight - showR))
                    end
                end

                -- Auger (iw7_minilmg) chained external ammo belt (j_b_01 root -> j_b_11 leaf; hide leaf-to-root as final rounds deplete).
                local nChain = #map.chainedBelt
                if nChain > 0 then
                    for i = 1, nChain do
                        setBoneVis(vm, map.chainedBelt[i], displayClip >= i)
                    end
                end

                -- Titan (iw7_lmg03) & R.A.W. (iw7_sdflmg) 7-round visible ammo feed belt (j_round1 at box -> j_round7 at feed tray).
                if map.beltRounds[7] then
                    for i = 1, 7 do
                        setBoneVis(vm, map.beltRounds[i], displayClip >= (8 - i))
                    end
                end

                -- M.2187 (iw7_mod2187) 5 magazine shells + chambered breech shell.
                if map.m2187Shells[1] then
                    for i = 1, 5 do
                        setBoneVis(vm, map.m2187Shells[i], displayClip >= (i + 1))
                    end
                    setBoneVis(vm, map.looseRound2, displayClip >= 1 or isRechamber or isReload)
                end

                -- Trek-50 (iw7_ba50cal) live .50 BMG cartridge & spent casing.
                if map.bullet1 or map.bullet1Spent then
                    setBoneVis(vm, map.bullet1Spent, isReload or isRechamber)
                    setBoneVis(vm, map.bullet1, displayClip >= 1 or isReload or isRechamber)
                end

                -- Sniper / shotgun / M1 visible chamber & clip cartridges.
                if map.bulletsPacked then
                    setBoneVis(vm, map.bulletsPacked, displayClip >= 1)
                end
                if map.kbsBullet then
                    setBoneVis(vm, map.kbsBullet, displayClip >= 1 or isReload)
                end
                if map.longshotAmmo then
                    setBoneVis(vm, map.longshotAmmo, displayClip >= 1 or isReload)
                    setBoneVis(vm, map.shell, isRechamber or isReload)
                elseif map.shell then
                    if wep.ShotgunReload or cls == "cw_iw7_spasc" or cls == "cw_iw7_spas" then
                        setBoneVis(vm, map.shell, isReload)
                    else
                        setBoneVis(vm, map.shell, displayClip >= 1 or isReload or isRechamber)
                    end
                end
                if map.m1Round then
                    setBoneVis(vm, map.m1Round, displayClip >= 1)
                end
                if cls == "cw_iw7_m1" and map.m1Clip then
                    setBoneVis(vm, map.m1Clip, clip > 0 or isReload or isFireLast)
                end
            end
        end

        if SERVER then
            function CodIW7SpawnProjectile(wep, kind, blastDmg, blastRadius, cone)
                if not IsValid(wep) then return end
                local owner = wep:GetOwner()
                if not IsValid(owner) then return end

                local eyePos = owner:GetShootPos()
                local aimAng = owner:EyeAngles()
                local spread = math.Clamp(cone or 0, 0, 0.12)
                if spread > 0 then
                    aimAng:RotateAroundAxis(aimAng:Right(), math.Rand(-spread, spread) * 25)
                    aimAng:RotateAroundAxis(aimAng:Up(), math.Rand(-spread, spread) * 25)
                end
                local dir = aimAng:Forward()
                local desiredPos = eyePos + dir * 20 + aimAng:Right() * 4 - aimAng:Up() * 3
                local tr = util.TraceLine({start = eyePos, endpos = desiredPos, filter = owner, mask = MASK_SOLID})
                local spawnPos = tr.Hit and (eyePos + dir * 4) or desiredPos

                local proj = ents.Create("cw_cod_iw7_proj")
                if not IsValid(proj) then return end
                proj.ProjKind = kind or "rocket"
                proj.Attacker = owner
                proj.Inflictor = wep
                proj.LaunchWeapon = wep
                proj.LaunchSound = (wep.dt and wep.dt.Suppressed) and wep.FireSoundSuppressed or wep.FireSound
                proj.BlastDamage = blastDmg or 190
                proj.BlastRadius = blastRadius or 230
                proj:SetPos(spawnPos)
                proj:SetAngles(dir:Angle())
                proj:SetOwner(owner)
                proj:Spawn()
                proj:Activate()

                local speed = kind == "plasma" and 3200 or (kind == "rocket" and 2650 or (kind == "bio" and 1850 or 2050))
                proj.LaunchVel = dir * speed
                local phys = proj:GetPhysicsObject()
                if IsValid(phys) then
                    phys:SetVelocity(proj.LaunchVel)
                end
            end
        end
        """;

    private static string SharedLua(Cw25Weapon weapon, string className, int? defaultMag,
        List<(string Header, List<string> Atts, string? Exclusions)> slots, string attachmentModels, string posDeps,
        IReadOnlyList<string>? extraAmmoAtts = null, IReadOnlyList<string>? codPerkAtts = null)
    {
        var ammo = AmmoType(weapon);
        var weapClass = weapon.CodStats?.WeapClass ?? "";
        var isIw7 = weapon.CodStats?.Name.StartsWith("iw7_", StringComparison.OrdinalIgnoreCase) == true
            || weapon.Name.StartsWith("iw7_", StringComparison.OrdinalIgnoreCase);
        var isLauncher = weapClass is "rocketlauncher" or "grenade" || weapon.Name.Contains("_la_", StringComparison.OrdinalIgnoreCase);
        var isRocketLauncher = weapClass == "rocketlauncher" || weapon.Name.Contains("_la_", StringComparison.OrdinalIgnoreCase);
        var isGrenadeLauncher = weapClass == "grenade";
        var isPlasmaLauncher = isLauncher && weapon.Name.Contains("chargeshot", StringComparison.OrdinalIgnoreCase);
        var isBioLauncher = isLauncher && weapon.Name.Contains("venomx", StringComparison.OrdinalIgnoreCase);
        var launcherKind = isPlasmaLauncher ? "plasma" : isBioLauncher ? "bio" : weapClass == "grenade" ? "grenade" : "rocket";
        var blastRadius = launcherKind switch { "rocket" => 250, "plasma" => 235, "bio" => 220, _ => 225 };
        var isLongshotHybrid = weapon.CodStats?.Name.StartsWith("iw7_longshot", StringComparison.OrdinalIgnoreCase) == true
            || weapon.Name.Equals("iw7_longshot", StringComparison.OrdinalIgnoreCase);
        var isShotgun = !isLauncher && !isLongshotHybrid && (ammo == "12 Gauge" || weapClass == "spread" || weapon.Name.Contains("_sh_", StringComparison.OrdinalIgnoreCase));
        var isPistol = !isLauncher && (weapClass == "pistol" || weapon.Name.Contains("_pi_", StringComparison.OrdinalIgnoreCase) || weapon.Name.Contains("pistol", StringComparison.OrdinalIgnoreCase));
        var isSniper = !isLauncher && (isLongshotHybrid || weapClass == "sniper" || weapon.Name.Contains("_sn_", StringComparison.OrdinalIgnoreCase));
        var isSmg = !isLauncher && (weapClass == "smg" || weapon.Name.Contains("_sm_", StringComparison.OrdinalIgnoreCase) || weapon.Name.Contains("rvn", StringComparison.OrdinalIgnoreCase));
        var isEnergy = IsEnergy(weapon);
        var rawPrintName = weapon.PrintName.Length > 0 ? weapon.PrintName
            : weapon.CodStats?.DisplayName is { Length: > 0 } dn && !dn.StartsWith("WEAPON_", StringComparison.OrdinalIgnoreCase) ? dn
            : weapon.Name;
        var printName = MwBaseLua.LuaString(rawPrintName);
        var category = MwBaseLua.LuaString(weapon.Category.Length > 0 ? weapon.Category : "CW 2.5 - Generated");
        var subCategory = MwBaseLua.LuaString(SubCategory(weapon));

        var clipSize = defaultMag ?? (weapon.CodStats?.ClipSize is > 0 and var cs ? cs : (isLauncher ? 1 : isShotgun ? 8 : isSniper ? 5 : isPistol ? 15 : 30));
        var singleShotUsesRechamberReload = !isLauncher && clipSize == 1
            && !weapon.Sequences.ContainsKey("reload")
            && weapon.Sequences.ContainsKey("rechamber");
        var rechamberBase = (!isLauncher && !singleShotUsesRechamberReload)
            ? ResolveSeq(weapon.Sequences, "rechamber", "rechamber_common")
            : null;
        var rpm = weapon.CodStats?.Rpm is > 0 ? weapon.CodStats.Rpm : (isLauncher ? 60 : isShotgun ? 85 : isSniper ? 55 : isPistol ? 400 : 750);
        var fireDelay = 60f / rpm;
        if (isPlasmaLauncher) fireDelay = MathF.Max(fireDelay, 0.85f);
        if (rechamberBase is not null && weapon.Sequences.TryGetValue(rechamberBase, out var rechamInfo) && rechamInfo.Frames > 0)
            fireDelay = MathF.Max(fireDelay, (5f + rechamInfo.Frames * 0.78f) / Fps);
        var dmgArr = weapon.CodStats?.Damage;
        var rawDamage = dmgArr is { Length: > 1 } && dmgArr[0] == 100 && dmgArr[1] is > 0 and <= 50 && !isSniper && !isLauncher
            ? dmgArr[1] + 4
            : (dmgArr?.FirstOrDefault(d => d > 0) is > 0 and var d0 ? d0 : (isShotgun ? 14 : isSniper ? 75 : 30));
        var damage = isLongshotHybrid ? 110
            : isLauncher && rawDamage <= 35
                ? launcherKind switch { "rocket" => 230, "plasma" => 195, "bio" => 170, _ => 185 }
                : rawDamage;
        var hipSpread = weapon.CodStats is { HipSpreadMax: > 0 } h ? Math.Clamp(h.HipSpreadMax * 0.006f, 0.015f, 0.12f) : (isPistol ? 0.032f : 0.045f);
        var aimSpread = isLongshotHybrid ? 0.001f
            : isShotgun ? 0.014f
            : weapon.CodStats is { AdsSpread: > 0 and var adsSp } ? Math.Clamp(adsSp, 0.001f, 0.03f) : (isSniper ? 0.001f : 0.004f);
        var recoil = weapon.CodStats is { RecoilVertical: > 0 } rv ? Math.Clamp(rv.RecoilVertical * 0.02f, 0.4f, 3.5f) : (isSniper ? 2.2f : 1.05f);
        var shots = isShotgun ? (weapon.CodStats?.ShotCount is > 1 and var sc ? sc : 8) : 1;
        var clumpSpreadLine = isShotgun ? $"\nSWEP.ClumpSpread = {Num(rechamberBase is not null ? 0.045f : 0.055f)}" : "";
        var penMod = PenModOf(weapon.CodStats, weapon.CodStats?.PenetrateMult is > 0 and var pm ? pm : 1f);
        var rangeInches = !isLauncher && weapon.CodStats?.RangeM.FirstOrDefault(r => r > 0) is > 0 and var r0 ? r0 * 39.37f : (float?)null;
        var dMin = weapon.CodStats?.Damage.LastOrDefault(d => d > 0) ?? 0;
        var fallOff = !isLauncher && dMin > 0 && dMin < damage ? Math.Clamp(1f - (float)dMin / damage, 0.1f, 0.7f) : (float?)null;

        var wpnKey = (weapon.CodStats?.Name ?? weapon.Name).ToLowerInvariant();
        var isRevolver = wpnKey.Contains("iw7_mag", StringComparison.Ordinal) || wpnKey.Contains("revolver", StringComparison.Ordinal);
        var isSingleShotBreech = clipSize <= 1 && !isLauncher;
        var isEnBloc = wpnKey.Contains("iw7_m1", StringComparison.Ordinal);
        var isLmg = weapClass == "mg" || wpnKey.Contains("lmg", StringComparison.Ordinal) || wpnKey.Contains("mauler", StringComparison.Ordinal);
        var hasShotgunLoopReload = isShotgun && weapon.Sequences.ContainsKey("reload_start");
        var isTubeOrLeverShotgun = hasShotgunLoopReload || wpnKey.Contains("mod2187", StringComparison.Ordinal);
        var chamberable = !isLauncher && !isEnergy && !isRevolver && !isSingleShotBreech && !isEnBloc && !isLmg && !isTubeOrLeverShotgun && clipSize > 2;
        var noShells = isEnergy || isLauncher || isRevolver || isSingleShotBreech;
        var shellKind = isShotgun ? "shotshell" : (isPistol || isSmg) ? "smallshell" : "mainshell";
        var shellDelay = (!noShells && rechamberBase is not null) ? 0.48f : 0f;
        var shellConfigLines = noShells
            ? "\nSWEP.NoShells = true"
            : $"\nSWEP.Shell = \"{shellKind}\"" + (shellDelay > 0f ? $"\nSWEP.ShellDelay = {Num(shellDelay)}" : "");

        var (muzzleVel, bulletDrag) = isLauncher ? (0, 0f)
            : isEnergy ? (isSniper ? (1480, 0.000005f) : isShotgun ? (960, 0.000018f) : (isSmg || isPistol) ? (1180, 0.000008f) : (1320, 0.000006f))
            : wpnKey.Contains("gauss", StringComparison.Ordinal) ? (1520, 0.000006f)
            : (isSniper && !isEnBloc) ? (960, 0.000022f)
            : isEnBloc ? (865, 0.000028f)
            : isShotgun ? (420, 0.00014f)
            : (wpnKey.Contains("ar57", StringComparison.Ordinal) || wpnKey.Contains("fhr", StringComparison.Ordinal)) ? (715, 0.000048f)
            : isSmg ? (465, 0.000072f)
            : isPistol ? ((isRevolver || wpnKey.Contains("udm", StringComparison.Ordinal)) ? (455, 0.000078f) : (415, 0.000085f))
            : isLmg ? (880, 0.000035f)
            : (915, 0.000034f);
        var ballisticsLines = isLauncher
            ? ""
            : $"\nSWEP.MuzzleVelocity = {muzzleVel}\nSWEP.MuzzleVelocityConverted = {Num(muzzleVel * 39.37f)}\nSWEP.BulletDrag = {bulletDrag.ToString("0.######", CultureInfo.InvariantCulture)}";

        var isStaticReloadLauncher = isLauncher
            && (!weapon.Sequences.TryGetValue("reload", out var lRelSeq) || lRelSeq.Frames <= 2)
            && weapon.Sequences.ContainsKey("holster") && weapon.Sequences.ContainsKey("draw");
        var reloadKey = isStaticReloadLauncher ? "holster"
            : singleShotUsesRechamberReload
                ? "rechamber"
                : (ResolveSeq(weapon.Sequences, "reload", "reload_legendary") ?? "reload");
        var reloadEmptyKey = isStaticReloadLauncher ? "holster"
            : singleShotUsesRechamberReload
                ? "rechamber"
                : (ResolveSeq(weapon.Sequences, "reload_empty", "reload_empty_legendary") ?? "reload_empty");
        var (reloadTime, reloadHalt) = isStaticReloadLauncher
            ? (1.15f, 2.45f)
            : ReloadTimings(weapon.Sequences, reloadKey, 1.65f, 2.1f);
        var (reloadEmptyTime, reloadEmptyHalt) = isStaticReloadLauncher
            ? (1.15f, 2.45f)
            : ReloadTimings(weapon.Sequences, reloadEmptyKey, reloadTime, reloadHalt);
        var deployTime = weapon.Sequences.TryGetValue("draw", out var drawSeq) && drawSeq.Frames > 0 ? drawSeq.Frames / Fps : 0.6f;
        var shotgunReloadBlock = "";
        if (hasShotgunLoopReload && weapon.Sequences.TryGetValue("reload_start", out var rsSeq))
        {
            var startT = rsSeq.Frames > 0 ? rsSeq.Frames / Fps : 0.45f;
            var insertSeqName = ResolveSeq(weapon.Sequences, "insert", "reload_loop");
            var insertT = insertSeqName is not null && weapon.Sequences.TryGetValue(insertSeqName, out var insSeq) && insSeq.Frames > 0 ? insSeq.Frames / Fps : 0.55f;
            var endT = weapon.Sequences.TryGetValue("reload_end", out var endSeq) && endSeq.Frames > 0 ? endSeq.Frames / Fps : 0.6f;
            shotgunReloadBlock = $"\nSWEP.ShotgunReload = true\nSWEP.ReloadStartTime = {Num(startT)}\nSWEP.InsertShellTime = {Num(insertT)}\nSWEP.ReloadFinishWait = {Num(endT)}";
        }

        // CW 2.5 lacks TPIK; assign compact two-handed holdtypes ("smg" for SMGs/compact bullpups, "revolver" for two-handed pistols)
        // so the third-person off-hand sits near the weapon instead of floating out on an AR2 barrel or dangling one-handed.
        var holdNormal = isRocketLauncher ? "rpg" : (isBioLauncher || isSmg) ? "smg" : isGrenadeLauncher ? "shotgun" : isPistol ? "revolver" : isShotgun ? "shotgun" : "ar2";
        var holdRun = isPistol ? "normal" : "passive";
        var fireModes = isLauncher
            ? "{\"semi\"}"
            : rechamberBase is not null
                ? (isSniper ? "{\"bolt\"}" : isShotgun ? "{\"pump\"}" : "{\"semi\"}")
                : weapon.CodStats?.FireType switch
                {
                    "singleshot" => isSniper && rpm < 80 ? "{\"bolt\"}" : isShotgun && rpm < 100 ? "{\"pump\"}" : "{\"semi\"}",
                    "burst" => weapon.CodStats.BurstCount == 2 ? "{\"2burst\"}" : "{\"3burst\"}",
                    "fullauto" or "beam" => "{\"auto\", \"semi\"}",
                    _ => isShotgun ? "{\"pump\", \"semi\"}" : isSniper ? "{\"bolt\", \"semi\"}" : isPistol ? "{\"semi\"}" : "{\"auto\", \"semi\"}"
                };
        var automatic = isLauncher
            ? false
            : weapon.CodStats?.FireType is { Length: > 0 } ft
                ? ft is "fullauto" or "beam" or "burst"
                : !isShotgun && !isSniper && !isPistol;

        var anims = BuildAnimations(weapon.Sequences, isShotgun, singleShotUsesRechamberReload, isStaticReloadLauncher);
        var sounds = BuildSounds(weapon.Sequences, weapon.Sounds);
        var opticPosLines = BuildOpticPositions(weapon.OpticSights);
        var slotTable = BuildSlots(slots, isShotgun, extraAmmoAtts, codPerkAtts, iw7: isIw7);

        var wantsFactoryScope = isSniper
            || weapon.CodStats?.Name.StartsWith("iw7_vr", StringComparison.OrdinalIgnoreCase) == true
            || weapon.Name.Equals("iw7_vr", StringComparison.OrdinalIgnoreCase);
        var defaultSightAtt = wantsFactoryScope
            ? (weapon.PackParts ?? [])
                .Where(p => p.Category.Equals("sights", StringComparison.OrdinalIgnoreCase)
                    && weapon.Mounts?.Contains(p.Mount) == true
                    && p.Class.Contains("scope", StringComparison.OrdinalIgnoreCase))
                .Select(p => p.Class)
                .FirstOrDefault()
            : null;
        var defaultSightServerLua = defaultSightAtt is not null
            ? $$"""
                        if SERVER and not self._codDefaultOpticApplied then
                            local owner = self:GetOwner()
                            if IsValid(owner) then
                                self._codDefaultOpticApplied = true
                                if CustomizableWeaponry and CustomizableWeaponry.giveAttachment then
                                    CustomizableWeaponry:giveAttachment(owner, "{{defaultSightAtt}}", true)
                                end
                                if not self:codHasSightAttachment() and self.attachSpecificAttachment then
                                    self:attachSpecificAttachment("{{defaultSightAtt}}")
                                end
                            end
                        end
                """ + "\n"
            : "";

        string gripPoseBlock;
        var hasBakedGripAnims = weapon.Sequences.ContainsKey("idle_grip");
        const string CodSightCheckHelperLua = """
            function SWEP:codHasSightAttachment()
                if not self.ActiveAttachments then return false end
                local reg = CustomizableWeaponry and CustomizableWeaponry.registeredAttachmentsSKey
                for name, on in pairs(self.ActiveAttachments) do
                    if on and reg and reg[name] and reg[name].isSight then return true end
                end
                return false
            end
            """;
        const string ThinkViewModelBonesLua = """
                        if CodIW7UpdateViewModelBones then
                            CodIW7UpdateViewModelBones(self, vm)
                        end
            """;

        if (weapon.GripPoses is { Count: > 0 } && (hasBakedGripAnims || weapon.GripLayers is { Count: > 0 }))
        {
            var mapLines = string.Concat(weapon.GripPoses.OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => $"    [\"{p.Key.ToLowerInvariant()}\"] = \"{p.Value}\",\n"));
            var layerList = weapon.GripLayers is { Count: > 0 } ? string.Join(", ", weapon.GripLayers.Select(l => $"\"{l}\"")) : "";
            var drawBase = ResolveSeq(weapon.Sequences, "draw", "draw_first") ?? "draw";
            var drawGrip = weapon.Sequences.ContainsKey(drawBase + "_grip") ? drawBase + "_grip" : drawBase;
            var fireBase = ResolveSeq(weapon.Sequences, "fire", "fire_common", "fire_fire", "fire_ar") ?? "fire";
            var fireGrip = ResolveSeq(weapon.Sequences, "fire_grip", "fire_grip_common") ?? fireBase;
            var holsterGrip = weapon.Sequences.ContainsKey("holster_grip") ? "holster_grip" : "holster";
            var relBase = reloadKey;
            var relEmptyBase = reloadEmptyKey;
            var relGrip = weapon.Sequences.ContainsKey("reload_grip") ? "reload_grip" : relBase;
            var relEmptyGrip = weapon.Sequences.ContainsKey("reload_empty_grip") ? "reload_empty_grip" : relEmptyBase;
            var relFastBase = singleShotUsesRechamberReload
                ? (ResolveSeq(weapon.Sequences, "rechamber_fast") ?? relBase)
                : (ResolveSeq(weapon.Sequences, "reload_fast", "reload_fast_legendary") ?? relBase);
            var relFastGrip = weapon.Sequences.ContainsKey("reload_fast_grip") ? "reload_fast_grip" : relGrip;
            var relEmptyFastBase = singleShotUsesRechamberReload
                ? relFastBase
                : (ResolveSeq(weapon.Sequences, "reload_empty_fast", "reload_empty_fast_legendary") ?? relEmptyBase);
            var relEmptyFastGrip = weapon.Sequences.ContainsKey("reload_empty_fast_grip") ? "reload_empty_fast_grip" : relEmptyGrip;
            var rechamGrip = rechamberBase is not null
                ? (ResolveSeq(weapon.Sequences, "rechamber_grip_common", "rechamber_grip", rechamberBase + "_grip") ?? rechamberBase)
                : null;
            var rechamGripLine = rechamGrip is not null && rechamberBase is not null
                ? $"\n        self.Animations.rechamber = hasGrip and \"{rechamGrip}\" or \"{rechamberBase}\""
                : "";
            var shotgunGripLines = hasShotgunLoopReload
                ? (weapon.Sequences.ContainsKey("reload_start_grip") ? "\n        self.Animations.reload_start = hasGrip and \"reload_start_grip\" or \"reload_start\"" : "")
                  + (weapon.Sequences.ContainsKey("reload_loop_grip") ? "\n        self.Animations.insert = hasGrip and \"reload_loop_grip\" or \"reload_loop\"" : "")
                  + (weapon.Sequences.ContainsKey("reload_end_grip") ? "\n        self.Animations.reload_end = hasGrip and \"reload_end_grip\" or (fast and \"reload_end_fast\" or \"reload_end\")" : "")
                : "";

            gripPoseBlock = hasBakedGripAnims
                ? $$"""

                    {{CodSightCheckHelperLua}}

                    local codGripPoses = {
                    {{mapLines}}}

                    function SWEP:updateCodAnimations()
                        if self.CodAkimbo then return end
                        local hasGrip = false
                        if self.ActiveAttachments then
                            for attName, _ in pairs(codGripPoses) do
                                if self.ActiveAttachments[attName] then
                                    hasGrip = true
                                    break
                                end
                            end
                        end
                        local fast = self._codFastReload == true
                        self.Animations.idle = hasGrip and "idle_grip" or "idle"
                        self.Animations.fire = hasGrip and "{{fireGrip}}" or "{{fireBase}}"
                        self.Animations.draw = hasGrip and "{{drawGrip}}" or "{{drawBase}}"
                        self.Animations.holster = hasGrip and "{{holsterGrip}}" or "holster"{{rechamGripLine}}{{shotgunGripLines}}
                        if fast then
                            self.Animations.reload = hasGrip and "{{relFastGrip}}" or "{{relFastBase}}"
                            self.Animations.reload_empty = hasGrip and "{{relEmptyFastGrip}}" or "{{relEmptyFastBase}}"
                        else
                            self.Animations.reload = hasGrip and "{{relGrip}}" or "{{relBase}}"
                            self.Animations.reload_empty = hasGrip and "{{relEmptyGrip}}" or "{{relEmptyBase}}"
                        end
                        if CLIENT and self._codLastHasGrip ~= hasGrip then
                            local vm = self.CW_VM
                            if IsValid(vm) then
                                local reloading = (self.isReloading and self:isReloading()) or self.ReloadDelay ~= nil
                                local st = self.dt and self.dt.State
                                if not reloading and st ~= CW_HOLSTER_START and st ~= CW_HOLSTER_END then
                                    local cur = tostring(vm:GetSequenceName(vm:GetSequence()) or "")
                                    if cur == "idle" or cur == "idle_grip" or (vm:GetCycle() or 0) >= 0.98 or st == CW_CUSTOMIZE then
                                        self._codLastHasGrip = hasGrip
                                        self:playAnim("idle", 1, 0)
                                        vm:InvalidateBoneCache()
                                        vm:SetupBones()
                                    end
                                end
                            end
                        end
                    end

                    function SWEP:IndividualThink()
                    {{defaultSightServerLua}}    self:updateCodAnimations()
                        if not CLIENT then return end
                        local vm = self.CW_VM
                        if not IsValid(vm) then return end

                    {{ThinkViewModelBonesLua}}
                    end
                    """
                : $$"""

                    {{CodSightCheckHelperLua}}

                    local codGripPoses = {
                    {{mapLines}}}
                    local codGripLayers = { {{layerList}} }

                    function SWEP:IndividualThink()
                    {{defaultSightServerLua}}    if not CLIENT then return end
                        local vm = self.CW_VM
                        if not IsValid(vm) then return end

                        if not self.CodAkimbo then
                            local activeLayer
                            if self.ActiveAttachments then
                                for attName, layer in pairs(codGripPoses) do
                                    if self.ActiveAttachments[attName] then
                                        activeLayer = layer
                                        break
                                    end
                                end
                            end

                            for _, layer in ipairs(codGripLayers) do
                                vm:SetPoseParameter(layer, layer == activeLayer and 1 or 0)
                            end
                            if self._codLastGripLayer ~= activeLayer then
                                self._codLastGripLayer = activeLayer
                                vm:InvalidateBoneCache()
                                vm:SetupBones()
                            end
                        end

                    {{ThinkViewModelBonesLua}}
                    end
                    """;
        }
        else
        {
            gripPoseBlock = $$"""

                {{CodSightCheckHelperLua}}

                function SWEP:IndividualThink()
                {{defaultSightServerLua}}    if not CLIENT then return end
                    local vm = self.CW_VM
                    if not IsValid(vm) then return end

                {{ThinkViewModelBonesLua}}
                end
                """;
        }

        var sightBgLine = weapon.SightBodygroupIndex is { } bgIdx
            ? $"SWEP.SightBGs = {{main = {bgIdx}, regular = 0, none = 1}}\n"
            : "";

        var wmCenter = weapon.WmCenter ?? new Vector3(10, 0, -2);
        var wmPos = weapon.WmOffset?.Pos ?? Vector3.Zero;
        var wmAng = weapon.WmOffset?.Ang ?? new Vector3(0, 0, 180);
        var ironPos = weapon.Sight?.Pos ?? Vector3.Zero;
        var ironAng = weapon.Sight?.Ang ?? Vector3.Zero;
        var m203Pos = weapon.M203Sight?.Pos ?? ironPos;
        var m203Ang = weapon.M203Sight?.Ang ?? ironAng;
        var m203PosLines = weapon.IntegratedM203
            ? $"    SWEP.M203Pos = Vector({Num(m203Pos.X)}, {Num(m203Pos.Y)}, {Num(m203Pos.Z)})\n    SWEP.M203Ang = Vector({Num(m203Ang.X)}, {Num(m203Ang.Y)}, {Num(m203Ang.Z)})\n"
            : "";
        var integratedM203Block = weapon.IntegratedM203 ? BuildIntegratedM203Lua(MwBaseLua.Identifier(weapon.Name), weapon.Sequences, weapon.Sounds) : "";
        var akimboBlock = weapon.Akimbo is { } akSpec ? BuildAkimboLua(weapon, akSpec) : "";
        var reserveGive = Math.Max(clipSize, weapon.CodStats?.MaxAmmo is > 0 and var ma ? ma : clipSize * 2);
        var launcherBlock = isLauncher ? BuildLauncherLua(launcherKind, blastRadius, reserveGive, isStaticReloadLauncher) : "";
        var hybridBulletLine = isLongshotHybrid
            ? "    if not (self.dt and self.dt.State == CW_AIMING) then damage = 28; clumpSpread = 0.048; bullets = 6 else curCone = 0.001; clumpSpread = 0; bullets = 1 end\n"
            : "";
        var rechamDelay = isShotgun ? 0.26f : 0.15f;
        var rechamDur = rechamberBase is not null && weapon.Sequences.TryGetValue(rechamberBase, out var rcSeq) && rcSeq.Frames > 0 ? rcSeq.Frames / Fps : 0.8f;
        var rechamRate = isShotgun ? MathF.Round(Math.Clamp(rechamDur / MathF.Max(fireDelay - rechamDelay + 0.18f, 0.45f), 1f, 1.55f), 2) : 1f;
        var shotgunFinishFixLua = hasShotgunLoopReload
            ? """

                function SWEP:finishReload()
                    self.dt.State = CW_IDLE
                    self.ReloadDelay = nil
                    local wait = self.ReloadFinishWait or 0.9
                    self:SetNextPrimaryFire(CurTime() + wait * 0.65)
                    self:SetNextSecondaryFire(CurTime() + wait * 0.65)
                    self.GlobalDelay = CurTime() + wait * 0.65
                    if CLIENT then
                        self:playAnim("reload_end", 1.15, self.WasEmpty and 0 or 0.32)
                    else
                        self:sendWeaponAnim("reload_end", 1.15, self.WasEmpty and 0 or 0.32)
                    end
                end
                """
            : "";
        var rechamberBlock = (rechamberBase is not null && !isLauncher
            ? $$"""

                function SWEP:FireBullet(damage, curCone, clumpSpread, bullets)
                {{hybridBulletLine}}    if self.BaseClass and self.BaseClass.FireBullet then
                        self.BaseClass.FireBullet(self, damage, curCone, clumpSpread, bullets)
                    end
                    if self.CodAkimbo or self:Clip1() <= 1 then return end
                    local token = (self._codRechamToken or 0) + 1
                    self._codRechamToken = token
                    timer.Simple({{Num(rechamDelay)}}, function()
                        if not IsValid(self) or self._codRechamToken ~= token or self.CodAkimbo then return end
                        if (self.isReloading and self:isReloading()) or self.ReloadDelay ~= nil then return end
                        local st = self.dt and self.dt.State
                        if st == CW_HOLSTER_START or st == CW_CUSTOMIZE then return end
                        if CLIENT then
                            self:playAnim("rechamber", {{Num(rechamRate)}}, 0)
                        else
                            self:sendWeaponAnim("rechamber", {{Num(rechamRate)}}, 0)
                        end
                        if CLIENT and self.Sounds and self.setCurSoundTable then
                            local key = (self.Animations and self.Animations.rechamber) or "{{rechamberBase}}"
                            local snd = self.Sounds[key] or self.Sounds["{{rechamberBase}}"]
                            if snd then self:setCurSoundTable(snd, {{Num(rechamRate)}}, 0) end
                        end
                    end)
                end
                """
            : "") + shotgunFinishFixLua;
        var useEnergyMuzzle = isEnergy || isPlasmaLauncher;

        var particleInit = weapon.ParticlePcf is { Length: > 0 } pcf
            ? $"\ngame.AddParticles(\"{pcf}\")\nPrecacheParticleSystem(\"{CodParticleGenerator.MuzzleUnsuppressed}\")\nPrecacheParticleSystem(\"{CodParticleGenerator.MuzzleSuppressed}\")\n"
                + (useEnergyMuzzle ? $"PrecacheParticleSystem(\"{CodParticleGenerator.MuzzleEnergy}\")\nPrecacheParticleSystem(\"{CodParticleGenerator.MuzzleEnergySuppressed}\")\n" : "")
            : "";
        var muzzleUnsupp = weapon.ParticlePcf is { Length: > 0 } ? (useEnergyMuzzle ? CodParticleGenerator.MuzzleEnergy : CodParticleGenerator.MuzzleUnsuppressed) : "muzzleflash_6";
        var muzzleSupp = weapon.ParticlePcf is { Length: > 0 } ? (useEnergyMuzzle ? CodParticleGenerator.MuzzleEnergySuppressed : CodParticleGenerator.MuzzleSuppressed) : "muzzleflash_suppressed";
        var selectIconLines = weapon.SelectIcon is { Length: > 0 } selIcon
            ? $"\n    SWEP.SelectIcon = surface.GetTextureID(\"{selIcon}\")\n    killicon.Add(\"{className}\", \"{selIcon}\", Color(255, 80, 0, 150))"
            : "";

        return $$$"""
            AddCSLuaFile()
            AddCSLuaFile("sh_sounds.lua")
            include("sh_sounds.lua")
            {{{particleInit}}}
            -- Generated by Alchemy Stars from CAST assets (CW 2.5).

            if CLIENT then
                SWEP.DrawCrosshair = false
                SWEP.PrintName = "{{{printName}}}"
                SWEP.CSMuzzleFlashes = true
                SWEP.ViewModelMovementScale = 1.15
                SWEP.UseHands = {{{(weapon.IncludeHands ? "false" : "true")}}}{{{selectIconLines}}}

                SWEP.MuzzleEffect = "{{{muzzleUnsupp}}}"
                SWEP.MuzzleEffectSupp = "{{{muzzleSupp}}}"
                SWEP.MuzzleAttachmentName = "muzzle"
                SWEP.PosBasedMuz = false
                SWEP.SnapToGrip = true
                SWEP.ShellScale = 0.7
                SWEP.ShellOffsetMul = 1
                SWEP.ShellPosOffset = {x = -2, y = 0, z = -3}

                function SWEP:CreateMuzzle()
                    local owner = self:GetOwner()
                    if IsValid(owner) and owner:ShouldDrawLocalPlayer() then return end
                    if self.dt and self.dt.Suppressed and self.MuzzleEffectSupp and not self.NoSilMuz and self.ActiveAttachments and self.AttachmentModelsVM then
                        for attName, active in pairs(self.ActiveAttachments) do
                            if active then
                                local data = self.AttachmentModelsVM[attName]
                                local ent = data and data.ent
                                local attData = CustomizableWeaponry.registeredAttachmentsSKey and CustomizableWeaponry.registeredAttachmentsSKey[attName]
                                if attData and attData.isSuppressor and IsValid(ent) then
                                    local muzId = ent:LookupAttachment("muzzle")
                                    if muzId and muzId > 0 then
                                        ent:StopParticles()
                                        if IsValid(self.CW_VM) then self.CW_VM:StopParticles() end
                                        ParticleEffectAttach(self.MuzzleEffectSupp, PATTACH_POINT_FOLLOW, ent, muzId)
                                        return
                                    end
                                end
                            end
                        end
                    end
                    if self.BaseClass and self.BaseClass.CreateMuzzle then
                        return self.BaseClass.CreateMuzzle(self)
                    end
                end

                SWEP.DrawTraditionalWorldModel = false
                SWEP.WM = "{{{weapon.WorldModel}}}"
                SWEP.WMUseVMAttachments = true
                SWEP.WMScale = 1
                SWEP.WMPos = Vector({{{Num(wmPos.X)}}}, {{{Num(wmPos.Y)}}}, {{{Num(wmPos.Z)}}})
                SWEP.WMAng = Vector({{{Num(wmAng.X)}}}, {{{Num(wmAng.Y)}}}, {{{Num(wmAng.Z)}}})
                SWEP.WMCenter = Vector({{{Num(wmCenter.X)}}}, {{{Num(wmCenter.Y)}}}, {{{Num(wmCenter.Z)}}})

                SWEP.IronsightPos = Vector({{{Num(ironPos.X)}}}, {{{Num(ironPos.Y)}}}, {{{Num(ironPos.Z)}}})
                SWEP.IronsightAng = Vector({{{Num(ironAng.X)}}}, {{{Num(ironAng.Y)}}}, {{{Num(ironAng.Z)}}})
            {{{m203PosLines}}}{{{opticPosLines}}}
                SWEP.SprintPos = Vector(1.786, 0, -1)
                SWEP.SprintAng = Vector(-10.778, 27.573, 0)

                SWEP.CustomizePos = Vector(7.711, -0.482, -2)
                SWEP.CustomizeAng = Vector(16.364, 40.741, 15.277)

                SWEP.AlternativePos = Vector(-0.32, 0, -0.64)
                SWEP.AlternativeAng = Vector(0, 0, 0)

                SWEP.AttachmentModelsVM = {
            {{{attachmentModels}}}    }

                SWEP.AttachmentPosDependency = {
            {{{posDeps}}}    }
            {{{((weapon.RailLaserBodygroupIndex is not null && (weapon.HasLaserTop || weapon.HasLaserSide)) ? "\n    SWEP.LaserPosAdjust = Vector(0, 0, 0)\n    SWEP.LaserAngAdjust = Angle(0, 0, 0)\n" : "")}}}end

            SWEP.LuaViewmodelRecoil = true
            {{{BuildBackupSights(weapon.BackupSights)}}}{{{sightBgLine}}}{{{slotTable}}}
            {{{anims}}}
            {{{sounds}}}
            SWEP.SpeedDec = {{{(isLauncher || isSniper ? 40 : isPistol ? 10 : 30)}}}

            SWEP.Slot = {{{(isLauncher ? 4 : isPistol ? 1 : 3)}}}
            SWEP.SlotPos = 0
            SWEP.NormalHoldType = "{{{holdNormal}}}"
            SWEP.RunHoldType = "{{{holdRun}}}"
            SWEP.FireModes = {{{fireModes}}}
            SWEP.Base = "cw_base"
            SWEP.Category = "{{{category}}}"
            SWEP.SubCategory = "{{{subCategory}}}"

            SWEP.Author = "Alchemy Stars"
            SWEP.Contact = ""
            SWEP.Purpose = ""
            SWEP.Instructions = ""

            SWEP.ViewModelFOV = 65
            SWEP.AimViewModelFOV = 48{{{((weapon.CodStats?.AdsZoomFov is > 0 and var zf) ? $"\nSWEP.IronsightFOVOffset = {Num(Math.Clamp(65f - zf, 5f, 25f))}" : "")}}}
            SWEP.ViewModelFlip = false
            SWEP.ViewModel = "{{{weapon.ViewModel}}}"
            SWEP.WorldModel = "{{{weapon.WorldModel}}}"
            SWEP.UseHands = {{{(weapon.IncludeHands ? "false" : "true")}}}

            SWEP.Spawnable = true
            SWEP.AdminSpawnable = true

            SWEP.Primary.ClipSize = {{{clipSize}}}
            SWEP.Primary.DefaultClip = {{{clipSize}}}
            SWEP.Primary.Automatic = {{{(automatic ? "true" : "false")}}}
            SWEP.Primary.Ammo = "{{{ammo}}}"

            SWEP.FireDelay = {{{Num(fireDelay)}}}
            SWEP.FireSound = "{{{weapon.Fire?.Fire ?? "Weapon_SMG1.Single"}}}"
            SWEP.FireSoundSuppressed = "{{{weapon.Fire?.Suppressed ?? weapon.Fire?.Fire ?? "Weapon_SMG1.Single"}}}"
            SWEP.Recoil = {{{Num(recoil)}}}

            SWEP.HipSpread = {{{Num(hipSpread)}}}
            SWEP.AimSpread = {{{Num(aimSpread)}}}
            SWEP.VelocitySensitivity = 1.6
            SWEP.MaxSpreadInc = 0.055
            SWEP.SpreadPerShot = 0.007
            SWEP.SpreadCooldown = 0.13{{{clumpSpreadLine}}}
            SWEP.Shots = {{{shots}}}
            SWEP.Damage = {{{damage}}}
            SWEP.CanPenetrate = {{{(isLauncher ? "false" : "true")}}}
            SWEP.Chamberable = {{{(chamberable ? "true" : "false")}}}
            SWEP.PenMod = {{{Num(penMod)}}}{{{ballisticsLines}}}{{{(isIw7 ? "\nSWEP.CodIW7 = true" : "")}}}{{{(isEnergy ? "\nSWEP.CodEnergy = true\nSWEP.CodAutoRecharge = 0.45\nSWEP.CanRicochet = true\nSWEP.RicochetMaxDot = 0.45\nSWEP.RicochetDamageMult = 0.85" : "")}}}{{{shellConfigLines}}}
            {{{BuildEffectiveRangeOverride(rangeInches, fallOff)}}}SWEP.DeployTime = {{{Num(deployTime)}}}

            SWEP.ReloadSpeed = 1
            SWEP.ReloadTime = {{{Num(reloadTime)}}}
            SWEP.ReloadTime_Empty = {{{Num(reloadEmptyTime)}}}
            SWEP.ReloadHalt = {{{Num(reloadHalt)}}}
            SWEP.ReloadHalt_Empty = {{{Num(reloadEmptyHalt)}}}
            SWEP.SnapToIdlePostReload = false{{{shotgunReloadBlock}}}
            {{{gripPoseBlock}}}{{{(weapon.IronReticle ? IronReticleLua : "")}}}{{{integratedM203Block}}}{{{akimboBlock}}}{{{launcherBlock}}}{{{rechamberBlock}}}
            """.Replace("\r\n", "\n");
    }

    private static string BuildLauncherLua(string kind, int blastRadius, int reserveGive, bool twoStageReload = false)
    {
        var stageReloadLua = twoStageReload
            ? """

                SWEP.Sounds["holster"] = SWEP.Sounds["holster"] or {
                    {time = 0.05, sound = "Viewmodel.Large"},
                    {time = 0.55, sound = "Viewmodel.Medium"},
                }
                SWEP.Sounds["draw"] = SWEP.Sounds["draw"] or {
                    {time = 0.1, sound = "Viewmodel.Large"},
                    {time = 0.75, sound = "Viewmodel.Medium"},
                }

                function SWEP:beginReload()
                    if self.BaseClass and self.BaseClass.beginReload then
                        self.BaseClass.beginReload(self)
                    end
                    local tok = (self._codStageRelTok or 0) + 1
                    self._codStageRelTok = tok
                    local spd = self.ReloadSpeed or 1
                    timer.Simple(0.95 / spd, function()
                        if not IsValid(self) or self._codStageRelTok ~= tok then return end
                        if self.ReloadDelay == nil then return end
                        if CLIENT then
                            self:playAnim("draw", spd, 0)
                            if self.Sounds and self.Sounds["draw"] and self.setCurSoundTable then
                                self:setCurSoundTable(self.Sounds["draw"], spd, 0)
                            end
                        else
                            self:sendWeaponAnim("draw", spd, 0)
                        end
                    end)
                end
                """
            : "";
        return $$"""

            SWEP.CodLauncherKind = "{{kind}}"
            SWEP.CodBlastRadius = {{blastRadius}}{{stageReloadLua}}

            function SWEP:Deploy()
                if SERVER and not self._codLauncherAmmoGiven then
                    local owner = self:GetOwner()
                    if IsValid(owner) then
                        self._codLauncherAmmoGiven = true
                        if owner:GetAmmoCount(self.Primary.Ammo) == 0 then
                            owner:GiveAmmo({{reserveGive}}, self.Primary.Ammo, true)
                        end
                    end
                end
                if self.BaseClass and self.BaseClass.Deploy then
                    return self.BaseClass.Deploy(self)
                end
                return true
            end

            function SWEP:FireBullet(damage, curCone)
                if SERVER and CodIW7SpawnProjectile then
                    CodIW7SpawnProjectile(self, self.CodLauncherKind, damage, self.CodBlastRadius, curCone)
                end
            end
            """;
    }

    private static string BuildAkimboLua(Cw25Weapon weapon, Cw25AkimboSpec akimbo)
    {
        var isShoot = akimbo.Mode == "shoot";
        var akVm = MwBaseLua.LuaString(akimbo.ViewModel);
        var origVm = MwBaseLua.LuaString(weapon.ViewModel);
        var akRelTime = Num(akimbo.ReloadTime);
        var akRelHalt = Num(akimbo.ReloadHalt);
        var modeSpecific = isShoot
            ? $$"""

                if CLIENT then
                    local function spawnAkimboFlash(wep, attName)
                        local owner = wep:GetOwner()
                        if IsValid(owner) and owner:ShouldDrawLocalPlayer() then return end
                        local vm = wep.CW_VM
                        if not IsValid(vm) then return end
                        local attId = vm:LookupAttachment(attName)
                        if attId and attId > 0 and wep.MuzzleEffect then
                            ParticleEffectAttach(wep.MuzzleEffect, PATTACH_POINT_FOLLOW, vm, attId)
                        end
                    end

                    SWEP.animCallbacks = SWEP.animCallbacks or {}
                    SWEP.animCallbacks["akimbo_fire_l"] = function(self)
                        spawnAkimboFlash(self, "muzzle_l")
                        if self.simulateRecoil then self:simulateRecoil() end
                    end
                    SWEP.animCallbacks["akimbo_fire_r"] = function(self)
                        spawnAkimboFlash(self, "muzzle_r")
                        if self.simulateRecoil then self:simulateRecoil() end
                    end
                    SWEP.animCallbacks["akimbo_fire_both"] = function(self)
                        spawnAkimboFlash(self, "muzzle_l")
                        spawnAkimboFlash(self, "muzzle_r")
                        if self.simulateRecoil then self:simulateRecoil() end
                    end
                end

                function SWEP:codAkimboShoot(side)
                    local CT = CurTime()
                    local owner = self:GetOwner()
                    if not IsValid(owner) then return end
                    if self.ReloadDelay or (self.isReloading and self:isReloading()) then return end
                    if CT < (self.GlobalDelay or 0) then return end
                    if self.dt and (self.dt.State == CW_CUSTOMIZE or self.dt.State == CW_SPRINT or self.dt.State == CW_HOLSTER_START or self.dt.State == CW_ACTION) then return end
                    if self.isNearWall and self:isNearWall() then return end

                    local delay = self.FireDelay or 0.085
                    if self:Clip1() <= 0 then
                        if self:filterPrediction() then
                            self:EmitSound("CW_EMPTY", 100, 100)
                        end
                        if side == "l" then self:SetNextPrimaryFire(CT + 0.25) else self:SetNextSecondaryFire(CT + 0.25) end
                        return
                    end

                    local otherTime = side == "l" and (self._codLastFireR or -10) or (self._codLastFireL or -10)
                    local animKey = (CT - otherTime) < 0.07 and "akimbo_fire_both" or ("akimbo_fire_" .. side)
                    if side == "l" then self._codLastFireL = CT else self._codLastFireR = CT end

                    if self:filterPrediction() then
                        self:EmitSound(self.FireSound, 105, 100)
                    end
                    self:sendWeaponAnim(animKey, 1, 0)

                    local spread = math.max(self.CurCone or self.HipSpread or 0.04, (self.HipSpread or 0.04) * 1.15)
                    local dmg = math.max(15, math.Round((self.Damage or 30) * 0.85))
                    self:FireBullet(dmg, spread, self.ClumpSpread or 0, self.Shots or 1)
                    if self.addFireSpread then self:addFireSpread(CT) end
                    if self.MakeRecoil then self:MakeRecoil() end

                    local clip = self:Clip1()
                    self:TakePrimaryAmmo(clip > 0 and math.min(1, clip) or 1)
                    self.CodLastShot = CT

                    if side == "l" then
                        self:SetNextPrimaryFire(CT + delay)
                    else
                        self:SetNextSecondaryFire(CT + delay)
                    end
                    if self.setReloadWait then self:setReloadWait(CT + delay) end
                end
                """
            : """

                function SWEP:codAkimboMelee(side)
                    local CT = CurTime()
                    local owner = self:GetOwner()
                    if not IsValid(owner) then return end
                    if CT < (self.GlobalDelay or 0) or CT < (self._codNextMeleeAny or 0) then return end
                    if self.dt and (self.dt.State == CW_CUSTOMIZE or self.dt.State == CW_SPRINT or self.dt.State == CW_HOLSTER_START or self.dt.State == CW_ACTION) then return end

                    self._codNextMeleeAny = CT + 0.26
                    if side == "l" then
                        self:SetNextPrimaryFire(CT + 0.44)
                    else
                        self:SetNextSecondaryFire(CT + 0.44)
                    end

                    self:sendWeaponAnim("akimbo_melee_" .. side, 1, 0)
                    if self:filterPrediction() then
                        self:EmitSound("Weapon_Crowbar.Single", 75, side == "l" and 108 or 96)
                    end

                    owner:LagCompensation(true)
                    local startPos = owner:GetShootPos()
                    local dir = owner:GetAimVector()
                    local tr = util.TraceHull({
                        start = startPos,
                        endpos = startPos + dir * 84,
                        mins = Vector(-10, -10, -10),
                        maxs = Vector(10, 10, 10),
                        filter = owner,
                        mask = MASK_SHOT_HULL
                    })
                    owner:LagCompensation(false)

                    if tr.Hit then
                        if IsFirstTimePredicted() then
                            local fx = EffectData()
                            fx:SetOrigin(tr.HitPos)
                            fx:SetNormal(tr.HitNormal)
                            util.Effect("StunstickImpact", fx)
                            util.Effect("AR2Impact", fx)
                        end
                        local isFlesh = IsValid(tr.Entity) and (tr.Entity:IsPlayer() or tr.Entity:IsNPC() or tr.Entity:IsNextBot())
                        if self:filterPrediction() then
                            self:EmitSound(isFlesh and "Weapon_StunStick.Melee_Hit" or "Weapon_StunStick.Melee_HitWorld", 85, 100)
                        end
                        if SERVER and IsValid(tr.Entity) then
                            local dmg = DamageInfo()
                            dmg:SetAttacker(owner)
                            dmg:SetInflictor(self)
                            dmg:SetDamage(85)
                            dmg:SetDamageType(bit.bor(DMG_SHOCK, DMG_CLUB))
                            dmg:SetDamageForce(dir * 12000)
                            dmg:SetDamagePosition(tr.HitPos)
                            tr.Entity:TakeDamageInfo(dmg)
                        end
                        if not (game.SinglePlayer() and CLIENT) then
                            owner:ViewPunch(Angle(2, side == "l" and 2.5 or -2.5, 0))
                        end
                    end
                end
                """;

        var enableModeLua = isShoot
            ? $$"""
                    self.Secondary.Automatic = true
                    self._codPreAkimboClip = self.Primary.ClipSize
                    local doubled = math.Round((self.Primary.ClipSize or 30) * 2)
                    self.Primary.ClipSize = doubled
                    self.Primary.ClipSize_Orig = doubled
                    self.ReloadTime = {{akRelTime}}
                    self.ReloadHalt = {{akRelHalt}}
                    self.ReloadTime_Empty = {{akRelTime}}
                    self.ReloadHalt_Empty = {{akRelHalt}}
                    self.Animations = {
                        idle = "akimbo_idle",
                        fire = "akimbo_fire_l",
                        akimbo_fire_l = "akimbo_fire_l",
                        akimbo_fire_r = "akimbo_fire_r",
                        akimbo_fire_both = "akimbo_fire_both",
                        reload = "akimbo_reload",
                        reload_empty = "akimbo_reload",
                        draw = "akimbo_draw",
                        holster = "akimbo_holster",
                    }
                    if SERVER then
                        local owner = self:GetOwner()
                        if IsValid(owner) then
                            local need = doubled - self:Clip1()
                            local avail = owner:GetAmmoCount(self.Primary.Ammo)
                            local take = math.min(math.max(0, need), avail)
                            if take > 0 then
                                owner:RemoveAmmo(take, self.Primary.Ammo)
                                self:SetClip1(self:Clip1() + take)
                            end
                        end
                    end
                """
            : """
                    self.Secondary.Automatic = true
                    self.Animations = {
                        idle = "akimbo_idle",
                        akimbo_melee_l = "akimbo_melee_l",
                        akimbo_melee_r = "akimbo_melee_r",
                        draw = "akimbo_draw",
                        holster = "akimbo_holster",
                    }
                """;

        var disableModeLua = isShoot
            ? """
                    self.Secondary.Automatic = false
                    if self._codPreAkimboClip then
                        self:unloadWeapon()
                        self.Primary.ClipSize = self._codPreAkimboClip
                        self.Primary.ClipSize_Orig = self._codPreAkimboClip
                        self._codPreAkimboClip = nil
                    end
                    if self._codOrigRelTime then self.ReloadTime = self._codOrigRelTime end
                    if self._codOrigRelHalt then self.ReloadHalt = self._codOrigRelHalt end
                    if self._codOrigRelEmptyTime then self.ReloadTime_Empty = self._codOrigRelEmptyTime end
                    if self._codOrigRelEmptyHalt then self.ReloadHalt_Empty = self._codOrigRelEmptyHalt end
                """
            : """
                    self.Secondary.Automatic = false
                """;

        var dispatchCall = isShoot ? "self:codAkimboShoot" : "self:codAkimboMelee";
        var reloadGuard = isShoot ? "" : "    if self.CodAkimbo then return end\n";

        return $$"""

            -- Dual-Wield Akimbo ({{akimbo.Mode}}): original IW7 split left/right viewmodels & animations.
            SWEP.CodAkimboVM = "{{akVm}}"
            SWEP.CodAkimboMode = "{{akimbo.Mode}}"

            function SWEP:setCodViewModel(mdl)
                self.ViewModel = mdl
                if CLIENT then
                    if IsValid(self.CW_VM) then
                        self.CW_VM:SetModel(mdl)
                        self.CW_VM:InvalidateBoneCache()
                        self.CW_VM:SetupBones()
                        self._lastSeqId = nil
                    elseif self.createCustomVM then
                        self:createCustomVM(mdl)
                    end
                    if self.AttachmentModelsVM and IsValid(self.CW_VM) then
                        for _, data in pairs(self.AttachmentModelsVM) do
                            if data.bone then
                                data._bone = self.CW_VM:LookupBone(data.bone)
                            end
                        end
                    end
                end
            end

            function SWEP:enableCodAkimbo()
                if self.CodAkimbo then return end
                self._codOrigVM = self._codOrigVM or "{{origVm}}"
                self._codOrigAnims = self._codOrigAnims or table.Copy(self.Animations)
                self._codOrigHoldType = self._codOrigHoldType or self.NormalHoldType
                self._codOrigRelTime = self._codOrigRelTime or self.ReloadTime
                self._codOrigRelHalt = self._codOrigRelHalt or self.ReloadHalt
                self._codOrigRelEmptyTime = self._codOrigRelEmptyTime or self.ReloadTime_Empty
                self._codOrigRelEmptyHalt = self._codOrigRelEmptyHalt or self.ReloadHalt_Empty

                if self.dt and self.dt.State == CW_AIMING then
                    self.dt.State = CW_IDLE
                end
                if CLIENT and self.AttachmentModelsVM and self.setAttachmentModelState then
                    for attName, _ in pairs(self.AttachmentModelsVM) do
                        self:setAttachmentModelState(attName, false)
                    end
                end
                self.CodAkimbo = true
                self:setCodViewModel(self.CodAkimboVM)
                self.NormalHoldType = "duel"
                self:SetHoldType("duel")
            {{enableModeLua}}
                self:sendWeaponAnim("draw", 1, 0)
            end

            function SWEP:disableCodAkimbo()
                if not self.CodAkimbo then return end
                self.CodAkimbo = false
                self:setCodViewModel(self._codOrigVM or "{{origVm}}")
                if self._codOrigAnims then
                    self.Animations = table.Copy(self._codOrigAnims)
                end
                self.NormalHoldType = self._codOrigHoldType or "ar2"
                self:SetHoldType(self.NormalHoldType)
            {{disableModeLua}}
                if self.updateCodAnimations then self:updateCodAnimations() end
                self:sendWeaponAnim("draw", 1, 0)
            end

            function SWEP:Deploy()
                local ret = self.BaseClass and self.BaseClass.Deploy and self.BaseClass.Deploy(self) or true
                if self.CodAkimbo then
                    self:setCodViewModel(self.CodAkimboVM)
                    self:SetHoldType("duel")
                    self:sendWeaponAnim("draw", 1, 0)
                end
                return ret
            end
            {{modeSpecific}}
            function SWEP:PrimaryAttack()
                if self.CodAkimbo then
                    {{dispatchCall}}("l")
                    return
                end
                if self.BaseClass and self.BaseClass.PrimaryAttack then
                    return self.BaseClass.PrimaryAttack(self)
                end
            end

            function SWEP:SecondaryAttack()
                if self.CodAkimbo then
                    {{dispatchCall}}("r")
                    return
                end
                if self.BaseClass and self.BaseClass.SecondaryAttack then
                    return self.BaseClass.SecondaryAttack(self)
                end
            end

            function SWEP:Reload()
            {{reloadGuard}}    if self.BaseClass and self.BaseClass.Reload then
                    return self.BaseClass.Reload(self)
                end
            end
            """;
    }

    private static string BuildIntegratedM203Lua(
        string weaponId,
        IReadOnlyDictionary<string, (int Frames, int? MagFrame, string Body)> sequences,
        IReadOnlyCollection<string>? resolved)
    {
        var ugblAttName = $"att_{weaponId}_ugbl";
        var (glSeat, glHalt) = ReloadTimings(sequences, "gl_reload", 1.8f, 2.5f);
        var glSoundEntries = new StringBuilder();
        if (sequences.TryGetValue("gl_reload", out var glRel))
        {
            var events = SoundEvent().Matches(glRel.Body)
                .Select(m => (Time: int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) / Fps, Sound: m.Groups[2].Value))
                .Where(e => resolved is null || resolved.Contains(e.Sound) || e.Sound.StartsWith("Viewmodel.", StringComparison.Ordinal))
                .ToArray();
            for (var i = 0; i < events.Length; i++)
                glSoundEntries.AppendLine($"    [{i + 1}] = {{time = {Num(events[i].Time)}, sound = \"{MwBaseLua.LuaString(events[i].Sound)}\"}},");
        }
        var m203SoundsBlock = glSoundEntries.Length > 0
            ? $"SWEP.M203ReloadSounds = {{\n{glSoundEntries}}}\n"
            : "";
        var glToggleSeq = sequences.ContainsKey("gl_togrenade") ? "gl_togrenade" : "gl_idle";
        var glFromSeq = sequences.ContainsKey("gl_fromgrenade") ? "gl_fromgrenade" : "idle";
        var glIdleSeq = sequences.ContainsKey("gl_idle") ? "gl_idle" : "idle";
        var glDrawSeq = sequences.ContainsKey("gl_draw") ? "gl_draw" : "draw";
        var glHolsterSeq = sequences.ContainsKey("gl_holster") ? "gl_holster" : "holster";
        return $$"""

            -- Integrated non-removable UGBL (OSA): permanently binds CW 2.5's native M203 mechanism
            -- (USE + RMB to toggle, RMB + LMB to fire 40MM, R to reload 40MM) using OSA's original gl_* animations.
            {{m203SoundsBlock}}
            function SWEP:ensureIntegratedM203()
                self.ActiveAttachments = self.ActiveAttachments or {}
                self.ActiveAttachments["md_m203"] = true
                self.ActiveAttachments["{{ugblAttName}}"] = true
                if self.Attachments then
                    for _, cat in pairs(self.Attachments) do
                        if cat.atts and cat.atts[1] == "{{ugblAttName}}" then cat.last = 1 end
                    end
                end
            end

            function SWEP:IndividualInitialize()
                self:ensureIntegratedM203()
                self.M203Chamber = true
            end

            function SWEP:Deploy()
                self:ensureIntegratedM203()
                if SERVER and not self._codOsaAmmoGiven then
                    local owner = self:GetOwner()
                    if IsValid(owner) then
                        self._codOsaAmmoGiven = true
                        if owner:GetAmmoCount("40MM") == 0 then
                            owner:GiveAmmo(2, "40MM", true)
                        end
                    end
                end
                if not (self.dt and self.dt.M203Active) then
                    self.Animations.idle = "idle"
                    self.Animations.draw = "draw"
                    self.Animations.holster = "holster"
                end
                if self.BaseClass and self.BaseClass.Deploy then
                    return self.BaseClass.Deploy(self)
                end
                return true
            end

            function SWEP:enableM203()
                self:ensureIntegratedM203()
                self.Animations.idle = "{{glIdleSeq}}"
                self.Animations.draw = "{{glDrawSeq}}"
                self.Animations.holster = "{{glHolsterSeq}}"
                if CLIENT then
                    self:sendWeaponAnim("{{glToggleSeq}}", 1, 0)
                end
            end

            function SWEP:disableM203(firstTimePrediction)
                self.Animations.idle = "idle"
                self.Animations.draw = "draw"
                self.Animations.holster = "holster"
                if CLIENT then
                    self:sendWeaponAnim("{{glFromSeq}}", 1, 0)
                    if firstTimePrediction then
                        self.M203Time = UnPredictedCurTime() + 0.35
                    end
                end
            end

            function SWEP:fireM203(firstTimePrediction)
                if self.BaseClass and self.BaseClass.fireM203 then
                    self.BaseClass.fireM203(self, firstTimePrediction)
                end
                self:sendWeaponAnim("gl_fire", 1, 0)
            end

            function SWEP:reloadM203()
                if SERVER then
                    if game.SinglePlayer() then
                        net.Start("CW20_RELOADM203")
                            net.WriteEntity(self)
                        net.Send(self:GetOwner())
                    end
                end
                if self:filterPrediction() and self.M203ReloadSounds then
                    self:setCurSoundTable(self.M203ReloadSounds, 1, 0)
                end
                if CLIENT then
                    self:sendWeaponAnim("gl_reload", 1, 0)
                    self._codGlReloadEnd = UnPredictedCurTime() + {{Num(glHalt)}}
                end
                self:setGlobalDelay({{Num(glHalt)}})
                CustomizableWeaponry.actionSequence.new(self, {{Num(glSeat)}}, nil, function()
                    if SERVER then
                        self:GetOwner():RemoveAmmo(1, "40MM")
                    end
                    self.M203Chamber = true
                end, true)
            end

            function SWEP:isReloadingM203()
                if CLIENT and self._codGlReloadEnd and UnPredictedCurTime() < self._codGlReloadEnd then
                    return true
                end
                if self.BaseClass and self.BaseClass.isReloadingM203 then
                    return self.BaseClass.isReloadingM203(self)
                end
                return false
            end
            """;
    }

    /// <summary>
    /// IW7 guns with a built-in holo/reflex iron sight (R-VN, Titan, FHR-40, G-Rail, Type-2, DCM-8...) draw their dot through the
    /// engine's reticle system, not a texture on the model. CW 2.5 only draws reticles for sight attachments, so the iron sight
    /// showed an empty glass. This draws the IW7 reflex dot at the aim point while aiming down the iron sight, fading in with ADS.
    /// </summary>
    private const string IronReticleLua = """

        if CLIENT then
            local codIronDot = Material("cod_attachments/reticles/reticle_reflex_default2")
            SWEP.CodIronReticle = true

            hook.Add("HUDPaint", "CodIronReticle", function()
                local ply = LocalPlayer()
                local wep = IsValid(ply) and ply:GetActiveWeapon()
                if not IsValid(wep) or wep.CodAkimbo or not wep.CodIronReticle or not wep.isAiming or not wep:isAiming() then return end
                if wep:codHasSightAttachment() or (wep.isReloading and wep:isReloading()) then return end
                local diff = wep:getDifferenceToAimPos(wep.IronsightPos, wep.IronsightAng, 1)
                if diff <= 0.9 or diff >= 1.1 then return end
                local alpha = (0.13 - math.Clamp(math.Distance(1, 1, diff, diff), 0, 0.13)) / 0.13 * 255
                local aim = (EyePos() + wep:getReticleAngles():Forward() * 100):ToScreen()
                local size = math.Round(ScrH() * 0.045)
                surface.SetMaterial(codIronDot)
                surface.SetDrawColor(255, 60, 40, alpha)
                surface.DrawTexturedRect(aim.x - size * 0.5, aim.y - size * 0.5, size, size)
            end)
        end
        """;

    private static string BuildBackupSights(IReadOnlyDictionary<string, (Vector3 Pos, Vector3 Ang)>? backups)
    {
        if (backups is null || backups.Count == 0) return "";
        var sb = new StringBuilder("SWEP.BackupSights = {\n");
        foreach (var (att, (pos, ang)) in backups.OrderBy(p => p.Key, StringComparer.Ordinal))
            sb.AppendLine($"    [\"{att}\"] = {{[1] = Vector({Num(pos.X)}, {Num(pos.Y)}, {Num(pos.Z)}), [2] = Vector({Num(ang.X)}, {Num(ang.Y)}, {Num(ang.Z)})}},");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static string BuildEffectiveRangeOverride(float? rangeInches, float? fallOff)
    {
        if (rangeInches is not { } er) return "";
        var df = fallOff ?? 0.35f;
        return $$"""
            SWEP.EffectiveRange = {{Num(er)}}
            SWEP.DamageFallOff = {{Num(df)}}
            function SWEP:CalculateEffectiveRange()
                self.EffectiveRange = {{Num(er)}}
                self.DamageFallOff = {{Num(df)}}
                self.PenStr = ((self.BulletDiameter or 5.56) * 0.5 + (self.CaseLength or 45) * 0.35) * (self.PenAdd or 1)
                self.PenetrativeRange = {{Num(er * 0.5f)}}
                if not self.EffectiveRange_Orig then
                    self.EffectiveRange_Orig = self.EffectiveRange
                    self.DamageFallOff_Orig = self.DamageFallOff
                    self.PenetrativeRange_Orig = self.PenetrativeRange
                end
            end

            """;
    }

    private static string BuildOpticPositions(IReadOnlyDictionary<string, (Vector3 Pos, Vector3 Ang)>? optics)
    {
        if (optics is null || optics.Count == 0) return "";
        var sb = new StringBuilder();
        foreach (var (key, (pos, ang)) in optics.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            sb.AppendLine($"    SWEP.{key}Pos = Vector({Num(pos.X)}, {Num(pos.Y)}, {Num(pos.Z)})");
            sb.AppendLine($"    SWEP.{key}Ang = Vector({Num(ang.X)}, {Num(ang.Y)}, {Num(ang.Z)})");
        }
        return sb.ToString();
    }

    private static string BuildSlots(List<(string Header, List<string> Atts, string? Exclusions)> slots, bool isShotgun,
        IReadOnlyList<string>? extraAmmoAtts = null, IReadOnlyList<string>? codPerkAtts = null, bool iw7 = false)
    {
        var offsets = new (int X, int Y)[]
        {
            (950, -600), (300, -600), (-350, -600), (-350, -150), (-350, 280), (300, 350), (300, -150), (950, 500)
        };
        var sb = new StringBuilder("SWEP.Attachments = {\n");
        var index = 1;
        foreach (var (header, atts, exclusions) in slots)
        {
            var (x, y) = offsets[(index - 1) % offsets.Length];
            var row = (index - 1) / offsets.Length;
            var attList = string.Join(", ", atts.Select(a => $"\"{a}\""));
            var excl = exclusions is null ? "" : $", exclusions = {{{exclusions}}}";
            sb.AppendLine($"    [{index}] = {{header = \"{MwBaseLua.LuaString(header)}\", offset = {{{x}, {y + row * 120}}}, atts = {{{attList}}}{excl}}},");
            index++;
        }
        var baseAmmo = iw7 ? []
            : isShotgun
            ? new[] { "am_slugrounds", "am_flechetterounds", "am_magnum" }
            : new[] { "am_magnum", "am_matchgrade" };
        var ammoAtts = (extraAmmoAtts ?? []).Concat(baseAmmo).Distinct(StringComparer.Ordinal).ToList();
        if (ammoAtts.Count > 0)
            sb.AppendLine($"    [\"+reload\"] = {{header = \"Ammo\", offset = {{950, -150}}, atts = {{{string.Join(", ", ammoAtts.Select(a => $"\"{a}\""))}}}}},");
        if (codPerkAtts is { Count: > 0 })
            sb.AppendLine($"    [\"+use\"] = {{header = \"Perk\", offset = {{950, 280}}, atts = {{{string.Join(", ", codPerkAtts.Select(a => $"\"{a}\""))}}}}}");
        else if (!iw7)
            sb.AppendLine("    [\"+use\"] = {header = \"Spring\", offset = {950, 280}, atts = {\"nmd_light_spring\", \"nmd_heavy_spring\"}}");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static string? ResolveSeq(IReadOnlyDictionary<string, (int Frames, int? MagFrame, string Body)> sequences, params string[] candidates)
    {
        foreach (var c in candidates)
            if (sequences.ContainsKey(c)) return c;
        return null;
    }

    private static string BuildAnimations(IReadOnlyDictionary<string, (int Frames, int? MagFrame, string Body)> sequences, bool isShotgun, bool singleShotUsesRechamberReload = false, bool staticReloadLauncher = false)
    {
        var map = new List<(string Key, string[] Candidates)>
        {
            ("idle", ["idle"]),
            ("fire", ["fire", "fire_common", "fire_fire", "fire_ar"]),
            ("fire_dry", ["fire_last", "fire_last_legendary"]),
        };
        if (!singleShotUsesRechamberReload)
            map.Add(("rechamber", ["rechamber", "rechamber_common"]));
        map.AddRange([
            ("reload", staticReloadLauncher ? ["holster"] : singleShotUsesRechamberReload ? ["rechamber", "reload", "reload_legendary"] : ["reload", "reload_legendary"]),
            ("reload_empty", staticReloadLauncher ? ["holster"] : singleShotUsesRechamberReload ? ["rechamber", "reload_empty", "reload_empty_legendary"] : ["reload_empty", "reload_empty_legendary"]),
            ("draw", ["draw", "draw_first"]),
            ("holster", ["holster"]),
            ("gl_idle", ["gl_idle"]),
            ("gl_fire", ["gl_fire"]),
            ("gl_reload", ["gl_reload"]),
            ("gl_togrenade", ["gl_togrenade"]),
            ("gl_fromgrenade", ["gl_fromgrenade"]),
            ("gl_draw", ["gl_draw"]),
            ("gl_holster", ["gl_holster"]),
        ]);
        if (isShotgun)
        {
            map.Add(("reload_start", ["reload_start"]));
            map.Add(("insert", ["insert", "reload_loop"]));
            map.Add(("reload_end", ["reload_end"]));
        }
        var entries = new List<string>();
        foreach (var (key, candidates) in map)
        {
            if (ResolveSeq(sequences, candidates) is { } seq)
                entries.Add($"    {key} = \"{seq}\"");
        }
        return "SWEP.Animations = {\n" + string.Join(",\n", entries) + "\n}\n";
    }

    private static string BuildSounds(IReadOnlyDictionary<string, (int Frames, int? MagFrame, string Body)> sequences, IReadOnlyCollection<string>? resolved)
    {
        var sb = new StringBuilder("SWEP.Sounds = {\n");
        var firstSeq = true;
        foreach (var (seq, (_, _, body)) in sequences.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var events = SoundEvent().Matches(body)
                .Select(m => (Time: int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) / Fps, Sound: m.Groups[2].Value))
                .ToArray();
            if (events.Length == 0) continue;
            if (!firstSeq) sb.AppendLine(",");
            firstSeq = false;
            sb.AppendLine($"    [\"{seq}\"] = {{");
            foreach (var (time, sound) in events)
            {
                var isResolved = resolved is null || resolved.Contains(sound) || sound.StartsWith("Viewmodel.", StringComparison.Ordinal);
                var prefix = isResolved ? "        " : "        -- ";
                sb.AppendLine($"{prefix}{{time = {Num(time)}, sound = \"{MwBaseLua.LuaString(sound)}\"}},");
            }
            sb.Append("    }");
        }
        sb.AppendLine("\n}");
        return sb.ToString();
    }

    private static (float Time, float Halt) ReloadTimings(IReadOnlyDictionary<string, (int Frames, int? MagFrame, string Body)> sequences,
        string key, float defaultTime, float defaultHalt)
    {
        if (!sequences.TryGetValue(key, out var seq) || seq.Frames <= 3) return (defaultTime, defaultHalt);
        var duration = seq.Frames / Fps;
        var events = SoundEvent().Matches(seq.Body)
            .Select(m => (Time: int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) / Fps, Sound: m.Groups[2].Value.ToLowerInvariant()))
            .ToArray();

        var isEmpty = key.Contains("empty", StringComparison.OrdinalIgnoreCase);
        float? clipIn = null;
        float? soundSeat = null;
        if (events.Length > 0)
        {
            clipIn = events.Where(e => e.Sound.Contains("clipin") || e.Sound.Contains("magin") || e.Sound.Contains("_load"))
                .Select(e => (float?)e.Time).LastOrDefault();
            if (isEmpty)
            {
                // Open-bolt guns (FHR-40, Atlas) play chamber_open at ~0.16s BEFORE pulling out the empty magazine;
                // only treat a bolt/chamber release as the ammo-ready seat if it occurs AFTER magazine insertion.
                var minBoltTime = clipIn ?? 0.35f;
                var bolt = events.Where(e => !e.Sound.Contains("open")
                        && e.Time >= minBoltTime
                        && (e.Sound.Contains("hit_empty") || e.Sound.Contains("chamber") || e.Sound.Contains("bolt") || e.Sound.Contains("charge") || e.Sound.Contains("close")))
                    .Select(e => (float?)e.Time).LastOrDefault();
                soundSeat = bolt;
            }
            if (soundSeat is null && clipIn is { } ci)
            {
                soundSeat = ci + (isEmpty ? 0.25f : 0.067f);
            }
        }

        float time;
        if (isEmpty && soundSeat is { } emptyBolt && emptyBolt > 0.1f && emptyBolt < duration)
            time = emptyBolt;
        else if (seq.MagFrame is { } m && m > 0 && m < seq.Frames - 3 && (clipIn is null || m / Fps >= clipIn.Value - 0.15f))
            time = Math.Min(duration, m / Fps);
        else if (soundSeat is { } ss && ss > 0.1f && ss < duration)
            time = ss;
        else if (seq.MagFrame is { } m2 && m2 > 0)
            time = Math.Min(duration, m2 / Fps);
        else
            time = duration * 0.7f;

        if (clipIn is { } ciFloor && time < ciFloor)
            time = Math.Min(duration, ciFloor + 0.067f);

        var endEv = events.Where(e => e.Sound.Contains("reload_end") || e.Sound.Contains("end_plr"))
            .Select(e => (float?)e.Time).LastOrDefault();
        var halt = endEv is { } re && re >= time
            ? Math.Clamp(re + 0.15f, time + 0.1f, duration)
            : duration;
        return (time, halt);
    }

    /// <summary>Converts CoD stats multipliers (1.0 = neutral) into CW 2.5 additive statModifiers (0.0 = neutral).</summary>
    internal static string StatModifiersBlock(IReadOnlyDictionary<string, float>? scales)
    {
        if (scales is null || scales.Count == 0) return "";
        var mapped = new SortedDictionary<string, float>(StringComparer.Ordinal);
        void Set(string key, float delta)
        {
            if (float.IsFinite(delta) && MathF.Abs(delta) > 0.001f)
                mapped[key] = delta;
        }
        foreach (var (key, value) in scales.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            switch (key)
            {
                case "ads_speed_scale":
                    Set("OverallMouseSensMult", value - 1f);
                    if (!scales.ContainsKey("draw_speed_scale"))
                        Set("DrawSpeedMult", (value - 1f) * 0.5f);
                    break;
                case "draw_speed_scale":
                    Set("DrawSpeedMult", value - 1f);
                    break;
                case "recoil_vertical_scale":
                case "gun_kick_scale":
                    Set("RecoilMult", value - 1f);
                    break;
                case "hip_spread_max_scale":
                    Set("HipSpreadMult", value - 1f);
                    break;
                case "range_scale":
                    Set("DamageMult", (value - 1f) * 0.5f);
                    break;
                case "damage_scale":
                    Set("DamageMult", value - 1f);
                    break;
                case "reload_speed_scale":
                    Set("ReloadSpeedMult", value - 1f);
                    break;
                case "fire_rate_scale" when value > 0.01f:
                    Set("FireDelayMult", 1f / value - 1f);
                    break;
                case "move_speed_scale":
                    Set("VelocitySensitivityMult", 1f - value);
                    break;
            }
        }
        return mapped.Count == 0
            ? ""
            : "{" + string.Join(", ", mapped.Select(kv => $"{kv.Key} = {kv.Value.ToString("0.###", CultureInfo.InvariantCulture)}")) + "}";
    }

    private static string SubCategory(Cw25Weapon weapon)
    {
        var raw = weapon.SubCategory.Length > 0 ? weapon.SubCategory : MwBaseLua.SubCategoryOf(weapon.Name);
        return raw.ToLowerInvariant() switch
        {
            "assault rifles" => "Assault rifles",
            "battle rifles" => "Battle rifles",
            "submachine guns" => "Submachine guns",
            "light machine guns" => "Light machine guns",
            "sniper rifles" => "Sniper rifles",
            "marksman rifles" => "Marksman rifles",
            "handguns" => "Pistols",
            "machine pistols" => "Machine pistols",
            "shotguns" => "Shotguns",
            _ => raw,
        };
    }

    private static string AmmoType(Cw25Weapon weapon)
    {
        if (weapon.CodStats?.WeapClass == "rocketlauncher" || weapon.Name.Contains("_la_", StringComparison.OrdinalIgnoreCase))
            return "RPG_Round";
        if (weapon.CodStats?.WeapClass == "grenade")
            return "SMG1_Grenade";
        // IW7: HL2 ammo pools per class (no real-world calibers); every energy weapon shares one energy cell pool.
        if (weapon.CodStats is { } cod && cod.Name.StartsWith("iw7_", StringComparison.OrdinalIgnoreCase))
        {
            if (IsEnergy(weapon)) return EnergyAmmo;
            return cod.WeapClass switch
            {
                "pistol" => "Pistol",
                "smg" => "SMG1",
                "spread" => "Buckshot",
                "sniper" => "SniperRound",
                _ => "AR2",
            };
        }
        var tokens = weapon.Groups.SelectMany(g => g).Select(item => item.Token).ToArray();
        if (tokens.Any(t => t.Contains("556", StringComparison.OrdinalIgnoreCase))) return "5.56x45MM";
        if (tokens.Any(t => t.Contains("762n", StringComparison.OrdinalIgnoreCase))) return "7.62x51MM";
        if (tokens.Any(t => t.Contains("762s", StringComparison.OrdinalIgnoreCase) || t.Contains("762", StringComparison.OrdinalIgnoreCase))) return "7.62x39MM";
        if (tokens.Any(t => t.Contains("545", StringComparison.OrdinalIgnoreCase))) return "5.45x39MM";
        if (tokens.Any(t => t.Contains("12g", StringComparison.OrdinalIgnoreCase))) return "12 Gauge";
        if (tokens.Any(t => t.Contains("9p", StringComparison.OrdinalIgnoreCase) || t.Contains("9mm", StringComparison.OrdinalIgnoreCase))) return "9x19MM";
        if (tokens.Any(t => t.Contains("45acp", StringComparison.OrdinalIgnoreCase) || t.EndsWith("_45", StringComparison.OrdinalIgnoreCase))) return ".45 ACP";
        var n = weapon.Name.ToLowerInvariant();
        if (n.Contains("_sm_", StringComparison.Ordinal)) return "9x19MM";
        if (n.Contains("_pi_", StringComparison.Ordinal)) return ".45 ACP";
        if (n.Contains("_sh_", StringComparison.Ordinal)) return "12 Gauge";
        if (n.Contains("_sn_", StringComparison.Ordinal) || n.Contains("_dm_", StringComparison.Ordinal) || n.Contains("_br_", StringComparison.Ordinal)) return "7.62x51MM";
        return "5.56x45MM";
    }

    internal const string EnergyAmmo = "CodEnergyCell";

    /// <summary>
    /// IW7 energy weapons (Volk, R3K, R-VN, EBR-800, Titan, X-Eon, Type-2, Erad, EMC, Oni, R.A.W.) are penetrate_type 5 in the
    /// weapon defs; DCM-8 (pen 0 like every shotgun) is told apart by its energy suppressor, the Banshee by being the sonic gun.
    /// </summary>
    internal static bool IsEnergy(Cw25Weapon weapon) => weapon.CodStats is { } cod
        && (cod.PenetrateType == 5
            || cod.AllowedViewModels?.Any(vm => vm.Contains("suppressor_energy", StringComparison.OrdinalIgnoreCase)) == true
            || cod.Name.Equals("iw7_sonic_mp", StringComparison.OrdinalIgnoreCase));

    /// <summary>PenMod from IW7 penetrate_type: 0 none (shotguns), 1 small, 2 medium, 3 large, 5 energy (weak, but ricochets).</summary>
    private static float PenModOf(Cod20Stats.Weapon? cod, float fallback) => cod?.PenetrateType switch
    {
        0 => 0.5f,
        1 => 0.75f,
        2 => 1f,
        3 => 1.35f,
        5 => 0.6f,
        _ => fallback,
    };

    internal static string ShortName(string display)
    {
        var upper = display.ToUpperInvariant();
        var words = display.Split([' ', '_', '-'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return "Part";
        var trailing = int.TryParse(words[^1], out _) ? words[^1] : "";
        if (upper.StartsWith("ACOG", StringComparison.Ordinal)) return "ACOG";
        if (upper.StartsWith("SCOUT", StringComparison.Ordinal)) return "Scout";
        if (upper.StartsWith("VMC", StringComparison.Ordinal) || upper.StartsWith("VMH", StringComparison.Ordinal)) return "VMC";
        if (upper.StartsWith("THERMAL", StringComparison.Ordinal)) return "Thermal";
        if (upper.StartsWith("TROJAN", StringComparison.Ordinal) || upper.StartsWith("PHASE", StringComparison.Ordinal)) return "Trojan";
        if (upper.StartsWith("ELO", StringComparison.Ordinal)) return "ELO";
        if (upper.StartsWith("REFLEX", StringComparison.Ordinal)) return "Reflex";
        if (upper.StartsWith("X-EON", StringComparison.Ordinal)) return "X-Eon";
        if (upper.Contains("SILENCER", StringComparison.Ordinal))
            return words[0].Length <= 6 && !words[0].Equals("SILENCER", StringComparison.OrdinalIgnoreCase) ? words[0] : "Sil.";
        if (upper.Contains("SUPPRESSOR", StringComparison.Ordinal))
            return trailing.Length > 0 && trailing.Length <= 2 ? $"Supp {trailing}" : "Supp";
        if (upper.Contains("FOREGRIP", StringComparison.Ordinal))
            return trailing.Length > 0 && trailing.Length <= 2 ? $"Grip {trailing}" : "Grip";
        var first = words[0];
        return first.Length <= 7 ? first : first[..7];
    }

    private static string Num(float value) => (value + 0f).ToString("0.###", CultureInfo.InvariantCulture);

    [GeneratedRegex("event 5004 (\\d+) \"([^\"]+)\"")] private static partial Regex SoundEvent();
}

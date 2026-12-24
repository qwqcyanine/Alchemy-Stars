using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace AlchemyStars.Engine;

/// <summary>
/// Pure, side-effect-free CW 2.5 weapon planner.
/// Resolves all gameplay statistics, reload timings, holdtypes, firemodes, animation tables,
/// and modular <c>SWEP.CodFeatures</c> plans from <see cref="Cw25Weapon"/> and <see cref="Cw25Traits"/>.
/// </summary>
internal static partial class Cw25Planner
{
    internal const float Fps = 30f;

    public static Cw25WeaponPlan Plan(Cw25Weapon weapon, int? defaultMag)
    {
        var id = MwBaseLua.Identifier(weapon.Name);
        var className = "cw_" + id;
        var ammo = AmmoType(weapon);
        var traits = Cw25Traits.Resolve(weapon.CodStats, weapon.Name, ammo);

        var rawPrintName = weapon.PrintName.Length > 0 ? weapon.PrintName
            : weapon.CodStats?.DisplayName is { Length: > 0 } dn && !dn.StartsWith("WEAPON_", StringComparison.OrdinalIgnoreCase) ? dn
            : weapon.Name;
        var category = weapon.Category.Length > 0 ? weapon.Category : "CW 2.5 - Generated";
        var subCategory = SubCategory(weapon);
        var author = weapon.Author.Trim().Length > 0 ? weapon.Author.Trim() : "Alchemy Stars";
        var slot = ResolveSlot(weapon, traits, subCategory);
        var sightBgOff = traits.Profile?.HideSightBlank == true ? 2 : 1;
        var rotaryBarrelBone = traits.Profile?.RotaryBarrelBone;

        var isLauncher = traits.IsLauncher;
        var isShotgun = traits.IsShotgun;
        var isPistol = traits.IsPistol;
        var isSniper = traits.IsSniper;
        var isSmg = traits.IsSmg;
        var isEnergy = traits.IsEnergy;
        var isLongshotHybrid = traits.IsLongshotHybrid;
        var launcherKind = traits.LauncherKind;
        var blastRadius = launcherKind switch { "rocket" => 250, "plasma" => 235, "bio" => 220, _ => 225 };

        var clipSize = defaultMag ?? (weapon.CodStats?.ClipSize is > 0 and var cs
            ? cs
            : (isLauncher ? 1 : isShotgun ? 8 : isSniper ? 5 : isPistol ? 15 : 30));

        var singleShotUsesRechamberReload = !isLauncher && clipSize == 1
            && !weapon.Sequences.ContainsKey("reload")
            && weapon.Sequences.ContainsKey("rechamber");
        var rechamberBase = (!isLauncher && !singleShotUsesRechamberReload)
            ? ResolveSeq(weapon.Sequences, "rechamber", "rechamber_common")
            : null;

        var rpm = weapon.CodStats?.Rpm is > 0
            ? weapon.CodStats.Rpm
            : (isLauncher ? 60 : isShotgun ? 85 : isSniper ? 55 : isPistol ? 400 : 750);
        var fireDelay = 60f / rpm;
        if (traits.IsPlasmaLauncher) fireDelay = MathF.Max(fireDelay, 0.85f);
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

        var hipSpread = weapon.CodStats is { HipSpreadMax: > 0 } h
            ? Math.Clamp(h.HipSpreadMax * 0.006f, 0.015f, 0.12f)
            : (isPistol ? 0.032f : 0.045f);
        var aimSpread = isLongshotHybrid ? 0.001f
            : isShotgun ? 0.014f
            : weapon.CodStats is { AdsSpread: > 0 and var adsSp } ? Math.Clamp(adsSp, 0.001f, 0.03f)
            : (isSniper ? 0.001f : 0.004f);
        var recoil = weapon.CodStats is { RecoilVertical: > 0 } rv
            ? Math.Clamp(rv.RecoilVertical * 0.02f, 0.4f, 3.5f)
            : (isSniper ? 2.2f : 1.05f);
        var shots = isShotgun ? (weapon.CodStats?.ShotCount is > 1 and var sc ? sc : 8) : 1;
        float? clumpSpread = isShotgun ? (rechamberBase is not null ? 0.045f : 0.055f) : null;
        var penMod = PenModOf(weapon.CodStats, weapon.CodStats?.PenetrateMult is > 0 and var pm ? pm : 1f);

        var rangeInches = !isLauncher && weapon.CodStats?.RangeM.FirstOrDefault(r => r > 0) is > 0 and var r0
            ? r0 * 39.37f
            : (float?)null;
        var dMin = weapon.CodStats?.Damage.LastOrDefault(d => d > 0) ?? 0;
        var fallOff = !isLauncher && dMin > 0 && dMin < damage
            ? Math.Clamp(1f - (float)dMin / damage, 0.1f, 0.7f)
            : (float?)null;
        (float RangeInches, float FallOff)? effectiveRange = rangeInches is { } er
            ? (er, fallOff ?? 0.35f)
            : null;

        var isSingleShotBreech = clipSize <= 1 && !isLauncher;
        var hasShotgunLoopReload = isShotgun && weapon.Sequences.ContainsKey("reload_start");
        var isTubeOrLeverShotgun = hasShotgunLoopReload || traits.IsTubeFed;
        var chamberable = !isLauncher && !isEnergy && !traits.IsRevolver && !isSingleShotBreech
            && !traits.IsEnBloc && !traits.IsLmg && !isTubeOrLeverShotgun && clipSize > 2;
        var noShells = isEnergy || isLauncher || traits.IsRevolver || isSingleShotBreech;
        var shellKind = noShells ? null : (isShotgun ? "shotshell" : (isPistol || isSmg) ? "smallshell" : "mainshell");
        var shellDelay = (!noShells && rechamberBase is not null) ? 0.48f : 0f;

        var ballistics = isLauncher ? ((int Velocity, float Drag)?)null : traits.ResolveBallistics();

        var isStaticReloadLauncher = isLauncher
            && (!weapon.Sequences.TryGetValue("reload", out var lRelSeq) || lRelSeq.Frames <= 2)
            && weapon.Sequences.ContainsKey("holster") && weapon.Sequences.ContainsKey("draw");
        var reloadKey = isStaticReloadLauncher ? "holster"
            : singleShotUsesRechamberReload ? "rechamber"
            : (ResolveSeq(weapon.Sequences, "reload", "reload_legendary") ?? "reload");
        var reloadEmptyKey = isStaticReloadLauncher ? "holster"
            : singleShotUsesRechamberReload ? "rechamber"
            : (ResolveSeq(weapon.Sequences, "reload_empty", "reload_empty_legendary") ?? "reload_empty");

        var (reloadTime, reloadHalt) = isStaticReloadLauncher
            ? (1.15f, 2.45f)
            : ReloadTimings(weapon.Sequences, reloadKey, 1.65f, 2.1f);
        var (reloadEmptyTime, reloadEmptyHalt) = isStaticReloadLauncher
            ? (1.15f, 2.45f)
            : ReloadTimings(weapon.Sequences, reloadEmptyKey, reloadTime, reloadHalt);
        var deployTime = weapon.Sequences.TryGetValue("draw", out var drawSeq) && drawSeq.Frames > 0
            ? drawSeq.Frames / Fps
            : 0.6f;

        (float Start, float Insert, float Finish)? shotgunReload = null;
        if (hasShotgunLoopReload && weapon.Sequences.TryGetValue("reload_start", out var rsSeq))
        {
            var startT = rsSeq.Frames > 0 ? rsSeq.Frames / Fps : 0.45f;
            var insertSeqName = ResolveSeq(weapon.Sequences, "insert", "reload_loop");
            var insertT = insertSeqName is not null && weapon.Sequences.TryGetValue(insertSeqName, out var insSeq) && insSeq.Frames > 0
                ? insSeq.Frames / Fps
                : 0.55f;
            var endT = weapon.Sequences.TryGetValue("reload_end", out var endSeq) && endSeq.Frames > 0
                ? endSeq.Frames / Fps
                : 0.6f;
            shotgunReload = (startT, insertT, endT);
        }

        var holdNormal = traits.IsRocketLauncher ? "rpg"
            : (traits.IsBioLauncher || isSmg) ? "smg"
            : traits.IsGrenadeLauncher ? "shotgun"
            : isPistol ? "revolver"
            : isShotgun ? "shotgun"
            : "ar2";
        var holdRun = isPistol ? "normal" : "passive";

        var fireModesLua = isLauncher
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

        var defaultOptic = traits.WantsFactoryScope
            ? (weapon.PackParts ?? [])
                .Where(p => p.Category.Equals("sights", StringComparison.OrdinalIgnoreCase)
                    && weapon.Mounts?.Contains(p.Mount) == true
                    && p.Class.Contains("scope", StringComparison.OrdinalIgnoreCase))
                .Select(p => p.Class)
                .FirstOrDefault()
            : null;

        var baseAnims = BuildBaseAnimMap(
            weapon.Sequences,
            isShotgun,
            hasShotgunLoopReload,
            singleShotUsesRechamberReload,
            isStaticReloadLauncher,
            reloadKey,
            reloadEmptyKey,
            rechamberBase);

        var gripClassSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (weapon.GripPoses is not null)
        {
            foreach (var k in weapon.GripPoses.Keys)
                gripClassSet.Add(k.ToLowerInvariant());
        }
        if (weapon.Sequences.ContainsKey("idle_grip"))
        {
            foreach (var gp in (weapon.PackParts ?? []).Where(p =>
                p.Category.Equals("grips", StringComparison.OrdinalIgnoreCase)
                && (weapon.Mounts is null || weapon.Mounts.Contains(p.Mount))))
            {
                gripClassSet.Add(gp.Class.ToLowerInvariant());
            }
        }
        var gripClasses = gripClassSet.OrderBy(c => c, StringComparer.Ordinal).ToList();
        var gripAnims = weapon.Sequences.ContainsKey("idle_grip") && gripClasses.Count > 0
            ? BuildGripAnimMap(weapon.Sequences, baseAnims, hasShotgunLoopReload)
            : null;

        Cw25RechamberPlan? rechamberPlan = null;
        if (rechamberBase is not null && !isLauncher)
        {
            var rechamDelay = isShotgun ? 0.26f : 0.15f;
            var rechamDur = weapon.Sequences.TryGetValue(rechamberBase, out var rcSeq) && rcSeq.Frames > 0 ? rcSeq.Frames / Fps : 0.8f;
            var rechamRate = isShotgun
                ? MathF.Round(Math.Clamp(rechamDur / MathF.Max(fireDelay - rechamDelay + 0.18f, 0.45f), 1f, 1.55f), 2)
                : 1f;
            rechamberPlan = new Cw25RechamberPlan(rechamberBase, rechamDelay, rechamRate);
        }

        Cw25LauncherPlan? launcherPlan = null;
        if (isLauncher)
        {
            var reserveGive = Math.Max(clipSize, weapon.CodStats?.MaxAmmo is > 0 and var ma ? ma : clipSize * 2);
            launcherPlan = new Cw25LauncherPlan(launcherKind, blastRadius, reserveGive, isStaticReloadLauncher);
        }

        Cw25UgblPlan? ugblPlan = null;
        if (weapon.IntegratedM203)
        {
            var ugblAttName = $"att_{id}_ugbl";
            var (glSeat, glHalt) = ReloadTimings(weapon.Sequences, "gl_reload", 1.8f, 2.5f);
            var glSounds = new List<(float Time, string Sound)>();
            if (weapon.Sequences.TryGetValue("gl_reload", out var glRel))
            {
                glSounds.AddRange(SoundEvent().Matches(glRel.Body)
                    .Select(m => (Time: int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) / Fps, Sound: m.Groups[2].Value))
                    .Where(e => weapon.Sounds is null || weapon.Sounds.Contains(e.Sound) || e.Sound.StartsWith("Viewmodel.", StringComparison.Ordinal)));
            }
            ugblPlan = new Cw25UgblPlan(
                AttachmentName: ugblAttName,
                SeatTime: glSeat,
                HaltTime: glHalt,
                IdleSeq: weapon.Sequences.ContainsKey("gl_idle") ? "gl_idle" : "idle",
                DrawSeq: weapon.Sequences.ContainsKey("gl_draw") ? "gl_draw" : "draw",
                HolsterSeq: weapon.Sequences.ContainsKey("gl_holster") ? "gl_holster" : "holster",
                ToGlSeq: weapon.Sequences.ContainsKey("gl_togrenade") ? "gl_togrenade" : "gl_idle",
                FromGlSeq: weapon.Sequences.ContainsKey("gl_fromgrenade") ? "gl_fromgrenade" : "idle",
                ReloadSounds: glSounds);
        }

        var altModePlan = BuildAltModePlan(weapon, traits, baseAnims, damage, hipSpread, recoil);
        var adsChargePlan = traits.AdsCharge ? new Cw25AdsChargePlan(ChargeTime: 1.0f, MaxDamageMult: 2.2f) : null;
        var emitAkimboSlotAtt = weapon.Akimbo is not null
            && traits.AltMode is not (Iw7AltModeKind.AkimboSplit or Iw7AltModeKind.AkimboMelee);

        var instructions = altModePlan is not null
            ? "Press [E + RMB] while hipfiring to transform weapon mode."
            : ugblPlan is not null
                ? "Press [E + RMB] to toggle integrated 40MM Grenade Launcher."
                : adsChargePlan is not null
                    ? "Hold ADS [RMB] to automatically charge the railgun."
                    : "";

        return new Cw25WeaponPlan(
            Id: id,
            ClassName: className,
            PrintName: rawPrintName,
            Category: category,
            SubCategory: subCategory,
            Author: author,
            Slot: slot,
            SightBgOff: sightBgOff,
            RotaryBarrelBone: rotaryBarrelBone,
            Instructions: instructions,
            Ammo: ammo,
            Traits: traits,
            ClipSize: clipSize,
            FireDelay: fireDelay,
            Damage: damage,
            Shots: shots,
            HipSpread: hipSpread,
            AimSpread: aimSpread,
            ClumpSpread: clumpSpread,
            Recoil: recoil,
            PenMod: penMod,
            Chamberable: chamberable,
            NoShells: noShells,
            ShellKind: shellKind,
            ShellDelay: shellDelay,
            Ballistics: ballistics,
            EffectiveRange: effectiveRange,
            DeployTime: deployTime,
            ReloadTime: reloadTime,
            ReloadHalt: reloadHalt,
            ReloadEmptyTime: reloadEmptyTime,
            ReloadEmptyHalt: reloadEmptyHalt,
            ShotgunReload: shotgunReload,
            HoldNormal: holdNormal,
            HoldRun: holdRun,
            FireModesLua: fireModesLua,
            Automatic: automatic,
            DefaultOptic: defaultOptic,
            BaseAnims: baseAnims,
            GripAnims: gripAnims,
            GripClasses: gripClasses,
            Rechamber: rechamberPlan,
            Launcher: launcherPlan,
            Ugbl: ugblPlan,
            AltMode: altModePlan,
            AdsCharge: adsChargePlan,
            Akimbo: weapon.Akimbo,
            EmitAkimboSlotAttachment: emitAkimboSlotAtt);
    }

    private static Dictionary<string, string> BuildBaseAnimMap(
        IReadOnlyDictionary<string, (int Frames, int? MagFrame, string Body)> sequences,
        bool isShotgun,
        bool hasShotgunLoopReload,
        bool singleShotUsesRechamberReload,
        bool staticReloadLauncher,
        string reloadKey,
        string reloadEmptyKey,
        string? rechamberBase)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        void Put(string key, params string[] candidates)
        {
            if (ResolveSeq(sequences, candidates) is { } hit)
                map[key] = hit;
        }

        Put("idle", "idle");
        Put("fire", "fire", "fire_common", "fire_fire", "fire_ar");
        Put("fire_dry", "fire_last", "fire_last_legendary");
        if (rechamberBase is not null)
            map["rechamber"] = rechamberBase;

        if (sequences.ContainsKey(reloadKey))
            map["reload"] = reloadKey;
        if (sequences.ContainsKey(reloadEmptyKey))
            map["reload_empty"] = reloadEmptyKey;

        if (!staticReloadLauncher)
        {
            if (singleShotUsesRechamberReload)
            {
                Put("reload_fast", "rechamber_fast");
                Put("reload_empty_fast", "rechamber_fast");
            }
            else
            {
                Put("reload_fast", "reload_fast", "reload_fast_legendary");
                Put("reload_empty_fast", "reload_empty_fast", "reload_empty_fast_legendary");
            }
        }

        Put("draw", "draw", "draw_first");
        Put("holster", "holster");

        Put("gl_idle", "gl_idle");
        Put("gl_fire", "gl_fire");
        Put("gl_reload", "gl_reload");
        Put("gl_togrenade", "gl_togrenade");
        Put("gl_fromgrenade", "gl_fromgrenade");
        Put("gl_draw", "gl_draw");
        Put("gl_holster", "gl_holster");

        Put("mode_to_alt", "mode_to_alt");
        Put("mode_from_alt", "mode_from_alt");

        if (isShotgun || hasShotgunLoopReload)
        {
            Put("reload_start", "reload_start");
            Put("insert", "insert", "reload_loop");
            Put("reload_end", "reload_end");
            Put("reload_end_fast", "reload_end_fast");
        }

        return map;
    }

    private static Dictionary<string, string> BuildGripAnimMap(
        IReadOnlyDictionary<string, (int Frames, int? MagFrame, string Body)> sequences,
        IReadOnlyDictionary<string, string> baseAnims,
        bool hasShotgunLoopReload)
    {
        var grip = new Dictionary<string, string>(baseAnims, StringComparer.Ordinal)
        {
            ["idle"] = "idle_grip",
        };

        string PickOrBase(string baseKey, params string[] candidates)
        {
            if (ResolveSeq(sequences, candidates) is { } hit) return hit;
            return baseAnims.GetValueOrDefault(baseKey, candidates[0]);
        }

        if (baseAnims.ContainsKey("fire"))
            grip["fire"] = PickOrBase("fire", "fire_grip", "fire_grip_common");
        if (baseAnims.ContainsKey("fire_dry") && sequences.ContainsKey("fire_last_grip"))
            grip["fire_dry"] = "fire_last_grip";
        if (baseAnims.TryGetValue("draw", out var drawBase))
            grip["draw"] = sequences.ContainsKey(drawBase + "_grip") ? drawBase + "_grip" : (sequences.ContainsKey("draw_grip") ? "draw_grip" : drawBase);
        if (baseAnims.ContainsKey("holster") && sequences.ContainsKey("holster_grip"))
            grip["holster"] = "holster_grip";
        if (baseAnims.TryGetValue("rechamber", out var rechamBase))
            grip["rechamber"] = PickOrBase("rechamber", "rechamber_grip_common", "rechamber_grip", rechamBase + "_grip");

        if (baseAnims.ContainsKey("reload") && sequences.ContainsKey("reload_grip"))
            grip["reload"] = "reload_grip";
        if (baseAnims.ContainsKey("reload_empty") && sequences.ContainsKey("reload_empty_grip"))
            grip["reload_empty"] = "reload_empty_grip";

        if (sequences.ContainsKey("reload_fast_grip"))
            grip["reload_fast"] = "reload_fast_grip";
        else if (baseAnims.ContainsKey("reload_fast") && grip.TryGetValue("reload", out var rg))
            grip["reload_fast"] = sequences.ContainsKey("reload_fast_grip") ? "reload_fast_grip" : rg;

        if (sequences.ContainsKey("reload_empty_fast_grip"))
            grip["reload_empty_fast"] = "reload_empty_fast_grip";
        else if (baseAnims.ContainsKey("reload_empty_fast") && grip.TryGetValue("reload_empty", out var reg))
            grip["reload_empty_fast"] = sequences.ContainsKey("reload_empty_fast_grip") ? "reload_empty_fast_grip" : reg;

        if (hasShotgunLoopReload)
        {
            if (sequences.ContainsKey("reload_start_grip")) grip["reload_start"] = "reload_start_grip";
            if (sequences.ContainsKey("reload_loop_grip")) grip["insert"] = "reload_loop_grip";
            if (sequences.ContainsKey("reload_end_grip")) grip["reload_end"] = "reload_end_grip";
            if (sequences.ContainsKey("reload_end_fast_grip")) grip["reload_end_fast"] = "reload_end_fast_grip";
        }

        return grip;
    }

    private static Cw25AltModePlan? BuildAltModePlan(
        Cw25Weapon weapon,
        Cw25Traits traits,
        IReadOnlyDictionary<string, string> baseAnims,
        int baseDamage,
        float baseHipSpread,
        float baseRecoil)
    {
        if (traits.AltMode == Iw7AltModeKind.None)
            return null;

        var seqs = weapon.Sequences;
        float SeqDuration(string? seqName, float fallback) =>
            seqName is not null && seqs.TryGetValue(seqName, out var info) && info.Frames > 0
                ? MathF.Max(0.25f, info.Frames / Fps)
                : fallback;

        var toSeq = ResolveSeq(seqs, "mode_to_alt");
        var fromSeq = ResolveSeq(seqs, "mode_from_alt");
        var toDur = SeqDuration(toSeq, 0.65f);
        var fromDur = SeqDuration(fromSeq, 0.65f);

        Dictionary<string, string> SuffixAnims(string suffix)
        {
            var alt = new Dictionary<string, string>(baseAnims, StringComparer.Ordinal);
            void Override(string key, params string[] candidates)
            {
                if (ResolveSeq(seqs, candidates) is { } hit)
                    alt[key] = hit;
            }

            Override("idle", "idle" + suffix);
            Override("fire", "fire" + suffix);
            Override("fire_dry", "fire_last" + suffix);
            Override("rechamber", "rechamber" + suffix);
            Override("reload", "reload" + suffix);
            Override("reload_empty", "reload_empty" + suffix);
            Override("reload_fast", "reload_fast" + suffix);
            Override("reload_empty_fast", "reload_empty_fast" + suffix);
            Override("draw", "draw" + suffix);
            Override("holster", "holster" + suffix);
            return alt;
        }

        switch (traits.AltMode)
        {
            case Iw7AltModeKind.RipperAr:
            {
                var altAnims = SuffixAnims("_ar");
                if (toSeq is null && !seqs.ContainsKey("fire_ar") && !seqs.ContainsKey("idle_ar"))
                    return null;
                return new Cw25AltModePlan(
                    Kind: "ripper_ar",
                    ToSeq: toSeq,
                    FromSeq: fromSeq,
                    ToDuration: toDur,
                    FromDuration: fromDur,
                    FireDelay: MathF.Round(60f / 517f, 3),
                    Damage: Math.Max(baseDamage + 9, 36),
                    HipSpread: MathF.Round(baseHipSpread * 1.15f, 3),
                    AimSpread: 0.002f,
                    Recoil: MathF.Round(baseRecoil * 1.22f, 3),
                    RangeMult: 1.65f,
                    Automatic: true,
                    FireModes: ["auto", "semi"],
                    AltSight: weapon.AltSight,
                    AltAnims: altAnims);
            }

            case Iw7AltModeKind.EbrAr:
            {
                var altAnims = SuffixAnims("_ar");
                if (toSeq is null && !seqs.ContainsKey("fire_ar"))
                    return null;
                return new Cw25AltModePlan(
                    Kind: "ebr_ar",
                    ToSeq: toSeq,
                    FromSeq: fromSeq,
                    ToDuration: toDur,
                    FromDuration: fromDur,
                    FireDelay: MathF.Round(60f / 730f, 3),
                    Damage: 30,
                    HipSpread: 0.038f,
                    AimSpread: 0.003f,
                    Recoil: 0.92f,
                    RangeMult: 0.72f,
                    Automatic: true,
                    DisableRechamber: true,
                    FireModes: ["auto", "semi"],
                    AltSight: weapon.AltSight,
                    AltAnims: altAnims);
            }

            case Iw7AltModeKind.ProteusShotgun:
            {
                var altAnims = SuffixAnims("_shotty");
                if (toSeq is null && !seqs.ContainsKey("fire_shotty") && !seqs.ContainsKey("idle_shotty"))
                    return null;
                var hasShottyRecham = seqs.TryGetValue("rechamber_shotty", out var rsInfo) && rsInfo.Frames > 0;
                var shottyDelay = hasShottyRecham
                    ? MathF.Round(MathF.Max(0.75f, (5f + rsInfo.Frames * 0.72f) / Fps), 3)
                    : 0.75f;
                return new Cw25AltModePlan(
                    Kind: "proteus_shotty",
                    ToSeq: toSeq,
                    FromSeq: fromSeq,
                    ToDuration: toDur,
                    FromDuration: fromDur,
                    FireDelay: shottyDelay,
                    Damage: 26,
                    Shots: 8,
                    HipSpread: 0.042f,
                    AimSpread: 0.024f,
                    ClumpSpread: 0.042f,
                    Recoil: 1.65f,
                    RangeMult: 0.45f,
                    Automatic: false,
                    DisableRechamber: !hasShottyRecham,
                    FireModes: ["pump"],
                    AltSight: weapon.AltSight,
                    AltAnims: altAnims);
            }

            case Iw7AltModeKind.AkimboSplit:
            case Iw7AltModeKind.AkimboMelee:
            {
                if (weapon.Akimbo is null)
                    return null;
                var akCombineDur = weapon.Akimbo.HasSwitchAnim
                    ? MathF.Max(0.25f, weapon.Akimbo.SwitchDuration)
                    : fromDur;
                return new Cw25AltModePlan(
                    Kind: traits.AltMode == Iw7AltModeKind.AkimboSplit ? "akimbo_split" : "akimbo_melee",
                    ToSeq: toSeq,
                    FromSeq: fromSeq,
                    ToDuration: toDur,
                    FromDuration: akCombineDur);
            }

            default:
                return null;
        }
    }

    internal static (float Time, float Halt) ReloadTimings(
        IReadOnlyDictionary<string, (int Frames, int? MagFrame, string Body)> sequences,
        string key,
        float defaultTime,
        float defaultHalt)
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

    internal static string? ResolveSeq(IReadOnlyDictionary<string, (int Frames, int? MagFrame, string Body)> sequences, params string[] candidates)
    {
        foreach (var c in candidates)
            if (sequences.ContainsKey(c)) return c;
        return null;
    }

    /// <summary>
    /// Maps weapon class to GMod 0-indexed SWEP.Slot aligned with official CW 2.5 conventions:
    /// 0 = Melee (HUD 1), 1 = Pistols (HUD 2), 2 = SMGs (HUD 3), 3 = ARs/Shotguns/Snipers/LMGs (HUD 4), 4 = Launchers (HUD 5).
    /// </summary>
    internal static int ResolveSlot(Cw25Weapon weapon, Cw25Traits traits, string subCategory)
    {
        if (traits.IsLauncher || subCategory.Equals("Launchers", StringComparison.OrdinalIgnoreCase))
            return 4;
        if (subCategory.Equals("Melee", StringComparison.OrdinalIgnoreCase))
            return 0;
        var weapClass = weapon.CodStats?.WeapClass;
        if (subCategory.Equals("Pistols", StringComparison.OrdinalIgnoreCase)
            || subCategory.Equals("Machine pistols", StringComparison.OrdinalIgnoreCase)
            || string.Equals(weapClass, "pistol", StringComparison.OrdinalIgnoreCase)
            || traits.IsPistol)
            return 1;
        if (subCategory.Equals("Submachine guns", StringComparison.OrdinalIgnoreCase)
            || string.Equals(weapClass, "smg", StringComparison.OrdinalIgnoreCase))
            return 2;
        return 3;
    }

    private static string SubCategory(Cw25Weapon weapon)
    {
        var profile = Iw7WeaponProfiles.Resolve(weapon.CodStats?.Name, weapon.Name);
        if (profile is { LongshotHybrid: true } or { MarksmanPerk: true }
            && (weapon.SubCategory.Length == 0
                || weapon.SubCategory.Equals("Shotguns", StringComparison.OrdinalIgnoreCase)
                || weapon.SubCategory.Equals("Assault Rifles", StringComparison.OrdinalIgnoreCase)))
        {
            return "Sniper rifles";
        }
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

    internal static string AmmoType(Cw25Weapon weapon)
    {
        var profile = Iw7WeaponProfiles.Resolve(weapon.CodStats?.Name, weapon.Name);
        if (profile?.Launcher is Iw7Launcher.Rocket or Iw7Launcher.Plasma
            || weapon.CodStats?.WeapClass == "rocketlauncher"
            || Cw25Traits.HasGenericToken(profile, weapon.CodStats?.WeapClass ?? "", weapon.Name, "_la_"))
            return "RPG_Round";
        if (profile?.Launcher is Iw7Launcher.Grenade or Iw7Launcher.Bio || weapon.CodStats?.WeapClass == "grenade")
            return "SMG1_Grenade";
        if (weapon.CodStats is { } cod && (profile is not null || cod.Name.StartsWith("iw7_", StringComparison.OrdinalIgnoreCase)))
        {
            if (Cw25Traits.IsEnergyWeapon(cod, profile)) return Cw25Lua.EnergyAmmo;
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

    private static float PenModOf(Cod20Stats.Weapon? cod, float fallback) => cod?.PenetrateType switch
    {
        0 => 0.5f,
        1 => 0.75f,
        2 => 1f,
        3 => 1.35f,
        5 => 0.6f,
        _ => fallback,
    };

    [GeneratedRegex("event 5004 (\\d+) \"([^\"]+)\"")]
    internal static partial Regex SoundEvent();
}

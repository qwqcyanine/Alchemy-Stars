using System.Numerics;
using AlchemyStars.Engine;

namespace AlchemyStars.Cw25Regression;

internal sealed record FixtureSpec(
    string Slug,
    string StatsToken,
    string PrintName,
    bool IronReticle = false,
    bool IntegratedGl = false,
    bool SingleShotRechamber = false,
    bool ShotgunLoopReload = false,
    bool StaticReloadLauncher = false,
    bool OpenBoltEmptyReload = false,
    bool HasBakedGrip = false);

internal static class Fixtures
{
    public static readonly FixtureSpec[] GoldenSpecs =
    [
        new("iw7_m4",        "iw7_m4_mp",        "NV4",         IronReticle: true, HasBakedGrip: true),
        new("iw7_arclassic", "iw7_arclassic_mp", "OSA",         IntegratedGl: true, HasBakedGrip: true),
        new("iw7_ba50cal",   "iw7_ba50cal_mp",   "Trek-50",     SingleShotRechamber: true),
        new("iw7_spasc",     "iw7_spasc_mp",     "S-Ravage",    ShotgunLoopReload: true, HasBakedGrip: true),
        new("iw7_mod2187",   "iw7_mod2187_mp",   "M.2187"),
        new("iw7_sdfar",     "iw7_sdfar_mp",     "R3K",         IronReticle: true, HasBakedGrip: true),
        new("iw7_m1",        "iw7_m1_mp",        "DMR-1"),
        new("iw7_fhr",       "iw7_fhr_mp",       "FHR-40",      IronReticle: true, OpenBoltEmptyReload: true),
        new("iw7_lockon",    "iw7_lockon_mp",    "Spartan SA3", StaticReloadLauncher: true),
    ];

    public static readonly (string WeaponId, string Slug, string DisplayName)[] AllIw7Weapons =
    [
        ("iw7_m4_mp",         "iw7_m4",         "NV4"),
        ("iw7_sdfar_mp",      "iw7_sdfar",      "R3K"),
        ("iw7_ar57_mp",       "iw7_ar57",       "KBAR-32"),
        ("iw7_ake_mp",        "iw7_ake",        "Volk"),
        ("iw7_fmg_mp",        "iw7_fmg",        "Type-2"),
        ("iw7_arclassic_mp",  "iw7_arclassic",  "OSA"),
        ("iw7_vr_mp",         "iw7_vr",         "X-Eon"),
        ("iw7_gauss_mp",      "iw7_gauss",      "G-Rail"),
        ("iw7_rvn_mp",        "iw7_rvn",        "R-VN"),
        ("iw7_erad_mp",       "iw7_erad",       "Erad"),
        ("iw7_fhr_mp",        "iw7_fhr",        "FHR-40"),
        ("iw7_crb_mp",        "iw7_crb",        "Karma-45"),
        ("iw7_ripper_mp",     "iw7_ripper",     "RPR Evo"),
        ("iw7_ump45c_mp",     "iw7_ump45c",     "MacTav-45"),
        ("iw7_ump45_mp",      "iw7_ump45",      "HVR"),
        ("iw7_crdb_mp",       "iw7_crdb",       "VPR"),
        ("iw7_mp28_mp",       "iw7_mp28",       "Trencher"),
        ("iw7_tacburst_mp",   "iw7_tacburst",   "Raijin-EMX"),
        ("iw7_sdflmg_mp",     "iw7_sdflmg",     "R.A.W."),
        ("iw7_mauler_mp",     "iw7_mauler",     "Mauler"),
        ("iw7_lmg03_mp",      "iw7_lmg03",      "Titan"),
        ("iw7_minilmg_mp",    "iw7_minilmg",    "Auger"),
        ("iw7_unsalmg_mp",    "iw7_unsalmg",    "Atlas"),
        ("iw7_kbs_mp",        "iw7_kbs",        "KBS Longbow"),
        ("iw7_m8_mp",         "iw7_m8",         "EBR-800"),
        ("iw7_cheytacc_mp",   "iw7_cheytacc",   "TF-141"),
        ("iw7_cheytac_mp",    "iw7_cheytac",    "Widowmaker"),
        ("iw7_m1_mp",         "iw7_m1",         "DMR-1"),
        ("iw7_m1c_mp",        "iw7_m1c",        "M1"),
        ("iw7_ba50cal_mp",    "iw7_ba50cal",    "Trek-50"),
        ("iw7_longshot_mp",   "iw7_longshot",   "Proteus"),
        ("iw7_devastator_mp", "iw7_devastator", "Reaver"),
        ("iw7_sdfshotty_mp",  "iw7_sdfshotty",  "DCM-8"),
        ("iw7_sonic_mp",      "iw7_sonic",      "Banshee"),
        ("iw7_spasc_mp",      "iw7_spasc",      "S-Ravage"),
        ("iw7_spas_mp",       "iw7_spas",       "Rack-9"),
        ("iw7_mod2187_mp",    "iw7_mod2187",    "M.2187"),
        ("iw7_emc_mp",        "iw7_emc",        "EMC"),
        ("iw7_nrg_mp",        "iw7_nrg",        "Oni"),
        ("iw7_g18c_mp",       "iw7_g18c",       "Hornet"),
        ("iw7_g18_mp",        "iw7_g18",        "Kendall 44"),
        ("iw7_revolver_mp",   "iw7_revolver",   "Hailstorm"),
        ("iw7_udm45_mp",      "iw7_udm45",      "UDM"),
        ("iw7_mag_mp",        "iw7_mag",        "Stallion .44"),
        ("iw7_lockon_mp",     "iw7_lockon",     "Spartan SA3"),
        ("iw7_chargeshot_mp", "iw7_chargeshot", "P-LAW"),
        ("iw7_glprox_mp",     "iw7_glprox",     "Howitzer"),
        ("iw7_venomx_mp",     "iw7_venomx",     "Venom-X"),
    ];

    private static readonly Cw25PackPart[] FullPackCatalog =
    [
        new("sights",  "att_cod_reflex_base",          "tag_sight",    new(0, 0, 1.2f), "ReflexPos"),
        new("sights",  "att_cod_elosight",             "tag_sight",    new(0, 0, 1.1f), "EloPos"),
        new("sights",  "att_cod_phasetracker",         "tag_sight",    new(0, 0, 1.5f), "PhasePos"),
        new("sights",  "att_cod_thermalhybrid",        "tag_sight",    new(0, 0, 1.6f), "ThermalPos", new(0, 0.8f, 2.2f), -35f),
        new("sights",  "att_cod_acogdigital",          "tag_sight",    new(0, 0, 1.5f), "AcogPos"),
        new("sights",  "att_cod_acogdigital_sniper",   "tag_sight",    new(0, 0, 1.5f), "AcogSnprPos"),
        new("sights",  "att_cod_vmh",                  "tag_sight",    new(0, 0, 1.55f), "VmhPos"),
        new("sights",  "att_cod_vmh_noalt",            "tag_sight",    new(0, 0, 1.55f), "VmhNoaltPos"),
        new("sights",  "att_cod_dbl50_scope",          "tag_sight",    new(0, 0, 1.7f), "Dbl50Pos"),
        new("sights",  "att_cod_kbsniper_scope",       "tag_sight",    new(0, 0, 1.7f), "KbsPos"),
        new("sights",  "att_cod_m200_scope",           "tag_sight",    new(0, 0, 1.7f), "M200Pos"),
        new("sights",  "att_cod_m8garandscope",        "tag_sight",    new(0, 0, 1.7f), "M8Pos"),
        new("sights",  "att_cod_shotgun_sniper_scope", "tag_sight",    new(0, 0, 1.7f), "LongshotPos"),
        new("sights",  "att_cod_m1_legendary_scope",   "tag_sight",    new(0, 0, 1.7f), "M1ScopePos"),
        new("sights",  "att_cod_vr_rifle_scope_mp",    "tag_sight",    new(0, 0, 1.6f), "VrScopePos"),
        new("muzzles", "att_cod_suppressor_1",         "tag_silencer"),
        new("muzzles", "att_cod_suppressor_4",         "tag_silencer"),
        new("muzzles", "att_cod_suppressor_5",         "tag_silencer"),
        new("muzzles", "att_cod_suppressor_m1",        "tag_silencer"),
        new("muzzles", "att_cod_suppressor_energy_1",  "tag_silencer"),
        new("muzzles", "att_cod_crdb_silencer",        "tag_silencer"),
        new("grips",   "att_cod_foregrip_2",           "tag_grip"),
        new("grips",   "att_cod_foregrip_3",           "tag_grip"),
        new("grips",   "att_cod_foregrip_4",           "tag_grip"),
        new("grips",   "att_cod_ar57_foregrip",        "tag_grip"),
        new("grips",   "att_cod_sdfar_foregrip",       "tag_grip"),
    ];

    public static Cw25Weapon BuildWeapon(FixtureSpec spec, Cod20Stats? stats)
    {
        var codWeapon = stats?.Find(spec.StatsToken) ?? stats?.Find(spec.Slug);
        var sequences = new Dictionary<string, (int Frames, int? MagFrame, string Body)>(StringComparer.Ordinal)
        {
            ["idle"] = (60, null, ""),
            ["fire"] = (12, null, ""),
            ["fire_last"] = (12, null, ""),
            ["draw"] = (21, null, "{ event 5004 3 \"wfoly_plr_raise\" }"),
            ["holster"] = (18, null, "{ event 5004 2 \"wfoly_plr_drop\" }"),
        };

        if (spec.StaticReloadLauncher)
        {
            // No multi-frame reload: triggers two-stage holster -> draw reload.
            sequences["reload"] = (1, null, "");
        }
        else if (spec.SingleShotRechamber)
        {
            sequences["rechamber"] = (66, 38, "{ event 5004 10 \"wfoly_ba50_open\" }\n{ event 5004 36 \"wfoly_ba50_clipin\" }\n{ event 5004 52 \"wfoly_ba50_close\" }");
            sequences["rechamber_fast"] = (48, 28, "{ event 5004 26 \"wfoly_ba50_clipin\" }");
        }
        else if (spec.ShotgunLoopReload)
        {
            sequences["rechamber"] = (24, null, "{ event 5004 6 \"wfoly_spas_pump\" }");
            sequences["reload_start"] = (16, null, "{ event 5004 4 \"wfoly_spas_start\" }");
            sequences["reload_loop"] = (18, 10, "{ event 5004 10 \"wfoly_spas_shell_load\" }");
            sequences["reload_end"] = (24, null, "{ event 5004 12 \"wfoly_spas_pump\" }");
            if (spec.HasBakedGrip)
            {
                sequences["reload_start_grip"] = (16, null, "");
                sequences["reload_loop_grip"] = (18, 10, "");
                sequences["reload_end_grip"] = (24, null, "");
                sequences["rechamber_grip"] = (24, null, "");
            }
        }
        else
        {
            var emptyEvents = spec.OpenBoltEmptyReload
                ? "{ event 5004 5 \"wfoly_fhr_chamber_open\" }\n{ event 5004 14 \"wfoly_fhr_clipout\" }\n{ event 5004 42 \"wfoly_fhr_clipin\" }\n{ event 5004 64 \"wfoly_fhr_reload_end\" }"
                : "{ event 5004 12 \"wfoly_plr_clipout\" }\n{ event 5004 40 \"wfoly_plr_clipin\" }\n{ event 5004 54 \"wfoly_plr_chamber\" }\n{ event 5004 66 \"wfoly_plr_reload_end\" }";
            sequences["reload"] = (63, 40, "{ event 5004 12 \"wfoly_plr_clipout\" }\n{ event 5004 39 \"wfoly_plr_clipin\" }\n{ event 5004 58 \"wfoly_plr_reload_end\" }");
            sequences["reload_empty"] = (75, 42, emptyEvents);
            sequences["reload_fast"] = (45, 28, "{ event 5004 27 \"wfoly_plr_clipin\" }");
            sequences["reload_empty_fast"] = (54, 30, "{ event 5004 29 \"wfoly_plr_clipin\" }\n{ event 5004 40 \"wfoly_plr_bolt\" }");
            if (spec.Slug is "iw7_mod2187")
                sequences["rechamber"] = (24, null, "{ event 5004 7 \"wfoly_m2187_lever\" }");
        }

        if (spec.HasBakedGrip)
        {
            sequences["idle_grip"] = (60, null, "");
            sequences["fire_grip"] = (12, null, "");
            sequences["draw_grip"] = (21, null, "");
            sequences["holster_grip"] = (18, null, "");
            if (!spec.ShotgunLoopReload && !spec.SingleShotRechamber && !spec.StaticReloadLauncher)
            {
                sequences["reload_grip"] = (63, 40, "");
                sequences["reload_empty_grip"] = (75, 42, "");
            }
        }

        if (spec.IntegratedGl)
        {
            sequences["gl_idle"] = (60, null, "");
            sequences["gl_fire"] = (15, null, "");
            sequences["gl_reload"] = (69, 44, "{ event 5004 44 \"wfoly_gl_clipin\" }");
            sequences["gl_togrenade"] = (18, null, "");
            sequences["gl_fromgrenade"] = (18, null, "");
            sequences["gl_draw"] = (21, null, "");
            sequences["gl_holster"] = (18, null, "");
        }

        var pack = FilterPackForWeapon(codWeapon, spec.Slug);
        var gripPoses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (spec.HasBakedGrip)
            foreach (var gp in pack.Where(p => p.Category == "grips"))
                gripPoses[gp.Class] = "grip_vert_offset";

        var opticSights = pack
            .Where(p => p.AimKey is { Length: > 0 })
            .ToDictionary(p => p.AimKey!, _ => (new Vector3(-2.45f, -3.1f, 0.82f), new Vector3(0.2f, -0.1f, 0f)), StringComparer.Ordinal);

        var mounts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "tag_sight", "tag_silencer", "tag_grip" };
        var fire = new CodFireSet($"{spec.Slug}.fire", $"{spec.Slug}.fire_ads", $"{spec.Slug}.fire_sup", null, null, []);

        return new Cw25Weapon(
            Name: spec.Slug,
            ViewModel: $"models/weapons/v_{spec.Slug}.mdl",
            WorldModel: $"models/weapons/w_{spec.Slug}.mdl",
            IncludeHands: true,
            Groups: [],
            Sequences: sequences,
            Sight: (new Vector3(-2.5f, -3.2f, 1.05f), new Vector3(0.1f, 0f, 0f)),
            WmCenter: new Vector3(4.2f, 0f, 1.5f),
            PrintName: spec.PrintName,
            Sounds: null,
            Fire: fire,
            CodStats: codWeapon,
            PackParts: pack,
            Mounts: mounts,
            Category: "CW 2.5 - CoD IW7",
            GripPoses: gripPoses,
            OpticSights: opticSights,
            SightBodygroupIndex: 1,
            WmOffset: (new Vector3(4.5f, 1.1f, -1.8f), new Vector3(-8f, 0f, 180f)),
            ParticlePcf: "cod_cw25_muzzle.pcf",
            IronReticle: spec.IronReticle,
            IntegratedM203: spec.IntegratedGl,
            M203Sight: spec.IntegratedGl ? (new Vector3(-2.4f, -3.0f, 0.55f), Vector3.Zero) : null);
    }

    public static List<Cw25PackPart> FilterPackForWeapon(Cod20Stats.Weapon? codStats, string weaponName)
    {
        var inferred = QcProjectGenerator.InferAllowedPackClassesFromStats(codStats, weaponName);
        HashSet<string>? allowed = inferred;
        if (allowed is null && codStats?.AllowedViewModels is { Length: > 0 } avms)
            allowed = avms.Select(vm => "att_cod_" + vm.ToLowerInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var list = allowed is not null
            ? FullPackCatalog.Where(p => allowed.Contains(p.Class)).ToList()
            : FullPackCatalog.ToList();
        return QcProjectGenerator.NormalizeCw25MuzzleSelection(list, codStats, weaponName);
    }

    public static FixtureSpec SpecForMatrixWeapon(string weaponId, string slug, string displayName, Cod20Stats.Weapon? cod)
    {
        var cls = (cod?.WeapClass ?? "").ToLowerInvariant();
        var isLauncher = cls is "rocketlauncher" or "grenade";
        var singleShot = !isLauncher && (cod?.ClipSize == 1 || slug.Contains("ba50", StringComparison.OrdinalIgnoreCase));
        var loopShotgun = slug is "iw7_spasc" or "iw7_spas";
        var integratedGl = slug == "iw7_arclassic" || (cod?.Attachments?.Contains("glarclassic", StringComparer.OrdinalIgnoreCase) == true);
        var openBolt = slug is "iw7_fhr" or "iw7_unsalmg";
        return new FixtureSpec(
            Slug: slug,
            StatsToken: weaponId,
            PrintName: displayName,
            IronReticle: slug is "iw7_m4" or "iw7_sdfar" or "iw7_fhr" or "iw7_rvn" or "iw7_lmg03",
            IntegratedGl: integratedGl,
            SingleShotRechamber: singleShot,
            ShotgunLoopReload: loopShotgun,
            StaticReloadLauncher: isLauncher,
            OpenBoltEmptyReload: openBolt,
            HasBakedGrip: !isLauncher && cls != "pistol");
    }
}

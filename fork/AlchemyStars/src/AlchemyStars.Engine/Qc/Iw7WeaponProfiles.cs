namespace AlchemyStars.Engine;

internal enum Iw7Launcher
{
    None = 0,
    Rocket,
    Plasma,
    Bio,
    Grenade,
}

[Flags]
internal enum Iw7BoneRules
{
    None = 0,
    /// <summary>Trek-50 (iw7_ba50cal): single-shot rechamber sequence drives spare round / reload bone visibility.</summary>
    RechamberIsReload = 1 << 0,
    /// <summary>Oni (iw7_nrg): swaps j_mag1 (stowed reload cell) and j_mag2 (active cell).</summary>
    SwapMagBones = 1 << 1,
    /// <summary>S-Ravage / Rack-9 (iw7_spasc / iw7_spas): j_shell is only visible while reloading.</summary>
    ShellOnReloadOnly = 1 << 2,
    /// <summary>DMR-1 (iw7_m1): j_clip stays visible until the final round is fired.</summary>
    EnBlocClip = 1 << 3,
}

/// <summary>
/// Per-weapon domain profile for Infinite Warfare (IW7 / CoD 13) weapons.
/// Replaces scattered weapon-name substring heuristics across C# generators and the Garry's Mod Lua runtime.
/// Null / false fields defer to <see cref="Cod20Stats.Weapon"/> and generic weapon-class rules.
/// </summary>
internal sealed record Iw7WeaponProfile(
    string Id,
    bool? Energy = null,
    bool TreatAsSmg = false,
    bool TreatAsLmg = false,
    bool Revolver = false,
    bool EnBloc = false,
    bool TubeFed = false,
    bool LongshotHybrid = false,
    bool IntegratedGl = false,
    bool FactoryScopeDefault = false,
    bool MarksmanPerk = false,
    Iw7Launcher Launcher = Iw7Launcher.None,
    (int Velocity, float Drag)? Ballistics = null,
    string? Suppressor = null,
    string? Foregrip = null,
    string? FactoryScope = null,
    Iw7BoneRules Bones = Iw7BoneRules.None);

internal static class Iw7WeaponProfiles
{
    private static readonly string[] ModeSuffixes = ["_mp", "_mpl", "_mpr", "_sp", "_cp"];

    private static readonly Dictionary<string, string> IdAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["model2187"] = "mod2187",
        ["lmg_03"] = "lmg03",
        ["dev"] = "devastator",
    };

    /// <summary>
    /// Normalizes a CoD IW7 weapon identifier (<c>"iw7_m1c_mp"</c>, <c>"iw7_m1c"</c>, <c>"cw_iw7_m1c"</c>) to its canonical
    /// short key (<c>"m1c"</c>). Returns <c>null</c> for non-<c>iw7_</c> names; never performs substring matching.
    /// </summary>
    public static string? NormalizeId(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var s = name.Trim().ToLowerInvariant();
        if (s.StartsWith("cw_", StringComparison.Ordinal))
            s = s[3..];
        if (!s.StartsWith("iw7_", StringComparison.Ordinal))
            return null;
        s = s[4..];
        foreach (var suffix in ModeSuffixes)
        {
            if (s.Length > suffix.Length && s.EndsWith(suffix, StringComparison.Ordinal))
            {
                s = s[..^suffix.Length];
                break;
            }
        }
        return IdAliases.GetValueOrDefault(s, s);
    }

    public static Iw7WeaponProfile? Find(string? normalizedId) =>
        normalizedId is not null && Table.TryGetValue(normalizedId, out var profile) ? profile : null;

    public static Iw7WeaponProfile? Resolve(string? statsName, string? weaponName) =>
        Find(NormalizeId(statsName)) ?? Find(NormalizeId(weaponName));

    public static IReadOnlyDictionary<string, Iw7WeaponProfile> All => Table;

    private static readonly Dictionary<string, Iw7WeaponProfile> Table = new(StringComparer.OrdinalIgnoreCase)
    {
        // Assault Rifles (9)
        ["m4"]         = new("m4"),                                                                                                 // NV4
        ["sdfar"]      = new("sdfar",      Energy: true, Foregrip: "att_cod_sdfar_foregrip"),                                       // R3K
        ["ar57"]       = new("ar57",       Ballistics: (715, 0.000048f), Foregrip: "att_cod_ar57_foregrip"),                        // KBAR-32
        ["ake"]        = new("ake",        Energy: true),                                                                           // Volk
        ["fmg"]        = new("fmg",        Energy: true),                                                                           // Type-2
        ["arclassic"]  = new("arclassic",  IntegratedGl: true),                                                                     // OSA (integrated M203 UGBL)
        ["vr"]         = new("vr",         Energy: true, FactoryScopeDefault: true, FactoryScope: "att_cod_vr_rifle_scope_mp"),     // X-Eon
        ["gauss"]      = new("gauss",      Ballistics: (1520, 0.000006f)),                                                          // G-Rail
        ["rvn"]        = new("rvn",        Energy: true, TreatAsSmg: true),                                                         // R-VN (compact 2-burst energy bullpup)

        // Submachine Guns (9)
        ["erad"]       = new("erad",       Energy: true),                                                                           // Erad
        ["fhr"]        = new("fhr",        Ballistics: (715, 0.000048f)),                                                           // FHR-40
        ["crb"]        = new("crb"),                                                                                                // Karma-45
        ["ripper"]     = new("ripper"),                                                                                             // RPR Evo
        ["ump45c"]     = new("ump45c"),                                                                                             // MacTav-45
        ["ump45"]      = new("ump45"),                                                                                              // HVR
        ["crdb"]       = new("crdb",       Suppressor: "att_cod_crdb_silencer"),                                                    // VPR
        ["mp28"]       = new("mp28"),                                                                                               // Trencher
        ["tacburst"]   = new("tacburst"),                                                                                           // Raijin-EMX

        // Light Machine Guns (5)
        ["sdflmg"]     = new("sdflmg",     Energy: true, TreatAsLmg: true),                                                         // R.A.W.
        ["mauler"]     = new("mauler",     TreatAsLmg: true),                                                                       // Mauler
        ["lmg03"]      = new("lmg03",      Energy: true, TreatAsLmg: true),                                                         // Titan
        ["minilmg"]    = new("minilmg",    TreatAsLmg: true),                                                                       // Auger
        ["unsalmg"]    = new("unsalmg",    TreatAsLmg: true),                                                                       // Atlas

        // Snipers & Marksman Rifles (8)
        ["kbs"]        = new("kbs",        FactoryScope: "att_cod_kbsniper_scope"),                                                 // KBS Longbow
        ["m8"]         = new("m8",         Energy: true, FactoryScope: "att_cod_m8garandscope"),                                    // EBR-800
        ["cheytacc"]   = new("cheytacc",   FactoryScope: "att_cod_m200_scope"),                                                     // TF-141
        ["cheytac"]    = new("cheytac",    FactoryScope: "att_cod_m200_scope"),                                                     // Widowmaker
        // Note: DMR-1 (m1) and M1 (m1c) both inherit en-bloc chambering/ballistics and M1 suppressor/scope per legacy iw7_m1 rules;
        // only DMR-1 (cw_iw7_m1) carries the standalone j_clip bone rule in the viewmodel runtime.
        ["m1"]         = new("m1",         EnBloc: true, Suppressor: "att_cod_suppressor_m1",
                                           FactoryScope: "att_cod_m1_legendary_scope", Bones: Iw7BoneRules.EnBlocClip),             // DMR-1
        ["m1c"]        = new("m1c",        EnBloc: true, MarksmanPerk: true, Suppressor: "att_cod_suppressor_m1",
                                           FactoryScope: "att_cod_m1_legendary_scope"),                                             // M1
        ["ba50cal"]    = new("ba50cal",    FactoryScope: "att_cod_dbl50_scope", Bones: Iw7BoneRules.RechamberIsReload),             // Trek-50
        ["longshot"]   = new("longshot",   LongshotHybrid: true, FactoryScope: "att_cod_shotgun_sniper_scope"),                     // Proteus

        // Shotguns (6)
        ["devastator"] = new("devastator"),                                                                                         // Reaver
        ["sdfshotty"]  = new("sdfshotty",  Energy: true),                                                                           // DCM-8
        ["sonic"]      = new("sonic",      Energy: true),                                                                           // Banshee
        ["spasc"]      = new("spasc",      Bones: Iw7BoneRules.ShellOnReloadOnly),                                                  // S-Ravage
        ["spas"]       = new("spas",       Bones: Iw7BoneRules.ShellOnReloadOnly),                                                  // Rack-9
        ["mod2187"]    = new("mod2187",    TubeFed: true),                                                                          // M.2187

        // Pistols (7)
        ["emc"]        = new("emc",        Energy: true),                                                                           // EMC
        ["nrg"]        = new("nrg",        Energy: true, Bones: Iw7BoneRules.SwapMagBones),                                         // Oni
        ["g18c"]       = new("g18c"),                                                                                               // Hornet
        ["g18"]        = new("g18"),                                                                                                // Kendall 44
        ["revolver"]   = new("revolver",   Revolver: true),                                                                         // Hailstorm
        ["udm45"]      = new("udm45",      Ballistics: (455, 0.000078f)),                                                           // UDM
        ["mag"]        = new("mag",        Revolver: true),                                                                         // Stallion .44

        // Launchers (4)
        ["lockon"]     = new("lockon",     Launcher: Iw7Launcher.Rocket),                                                           // Spartan SA3
        ["chargeshot"] = new("chargeshot", Launcher: Iw7Launcher.Plasma),                                                           // P-LAW
        ["glprox"]     = new("glprox",     Launcher: Iw7Launcher.Grenade),                                                          // Howitzer
        ["venomx"]     = new("venomx",     Launcher: Iw7Launcher.Bio),                                                              // Venom-X
    };
}

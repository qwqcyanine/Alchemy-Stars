namespace AlchemyStars.Engine;

internal enum Iw7Launcher
{
    None = 0,
    Rocket,
    Plasma,
    Bio,
    Grenade,
}

internal enum Iw7AltModeKind
{
    None = 0,
    /// <summary>RPR Evo (iw7_ripper): 900 RPM SMG &lt;-&gt; slower high-damage Assault Rifle (scope_on / scope_off + *_ar sequences).</summary>
    RipperAr,
    /// <summary>EBR-800 (iw7_m8): Semi-auto Energy Sniper &lt;-&gt; Full-auto Energy Assault Rifle (ar_toggle_on / ar_toggle_off).</summary>
    EbrAr,
    /// <summary>Type-2 (iw7_fmg): Energy Assault Rifle &lt;-&gt; Dual Akimbo Machine Pistols (live [E + RMB] split/combine).</summary>
    AkimboSplit,
    /// <summary>R-VN (iw7_rvn): 2-Burst Energy Rifle &lt;-&gt; Dual Akimbo Shock-Melee Batons (live [E + RMB] split/combine).</summary>
    AkimboMelee,
    /// <summary>Proteus (iw7_longshot): Sniper Mode (hip buckshot + ADS sniper slug) &lt;-&gt; Dedicated Shotgun Mode (*_shotty sequences).</summary>
    ProteusShotgun,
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
    bool AdsCharge = false,
    bool AkimboAttachment = false,
    Iw7AltModeKind AltMode = Iw7AltModeKind.None,
    Iw7Launcher Launcher = Iw7Launcher.None,
    (int Velocity, float Drag)? Ballistics = null,
    string? Suppressor = null,
    string? Foregrip = null,
    string? FactoryScope = null,
    Iw7BoneRules Bones = Iw7BoneRules.None,
    bool HideSightBlank = false,
    bool IronReticle = false,
    string? RotaryBarrelBone = null);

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
        ["ar57"]       = new("ar57",       IronReticle: true, Ballistics: (715, 0.000048f), Foregrip: "att_cod_ar57_foregrip"),      // KBAR-32
        ["ake"]        = new("ake",        Energy: true),                                                                           // Volk
        ["fmg"]        = new("fmg",        Energy: true, IronReticle: true, AltMode: Iw7AltModeKind.AkimboSplit),                   // Type-2 (live AR <-> Akimbo SMGs)
        ["arclassic"]  = new("arclassic",  IntegratedGl: true, HideSightBlank: true),                                               // OSA (integrated M203 UGBL; folded sight blocks optics)
        ["vr"]         = new("vr",         Energy: true, FactoryScopeDefault: true, FactoryScope: "att_cod_vr_rifle_scope_mp"),     // X-Eon
        ["gauss"]      = new("gauss",      AdsCharge: true, Ballistics: (1520, 0.000006f)),                                         // G-Rail (ADS railgun auto-charge)
        ["rvn"]        = new("rvn",        Energy: true, TreatAsSmg: true, AltMode: Iw7AltModeKind.AkimboMelee),                    // R-VN (live 2-burst <-> Akimbo Taser)

        // Submachine Guns (9)
        ["erad"]       = new("erad",       Energy: true, IronReticle: true),                                                        // Erad
        ["fhr"]        = new("fhr",        Ballistics: (715, 0.000048f)),                                                           // FHR-40
        ["crb"]        = new("crb"),                                                                                                // Karma-45
        ["ripper"]     = new("ripper",     AltMode: Iw7AltModeKind.RipperAr),                                                       // RPR Evo (live SMG <-> AR)
        ["ump45c"]     = new("ump45c"),                                                                                             // MacTav-45
        ["ump45"]      = new("ump45"),                                                                                              // HVR
        ["crdb"]       = new("crdb",       Suppressor: "att_cod_crdb_silencer"),                                                    // VPR
        ["mp28"]       = new("mp28"),                                                                                               // Trencher
        ["tacburst"]   = new("tacburst"),                                                                                           // Raijin-EMX

        // Light Machine Guns (5)
        ["sdflmg"]     = new("sdflmg",     Energy: true, TreatAsLmg: true),                                                         // R.A.W.
        ["mauler"]     = new("mauler",     TreatAsLmg: true),                                                                       // Mauler
        ["lmg03"]      = new("lmg03",      Energy: true, TreatAsLmg: true),                                                         // Titan
        ["minilmg"]    = new("minilmg",    TreatAsLmg: true, RotaryBarrelBone: "j_barrel"),                                         // Auger
        ["unsalmg"]    = new("unsalmg",    TreatAsLmg: true),                                                                       // Atlas

        // Snipers & Marksman Rifles (8)
        ["kbs"]        = new("kbs",        FactoryScope: "att_cod_kbsniper_scope"),                                                 // KBS Longbow
        ["m8"]         = new("m8",         Energy: true, AltMode: Iw7AltModeKind.EbrAr, FactoryScope: "att_cod_m8garandscope"),     // EBR-800 (live Sniper <-> AR)
        ["cheytacc"]   = new("cheytacc",   FactoryScope: "att_cod_m200_scope"),                                                     // TF-141
        ["cheytac"]    = new("cheytac",    FactoryScope: "att_cod_m200_scope"),                                                     // Widowmaker
        ["m1"]         = new("m1",         EnBloc: true, Suppressor: "att_cod_suppressor_m1",
                                           FactoryScope: "att_cod_m1_legendary_scope", Bones: Iw7BoneRules.EnBlocClip),             // DMR-1
        ["m1c"]        = new("m1c",        EnBloc: true, MarksmanPerk: true, Suppressor: "att_cod_suppressor_m1",
                                           FactoryScope: "att_cod_m1_legendary_scope"),                                             // M1
        ["ba50cal"]    = new("ba50cal",    FactoryScope: "att_cod_dbl50_scope", Bones: Iw7BoneRules.RechamberIsReload),             // Trek-50
        ["longshot"]   = new("longshot",   LongshotHybrid: true, AltMode: Iw7AltModeKind.ProteusShotgun,
                                           FactoryScope: "att_cod_shotgun_sniper_scope"),                                           // Proteus (live Sniper <-> Shotgun)

        // Shotguns (6)
        ["devastator"] = new("devastator"),                                                                                         // Reaver
        ["sdfshotty"]  = new("sdfshotty",  Energy: true),                                                                           // DCM-8
        ["sonic"]      = new("sonic",      Energy: true),                                                                           // Banshee
        ["spasc"]      = new("spasc",      Bones: Iw7BoneRules.ShellOnReloadOnly),                                                  // S-Ravage
        ["spas"]       = new("spas",       Bones: Iw7BoneRules.ShellOnReloadOnly),                                                  // Rack-9
        ["mod2187"]    = new("mod2187",    TubeFed: true, AkimboAttachment: true),                                                  // M.2187 (Akimbo lever shotguns)

        // Pistols (7)
        ["emc"]        = new("emc",        Energy: true, AkimboAttachment: true),                                                   // EMC
        ["nrg"]        = new("nrg",        Energy: true, AkimboAttachment: true, Bones: Iw7BoneRules.SwapMagBones),                 // Oni
        ["g18c"]       = new("g18c",       AkimboAttachment: true),                                                                 // Hornet
        ["g18"]        = new("g18",        AkimboAttachment: true),                                                                 // Kendall 44
        ["revolver"]   = new("revolver",   Revolver: true, AkimboAttachment: true),                                                 // Hailstorm
        ["udm45"]      = new("udm45",      AkimboAttachment: true, IronReticle: true, Ballistics: (455, 0.000078f)),                // UDM
        ["mag"]        = new("mag",        Revolver: true, AkimboAttachment: true),                                                 // Stallion .44

        // Launchers (4)
        ["lockon"]     = new("lockon",     Launcher: Iw7Launcher.Rocket),                                                           // Spartan SA3
        ["chargeshot"] = new("chargeshot", Launcher: Iw7Launcher.Plasma, IronReticle: true),                                        // P-LAW
        ["glprox"]     = new("glprox",     Launcher: Iw7Launcher.Grenade),                                                          // Howitzer
        ["venomx"]     = new("venomx",     Launcher: Iw7Launcher.Bio),                                                              // Venom-X
    };
}

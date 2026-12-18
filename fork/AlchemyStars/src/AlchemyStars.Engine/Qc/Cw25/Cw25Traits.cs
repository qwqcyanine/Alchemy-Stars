namespace AlchemyStars.Engine;

/// <summary>
/// Consolidated weapon classification and gameplay traits for CW 2.5 generation.
/// Combines <see cref="Cod20Stats.Weapon"/>, <see cref="Iw7WeaponProfile"/>, and generic legacy CoD naming tokens
/// (<c>_sh_</c>, <c>_pi_</c>, <c>_sn_</c>, <c>_sm_</c>, <c>_la_</c>) into one single source of truth.
/// </summary>
internal sealed record Cw25Traits(
    bool IsIw7,
    bool IsLauncher,
    bool IsRocketLauncher,
    bool IsGrenadeLauncher,
    bool IsPlasmaLauncher,
    bool IsBioLauncher,
    string LauncherKind,
    bool IsShotgun,
    bool IsPistol,
    bool IsSniper,
    bool IsSmg,
    bool IsLmg,
    bool IsEnergy,
    bool IsRevolver,
    bool IsEnBloc,
    bool IsTubeFed,
    bool IsLongshotHybrid,
    bool WantsFactoryScope,
    bool MarksmanPerk,
    bool AdsCharge,
    bool AkimboAttachment,
    Iw7AltModeKind AltMode,
    Iw7BoneRules BoneRules,
    Iw7WeaponProfile? Profile)
{
    public static Cw25Traits Resolve(Cod20Stats.Weapon? stats, string weaponName, string ammoType)
    {
        var profile = Iw7WeaponProfiles.Resolve(stats?.Name, weaponName);
        var weapClass = (stats?.WeapClass ?? "").ToLowerInvariant();
        var isIw7 = profile is not null
            || stats?.Name.StartsWith("iw7_", StringComparison.OrdinalIgnoreCase) == true
            || weaponName.StartsWith("iw7_", StringComparison.OrdinalIgnoreCase);

        var launcher = profile is { Launcher: not Iw7Launcher.None and var pl }
            ? pl
            : weapClass == "grenade"
                ? Iw7Launcher.Grenade
                : (weapClass == "rocketlauncher" || HasGenericToken(profile, weapClass, weaponName, "_la_"))
                    ? Iw7Launcher.Rocket
                    : Iw7Launcher.None;

        var isLauncher = launcher != Iw7Launcher.None;
        var isRocketLauncher = launcher is Iw7Launcher.Rocket or Iw7Launcher.Plasma;
        var isGrenadeLauncher = launcher is Iw7Launcher.Grenade or Iw7Launcher.Bio;
        var isPlasmaLauncher = launcher == Iw7Launcher.Plasma;
        var isBioLauncher = launcher == Iw7Launcher.Bio;
        var launcherKind = launcher switch
        {
            Iw7Launcher.Plasma => "plasma",
            Iw7Launcher.Bio => "bio",
            Iw7Launcher.Grenade => "grenade",
            _ => "rocket",
        };

        var isLongshotHybrid = profile?.LongshotHybrid == true;
        var isShotgun = !isLauncher && !isLongshotHybrid
            && (ammoType == "12 Gauge" || weapClass == "spread" || HasGenericToken(profile, weapClass, weaponName, "_sh_"));
        var isPistol = !isLauncher
            && (weapClass == "pistol" || HasGenericToken(profile, weapClass, weaponName, "_pi_", "pistol"));
        var isSniper = !isLauncher
            && (isLongshotHybrid || weapClass == "sniper" || HasGenericToken(profile, weapClass, weaponName, "_sn_"));
        var isSmg = !isLauncher
            && (weapClass == "smg" || profile?.TreatAsSmg == true || HasGenericToken(profile, weapClass, weaponName, "_sm_"));
        var isLmg = weapClass == "mg" || profile?.TreatAsLmg == true || HasGenericToken(profile, weapClass, weaponName, "_lmg_", "lmg");
        var isEnergy = IsEnergyWeapon(stats, profile);
        var isRevolver = profile?.Revolver == true || HasGenericToken(profile, weapClass, weaponName, "revolver");
        var isEnBloc = profile?.EnBloc == true;
        var isTubeFed = profile?.TubeFed == true;
        var wantsFactoryScope = isSniper || profile?.FactoryScopeDefault == true;
        var marksmanPerk = weapClass == "sniper" || profile?.MarksmanPerk == true;
        var adsCharge = profile?.AdsCharge == true;
        var akimboAttachment = profile?.AkimboAttachment == true
            || (profile is null && stats?.Attachments?.Any(a => a.Contains("akimbo", StringComparison.OrdinalIgnoreCase)) == true);
        var altMode = profile?.AltMode ?? Iw7AltModeKind.None;
        var boneRules = profile?.Bones ?? Iw7BoneRules.None;

        return new Cw25Traits(
            IsIw7: isIw7,
            IsLauncher: isLauncher,
            IsRocketLauncher: isRocketLauncher,
            IsGrenadeLauncher: isGrenadeLauncher,
            IsPlasmaLauncher: isPlasmaLauncher,
            IsBioLauncher: isBioLauncher,
            LauncherKind: launcherKind,
            IsShotgun: isShotgun,
            IsPistol: isPistol,
            IsSniper: isSniper,
            IsSmg: isSmg,
            IsLmg: isLmg,
            IsEnergy: isEnergy,
            IsRevolver: isRevolver,
            IsEnBloc: isEnBloc,
            IsTubeFed: isTubeFed,
            IsLongshotHybrid: isLongshotHybrid,
            WantsFactoryScope: wantsFactoryScope,
            MarksmanPerk: marksmanPerk,
            AdsCharge: adsCharge,
            AkimboAttachment: akimboAttachment,
            AltMode: altMode,
            BoneRules: boneRules,
            Profile: profile);
    }

    public static bool IsEnergyWeapon(Cod20Stats.Weapon? cod, Iw7WeaponProfile? profile) =>
        profile?.Energy ?? (cod is not null && (
            cod.PenetrateType == 5
            || cod.AllowedViewModels?.Any(vm => vm.Contains("suppressor_energy", StringComparison.OrdinalIgnoreCase)) == true
            || cod.Attachments?.Any(a =>
                a.Contains("reflect", StringComparison.OrdinalIgnoreCase)
                || a.Contains("fusion", StringComparison.OrdinalIgnoreCase)) == true));

    public static string PickPreferredSuppressor(string? weapClass, bool isEnergy, Iw7WeaponProfile? profile)
    {
        if (profile?.Suppressor is { } custom) return custom;
        if (isEnergy) return "att_cod_suppressor_energy_1";
        var cls = (weapClass ?? "").ToLowerInvariant();
        if (cls == "pistol") return "att_cod_suppressor_1";
        if (cls is "smg" or "spread") return "att_cod_suppressor_5";
        return "att_cod_suppressor_4";
    }

    public static string PickPreferredForegrip(string? weapClass, Iw7WeaponProfile? profile)
    {
        if (profile?.Foregrip is { } custom) return custom;
        var cls = (weapClass ?? "").ToLowerInvariant();
        return cls is "smg" or "spread" ? "att_cod_foregrip_3"
            : cls == "mg" ? "att_cod_foregrip_4"
            : "att_cod_foregrip_2";
    }

    public (int Velocity, float Drag) ResolveBallistics()
    {
        if (IsLauncher) return (0, 0f);
        if (IsEnergy) return IsSniper ? (1480, 0.000005f) : IsShotgun ? (960, 0.000018f) : (IsSmg || IsPistol) ? (1180, 0.000008f) : (1320, 0.000006f);
        if (Profile?.Ballistics is { } custom) return custom;
        if (IsSniper && !IsEnBloc) return (960, 0.000022f);
        if (IsEnBloc) return (865, 0.000028f);
        if (IsShotgun) return (420, 0.00014f);
        if (IsSmg) return (465, 0.000072f);
        if (IsPistol) return IsRevolver ? (455, 0.000078f) : (415, 0.000085f);
        if (IsLmg) return (880, 0.000035f);
        return (915, 0.000034f);
    }

    public static bool HasGenericToken(Iw7WeaponProfile? profile, string weapClass, string weaponName, params string[] tokens)
    {
        if (profile is not null || weapClass.Length > 0) return false;
        foreach (var t in tokens)
            if (weaponName.Contains(t, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }
}

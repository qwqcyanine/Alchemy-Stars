using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AlchemyStars.Engine;

namespace AlchemyStars.Avalonia;

public sealed class LegacyCodWeaponEntry : ObservableModel
{
    private bool isSelected;
    private bool isInstalled;
    private bool isCached;
    private bool isChinese = true;

    public required string WeaponId { get; init; }
    public required string Slug { get; init; }
    public required string DisplayName { get; init; }
    public required string SubCategory { get; init; }
    public int ClipSize { get; init; }
    public float Rpm { get; init; }
    public string FastFileName { get; init; } = string.Empty;

    public bool IsSelected
    {
        get => isSelected;
        set => SetProperty(ref isSelected, value);
    }

    public bool IsInstalled
    {
        get => isInstalled;
        set
        {
            if (SetProperty(ref isInstalled, value))
                RaisePropertyChanged(nameof(StatusLabel));
        }
    }

    public bool IsCached
    {
        get => isCached;
        set
        {
            if (SetProperty(ref isCached, value))
                RaisePropertyChanged(nameof(StatusLabel));
        }
    }

    public void SetLanguage(bool chinese)
    {
        if (isChinese == chinese) return;
        isChinese = chinese;
        RaisePropertyChanged(nameof(StatusLabel));
        RaisePropertyChanged(nameof(SummaryLine));
    }

    public string StatusLabel => IsInstalled
        ? (isChinese ? "已安装" : "Installed")
        : IsCached ? (isChinese ? "已缓存" : "Cached") : "";

    public string SummaryLine => isChinese
        ? $"{DisplayName}  ({WeaponId} · {SubCategory} · {ClipSize}发 · {Rpm:0} RPM)"
        : $"{DisplayName}  ({WeaponId} · {SubCategory} · {ClipSize} rds · {Rpm:0} RPM)";
}

public sealed record LegacyEnvironmentInfo(
    string ToolsRoot,
    string ExportsIw7Dir,
    string SalukiCliExe,
    string Iw7GameDir,
    string StudioMdlExe,
    string DefaultAddonOutput)
{
    public string GmodAddonsDir => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(DefaultAddonOutput)) ?? DefaultAddonOutput;
    public bool HasSalukiCli => File.Exists(SalukiCliExe);
    public bool HasIw7Game => Directory.Exists(Iw7GameDir);
    public bool HasExports => Directory.Exists(ExportsIw7Dir);
    public bool HasStudioMdl => File.Exists(StudioMdlExe);
}

public sealed record Cw25AddonPackInfo(string SubCategory, string FolderSuffix, string TitleSuffix);

public sealed record LegacyWeaponBundleManifest(
    string WeaponId,
    string HandsCast,
    string WeaponCast,
    string AnimationsDir,
    string SoundsDir,
    string SharedAttachmentsDir,
    int NewAttachments);

public sealed record LegacyFolderAutoFillResult(
    string? HandsFile,
    string? WeaponFile,
    IReadOnlyList<string> Attachments,
    string? AnimationsFolder,
    string? SoundsFolder,
    string? StatsFolder,
    string? AttachmentSource,
    string? IconFolder,
    string? ReticleFolder);

internal static partial class LegacyCodTurnkeyService
{
    private static readonly Dictionary<string, string> AuthoritativeIw7Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["iw7_m4_mp"] = "NV4",
        ["iw7_sdfar_mp"] = "R3K",
        ["iw7_ar57_mp"] = "KBAR-32",
        ["iw7_ake_mp"] = "Volk",
        ["iw7_fmg_mp"] = "Type-2",
        ["iw7_arclassic_mp"] = "OSA",
        ["iw7_vr_mp"] = "X-Eon",
        ["iw7_gauss_mp"] = "G-Rail",
        ["iw7_rvn_mp"] = "R-VN",
        ["iw7_erad_mp"] = "Erad",
        ["iw7_fhr_mp"] = "FHR-40",
        ["iw7_crb_mp"] = "Karma-45",
        ["iw7_ripper_mp"] = "RPR Evo",
        ["iw7_ump45c_mp"] = "MacTav-45",
        ["iw7_ump45_mp"] = "HVR",
        ["iw7_crdb_mp"] = "VPR",
        ["iw7_mp28_mp"] = "Trencher",
        ["iw7_tacburst_mp"] = "Raijin-EMX",
        ["iw7_sdflmg_mp"] = "R.A.W.",
        ["iw7_mauler_mp"] = "Mauler",
        ["iw7_lmg03_mp"] = "Titan",
        ["iw7_minilmg_mp"] = "Auger",
        ["iw7_unsalmg_mp"] = "Atlas",
        ["iw7_kbs_mp"] = "KBS Longbow",
        ["iw7_m8_mp"] = "EBR-800",
        ["iw7_cheytacc_mp"] = "TF-141",
        ["iw7_cheytac_mp"] = "Widowmaker",
        ["iw7_m1_mp"] = "DMR-1",
        ["iw7_m1c_mp"] = "M1",
        ["iw7_ba50cal_mp"] = "Trek-50",
        ["iw7_longshot_mp"] = "Proteus",
        ["iw7_devastator_mp"] = "Reaver",
        ["iw7_sdfshotty_mp"] = "DCM-8",
        ["iw7_sonic_mp"] = "Banshee",
        ["iw7_spasc_mp"] = "S-Ravage",
        ["iw7_spas_mp"] = "Rack-9",
        ["iw7_mod2187_mp"] = "M.2187",
        ["iw7_emc_mp"] = "EMC",
        ["iw7_nrg_mp"] = "Oni",
        ["iw7_g18c_mp"] = "Hornet",
        ["iw7_g18_mp"] = "Kendall 44",
        ["iw7_revolver_mp"] = "Hailstorm",
        ["iw7_udm45_mp"] = "UDM",
        ["iw7_mag_mp"] = "Stallion .44",
        ["iw7_lockon_mp"] = "Spartan SA3",
        ["iw7_chargeshot_mp"] = "P-LAW",
        ["iw7_glprox_mp"] = "Howitzer",
        ["iw7_venomx_mp"] = "Venom-X",
    };

    private static readonly Dictionary<string, string> FastFileAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["iw7_devastator"] = "mp_weapon_view_iw7_dev_tr",
        ["iw7_model2187"] = "mp_weapon_view_iw7_mod2187_tr",
        ["iw7_mod2187"] = "mp_weapon_view_iw7_mod2187_tr",
        ["iw7_lmg_03"] = "mp_weapon_view_iw7_lmg03_tr",
    };

    private static readonly HashSet<string> ValidClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "rifle", "smg", "mg", "sniper", "spread", "pistol", "rocketlauncher", "grenade",
    };

    public static LegacyEnvironmentInfo DetectEnvironment()
    {
        string[] toolRoots = [@"D:\Call_of_Duty_Tools", @"C:\Call_of_Duty_Tools"];
        var toolsRoot = toolRoots.FirstOrDefault(Directory.Exists) ?? toolRoots[0];
        var exportsIw7 = Path.Combine(toolsRoot, "exports_iw7");

        string[] salukiCandidates =
        [
            Path.Combine(toolsRoot, "saluki-cli", "bin", "Release", "net10.0", "SalukiCli.exe"),
            Path.Combine(toolsRoot, "saluki-cli", "bin", "Debug", "net10.0", "SalukiCli.exe"),
        ];
        var salukiCli = salukiCandidates.FirstOrDefault(File.Exists) ?? salukiCandidates[0];

        string[] iw7Candidates =
        [
            @"D:\SteamLibrary\steamapps\common\Call of Duty - Infinite Warfare",
            @"C:\Program Files (x86)\Steam\steamapps\common\Call of Duty - Infinite Warfare",
        ];
        var iw7Game = iw7Candidates.FirstOrDefault(Directory.Exists) ?? iw7Candidates[0];

        string[] gmodRoots =
        [
            @"D:\SteamLibrary\steamapps\common\GarrysMod",
            @"C:\Program Files (x86)\Steam\steamapps\common\GarrysMod",
        ];
        var gmodRoot = gmodRoots.FirstOrDefault(Directory.Exists) ?? gmodRoots[0];
        var studioWin64 = Path.Combine(gmodRoot, "bin", "win64", "studiomdl.exe");
        var studioWin32 = Path.Combine(gmodRoot, "bin", "studiomdl.exe");
        var studioMdl = File.Exists(studioWin64) ? studioWin64 : (File.Exists(studioWin32) ? studioWin32 : studioWin64);
        var defaultAddon = Path.Combine(gmodRoot, "garrysmod", "addons", "cw25_cod13_test");

        return new(toolsRoot, exportsIw7, salukiCli, iw7Game, studioMdl, defaultAddon);
    }

    public static string? ResolveStatsDirectory(string exportsIw7Dir)
    {
        var legacy = Path.Combine(exportsIw7Dir, "iw7_stats");
        var full = Path.Combine(exportsIw7Dir, "iw7_stats_full");
        static bool HasAllowedViewModels(string dir)
        {
            var file = Path.Combine(dir, "iw7_weapons.json");
            return File.Exists(file) && File.ReadAllText(file).Contains("\"allowed_view_models\"", StringComparison.Ordinal);
        }

        if (HasAllowedViewModels(legacy)) return legacy;
        if (HasAllowedViewModels(full)) return full;
        if (File.Exists(Path.Combine(legacy, "iw7_weapons.json"))) return legacy;
        if (File.Exists(Path.Combine(full, "iw7_weapons.json"))) return full;
        return Directory.Exists(legacy) ? legacy : (Directory.Exists(full) ? full : null);
    }

    public static readonly Cw25AddonPackInfo SharedPackInfo = new("Shared", "shared", "Shared Content");

    private static readonly Cw25AddonPackInfo[] WeaponPackTable =
    [
        new("Assault Rifles", "assault_rifles", "Assault Rifles"),
        new("Submachine Guns", "smgs", "SMGs"),
        new("Light Machine Guns", "lmgs", "LMGs"),
        new("Sniper Rifles", "sniper_rifles", "Sniper Rifles"),
        new("Shotguns", "shotguns", "Shotguns"),
        new("Pistols", "pistols", "Pistols"),
        new("Launchers", "launchers", "Launchers"),
    ];

    public static Cw25AddonPackInfo ResolvePackInfo(string? subCategory)
    {
        var norm = (subCategory ?? "").Trim().ToLowerInvariant();
        return norm switch
        {
            "assault rifles" or "battle rifles" => WeaponPackTable[0],
            "submachine guns" or "smgs" => WeaponPackTable[1],
            "light machine guns" or "lmgs" => WeaponPackTable[2],
            "sniper rifles" or "marksman rifles" => WeaponPackTable[3],
            "shotguns" => WeaponPackTable[4],
            "pistols" or "handguns" or "machine pistols" => WeaponPackTable[5],
            "launchers" => WeaponPackTable[6],
            _ => WeaponPackTable[0],
        };
    }

    public static string ResolveWeaponSubCategory(string slugOrWeaponId, string? currentSubCategory)
    {
        var profile = Iw7WeaponProfiles.Find(Iw7WeaponProfiles.NormalizeId(slugOrWeaponId));
        if (profile is { LongshotHybrid: true } or { MarksmanPerk: true })
            return "Sniper Rifles";
        return ResolvePackInfo(currentSubCategory).SubCategory;
    }

    public static (string AddonsRoot, string Prefix) ResolveAddonsRootAndPrefix(
        string? addonOutputFolder,
        string? packPrefix,
        LegacyEnvironmentInfo? env = null)
    {
        var prefix = string.IsNullOrWhiteSpace(packPrefix) ? "cw25_iw7" : packPrefix.Trim().TrimEnd('_', '-', ' ');
        if (prefix.Length == 0) prefix = "cw25_iw7";

        string addonsRoot;
        if (string.IsNullOrWhiteSpace(addonOutputFolder))
        {
            addonsRoot = env?.GmodAddonsDir ?? env?.DefaultAddonOutput ?? "";
        }
        else
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(addonOutputFolder));
            if (string.Equals(Path.GetFileName(full), "addons", StringComparison.OrdinalIgnoreCase))
                addonsRoot = full;
            else if (Path.GetDirectoryName(full) is { } parent && string.Equals(Path.GetFileName(parent), "addons", StringComparison.OrdinalIgnoreCase))
                addonsRoot = parent;
            else
                addonsRoot = full;
        }
        return (addonsRoot, prefix);
    }

    public static string GetSharedPackDir(string addonsRoot, string prefix) =>
        Path.Combine(addonsRoot, $"{prefix}_{SharedPackInfo.FolderSuffix}");

    public static string GetCategoryPackDir(string addonsRoot, string prefix, string? subCategory) =>
        Path.Combine(addonsRoot, $"{prefix}_{ResolvePackInfo(subCategory).FolderSuffix}");

    public static void WriteAddonJson(string addonDir, string titleSuffix, string gameTitle = "COD: Infinite Warfare")
    {
        Directory.CreateDirectory(addonDir);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("title", $"[CW 2.5] {gameTitle} - {titleSuffix}");
            writer.WriteString("type", "weapon");
            writer.WriteStartArray("tags");
            writer.WriteStringValue("fun");
            writer.WriteStringValue("realism");
            writer.WriteEndArray();
            writer.WriteStartArray("ignore");
            foreach (var pattern in new[] { "*.psd", "*.vcproj", "*.svn*", "*.git*", "*.md", "*.qc", "*.qci", "*.smd", "addon.jpg", "addon.png" })
                writer.WriteStringValue(pattern);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        var text = Encoding.UTF8.GetString(stream.ToArray()).Replace("\r\n", "\n") + "\n";
        File.WriteAllText(Path.Combine(addonDir, "addon.json"), text, new UTF8Encoding(false));
    }

    public static IReadOnlyList<LegacyCodWeaponEntry> LoadCatalog(
        LegacyEnvironmentInfo env,
        string? addonOutputFolder,
        CodWeaponCatalog? codCatalog = null,
        bool splitByCategory = true,
        string packPrefix = "cw25_iw7")
    {
        var statsDir = ResolveStatsDirectory(env.ExportsIw7Dir);
        var weaponsJson = statsDir is null ? null : Path.Combine(statsDir, "iw7_weapons.json");
        var list = new List<LegacyCodWeaponEntry>();

        if (weaponsJson is not null && File.Exists(weaponsJson))
        {
            using var stream = File.OpenRead(weaponsJson);
            using var doc = JsonDocument.Parse(stream);
            if (doc.RootElement.TryGetProperty("weapons", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var el in arr.EnumerateArray())
                {
                    var name = el.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    if (!name.StartsWith("iw7_", StringComparison.OrdinalIgnoreCase)
                        || !name.EndsWith("_mp", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var weapClass = el.TryGetProperty("weap_class", out var cEl) ? cEl.GetString() ?? "" : "";
                    if (!ValidClasses.Contains(weapClass))
                        continue;

                    if (el.TryGetProperty("attachments", out var attEl) && attEl.ValueKind == JsonValueKind.Array && attEl.GetArrayLength() == 0)
                        continue;

                    var ff = FindWeaponFastFile(env.Iw7GameDir, name);
                    var cached = IsWeaponCached(env.ExportsIw7Dir, name);
                    if (ff is null && !cached)
                        continue;

                    if (!seen.Add(name)) continue;

                    var slug = name.Equals("iw7_m4_mp", StringComparison.OrdinalIgnoreCase)
                        ? "iw7_nv4"
                        : name[..^3];

                    var rawDisp = el.TryGetProperty("display_name", out var dEl) ? dEl.GetString() ?? "" : "";
                    var dispName = ResolveDisplayName(name, rawDisp, codCatalog);
                    var clip = el.TryGetProperty("clip_size", out var clipEl) && clipEl.ValueKind == JsonValueKind.Number ? clipEl.GetInt32() : 30;
                    var rpm = el.TryGetProperty("rpm", out var rpmEl) && rpmEl.ValueKind == JsonValueKind.Number ? rpmEl.GetSingle() : 600f;

                    var subCategory = MapSubCategory(name, weapClass);
                    list.Add(new LegacyCodWeaponEntry
                    {
                        WeaponId = name,
                        Slug = slug,
                        DisplayName = dispName,
                        SubCategory = subCategory,
                        ClipSize = clip,
                        Rpm = rpm,
                        FastFileName = ff ?? "",
                        IsCached = cached,
                        IsInstalled = IsWeaponInstalled(addonOutputFolder, slug, subCategory, splitByCategory, packPrefix),
                    });
                }
            }
        }

        if (list.Count == 0)
        {
            foreach (var (id, disp) in AuthoritativeIw7Names)
            {
                var ff = FindWeaponFastFile(env.Iw7GameDir, id);
                var cached = IsWeaponCached(env.ExportsIw7Dir, id);
                if (ff is null && !cached) continue;
                var slug = id.Equals("iw7_m4_mp", StringComparison.OrdinalIgnoreCase) ? "iw7_nv4" : id[..^3];
                var fallbackSub = ResolveWeaponSubCategory(id, "Assault Rifles");
                list.Add(new LegacyCodWeaponEntry
                {
                    WeaponId = id,
                    Slug = slug,
                    DisplayName = disp,
                    SubCategory = fallbackSub,
                    ClipSize = 30,
                    Rpm = 600,
                    FastFileName = ff ?? "",
                    IsCached = cached,
                    IsInstalled = IsWeaponInstalled(addonOutputFolder, slug, fallbackSub, splitByCategory, packPrefix),
                });
            }
        }

        return list
            .OrderByDescending(w => w.IsInstalled)
            .ThenByDescending(w => w.IsCached)
            .ThenBy(w => w.SubCategory, StringComparer.Ordinal)
            .ThenBy(w => w.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static void RefreshWeaponStatuses(
        IEnumerable<LegacyCodWeaponEntry> entries,
        LegacyEnvironmentInfo env,
        string? addonOutputFolder,
        bool splitByCategory = true,
        string packPrefix = "cw25_iw7")
    {
        foreach (var entry in entries)
        {
            entry.IsCached = IsWeaponCached(env.ExportsIw7Dir, entry.WeaponId);
            entry.IsInstalled = IsWeaponInstalled(addonOutputFolder, entry.Slug, entry.SubCategory, splitByCategory, packPrefix);
        }
    }

    private static bool IsWeaponCached(string exportsIw7Dir, string weaponId)
    {
        if (string.IsNullOrWhiteSpace(exportsIw7Dir)) return false;
        if (File.Exists(Path.Combine(exportsIw7Dir, "auto_cache", weaponId, "weapon_bundle.json")))
            return true;
        if (weaponId.Equals("iw7_m4_mp", StringComparison.OrdinalIgnoreCase))
        {
            var nv4Model = Path.Combine(exportsIw7Dir, "nv4_models", "models", "weapon_kb_m4_vm_camo", "weapon_kb_m4_vm_camo_LOD0.cast");
            var nv4Anims = Path.Combine(exportsIw7Dir, "nv4_anims", "animations");
            return File.Exists(nv4Model) && Directory.Exists(nv4Anims);
        }
        return false;
    }

    private static bool IsWeaponInstalled(
        string? addonOutputFolder,
        string slug,
        string? subCategory = null,
        bool splitByCategory = false,
        string packPrefix = "cw25_iw7")
    {
        if (string.IsNullOrWhiteSpace(addonOutputFolder)) return false;
        string targetDir;
        if (splitByCategory)
        {
            var (addonsRoot, prefix) = ResolveAddonsRootAndPrefix(addonOutputFolder, packPrefix);
            targetDir = GetCategoryPackDir(addonsRoot, prefix, subCategory);
        }
        else
        {
            targetDir = addonOutputFolder;
        }
        if (!Directory.Exists(targetDir)) return false;
        var lua = Path.Combine(targetDir, "lua", "weapons", $"cw_{slug}", "shared.lua");
        var mdl = Path.Combine(targetDir, "models", "weapons", $"v_{slug}.mdl");
        return File.Exists(lua) && File.Exists(mdl);
    }

    private static string ResolveDisplayName(string weaponId, string statsDisplayName, CodWeaponCatalog? codCatalog)
    {
        if (AuthoritativeIw7Names.TryGetValue(weaponId, out var known))
            return known;
        if (!string.IsNullOrWhiteSpace(statsDisplayName) && !statsDisplayName.StartsWith("WEAPON_", StringComparison.OrdinalIgnoreCase))
            return statsDisplayName;
        if (codCatalog?.Weapons.FirstOrDefault(w => w.Codename.Equals(weaponId, StringComparison.OrdinalIgnoreCase)) is { Name.Length: > 0 } match)
            return match.Name;
        return weaponId;
    }

    private static string MapSubCategory(string weaponId, string weapClass)
    {
        var profile = Iw7WeaponProfiles.Find(Iw7WeaponProfiles.NormalizeId(weaponId));
        if (profile is { LongshotHybrid: true } or { MarksmanPerk: true })
            return "Sniper Rifles";
        return weapClass.ToLowerInvariant() switch
        {
            "rifle" => "Assault Rifles",
            "smg" => "Submachine Guns",
            "mg" => "Light Machine Guns",
            "sniper" => "Sniper Rifles",
            "spread" => "Shotguns",
            "pistol" => "Pistols",
            "rocketlauncher" or "grenade" => "Launchers",
            _ => "Assault Rifles",
        };
    }

    private static string? FindWeaponFastFile(string gameDir, string weaponId)
    {
        if (!Directory.Exists(gameDir)) return null;
        var baseName = StripWeaponSuffix().Replace(weaponId.Trim(), "");
        var candidates = new List<string> { $"mp_weapon_view_{baseName}_tr" };
        if (baseName.EndsWith("c", StringComparison.OrdinalIgnoreCase) && baseName.Length > 5)
            candidates.Add($"mp_weapon_view_{baseName[..^1]}_tr");
        if (FastFileAliases.TryGetValue(baseName, out var alias))
            candidates.Add(alias);

        foreach (var cand in candidates)
        {
            if (File.Exists(Path.Combine(gameDir, cand + ".ff")))
                return cand;
        }

        var shortToken = baseName.StartsWith("iw7_", StringComparison.OrdinalIgnoreCase) ? baseName[4..] : baseName;
        if (shortToken.Length >= 3)
        {
            foreach (var ffPath in Directory.EnumerateFiles(gameDir, "mp_weapon_view_iw7_*_tr.ff"))
            {
                var stem = Path.GetFileNameWithoutExtension(ffPath);
                var m = FastFileInnerToken().Match(stem);
                if (!m.Success) continue;
                var inner = m.Groups[1].Value;
                if (inner.Length >= 3 && (shortToken.StartsWith(inner, StringComparison.OrdinalIgnoreCase)
                    || inner.StartsWith(shortToken, StringComparison.OrdinalIgnoreCase)))
                    return stem;
            }
        }
        return null;
    }

    public static async Task BuildSelectedWeaponsAsync(
        IReadOnlyList<LegacyCodWeaponEntry> selected,
        LegacyEnvironmentInfo env,
        string addonOutputFolder,
        string category,
        bool autoCompileToGmod,
        bool forceReExtract,
        bool surfaceGgx,
        int materialMaxSize,
        Action<string> log,
        CancellationToken ct = default,
        bool deployWithoutCompile = false,
        string author = "",
        bool splitByCategory = true,
        string packPrefix = "cw25_iw7")
    {
        if (selected.Count == 0)
            throw new InvalidOperationException("请先在列表中勾选至少一把要生成的武器。");

        var exportsIw7 = Path.GetFullPath(env.ExportsIw7Dir);
        Directory.CreateDirectory(exportsIw7);
        var (addonsRoot, prefix) = ResolveAddonsRootAndPrefix(addonOutputFolder, packPrefix, env);
        var singleAddonDir = string.IsNullOrWhiteSpace(addonOutputFolder) ? env.DefaultAddonOutput : Path.GetFullPath(addonOutputFolder);
        var sharedAddonDir = splitByCategory ? GetSharedPackDir(addonsRoot, prefix) : singleAddonDir;
        if (autoCompileToGmod)
        {
            if (!File.Exists(env.StudioMdlExe))
                throw new FileNotFoundException($"找不到 Garry's Mod studiomdl.exe：{env.StudioMdlExe}");
            Directory.CreateDirectory(sharedAddonDir);
        }

        var bundles = new Dictionary<string, LegacyWeaponBundleManifest>(StringComparer.OrdinalIgnoreCase);
        var failures = new List<string>();
        var anyNewAttachments = false;
        int succeeded = 0;

        // Stage 1: Export / reuse cached bundles for each selected weapon
        foreach (var entry in selected)
        {
            ct.ThrowIfCancellationRequested();
            log($"[1/6] 准备武器资源：{entry.DisplayName} ({entry.WeaponId})");

            try
            {
                var bundle = await EnsureWeaponBundleAsync(entry, env, exportsIw7, forceReExtract, log, ct);
                bundles[entry.WeaponId] = bundle;
                if (bundle.NewAttachments > 0) anyNewAttachments = true;
                entry.IsCached = true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (selected.Count > 1)
            {
                failures.Add($"{entry.DisplayName} ({entry.WeaponId}): {ex.Message}");
                log($"  [跳过失败] {entry.DisplayName}: {ex.Message}");
            }
        }

        if (bundles.Count == 0)
            throw new InvalidOperationException(failures.Count > 0 ? string.Join("\n", failures) : "没有可处理的武器资源。");

        // Stage 2: Seed shared attachment source & locate stats/icons/reticles
        log("[2/6] 整理共享配件库、统计数据、图标与准星目录…");
        var packSrcModels = Path.Combine(exportsIw7, "cw25_pack_src", "models");
        Directory.CreateDirectory(packSrcModels);
        var rawModelsDir = Path.Combine(exportsIw7, "models");
        if (Directory.Exists(rawModelsDir))
        {
            foreach (var dir in Directory.GetDirectories(rawModelsDir))
            {
                var name = Path.GetFileName(dir);
                if (!name.EndsWith("_vm_camo", StringComparison.OrdinalIgnoreCase) && !name.EndsWith("_vm", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!name.StartsWith("attachment_", StringComparison.OrdinalIgnoreCase)
                    && !name.StartsWith("reflex_", StringComparison.OrdinalIgnoreCase)
                    && !name.Equals("weapon_crdb_silencer_vm_camo", StringComparison.OrdinalIgnoreCase)
                    && !Regex.IsMatch(name, @"^weapon_.*_(?:foregrip|scope|garandscope|silencer)_vm_camo$", RegexOptions.IgnoreCase))
                    continue;

                var dst = Path.Combine(packSrcModels, name);
                if (!Directory.Exists(dst))
                {
                    CopyDirectory(dir, dst);
                    anyNewAttachments = true;
                }
            }
        }

        var statsDir = ResolveStatsDirectory(exportsIw7) ?? "";
        var iconsDir = Path.Combine(exportsIw7, "iw7_icons", "images");
        if (!Directory.Exists(iconsDir)) iconsDir = "";
        var reticlesDir = Path.Combine(exportsIw7, "reticles");
        if (!Directory.Exists(reticlesDir)) reticlesDir = "";

        // Stage 3: Build/update shared CW 2.5 attachment pack & compile into addon if needed
        var packOut = Path.Combine(exportsIw7, "cw25_pack_out");
        var attCasts = Directory.Exists(packSrcModels)
            ? Directory.GetFiles(packSrcModels, "*_LOD0.cast", SearchOption.AllDirectories).Where(QcProjectGenerator.IsAttachmentPackCast).ToArray()
            : [];

        if (attCasts.Length > 0)
        {
            var needPackBuild = anyNewAttachments || !Directory.Exists(packOut) || NeedsAttachmentPackRebuild(attCasts, packOut, autoCompileToGmod ? sharedAddonDir : null);
            if (needPackBuild)
            {
                log($"[3/6] 生成共享 CW 2.5 配件包（{attCasts.Length} 个配件模型）…");
                var packReq = new MwAttachmentPackRequest(attCasts, reticlesDir, packOut, materialMaxSize, statsDir, iconsDir,
                    Target: QcTarget.Cw25, SurfaceGgx: surfaceGgx);
                var packRes = await Task.Run(() => QcProjectGenerator.GenerateAttachmentPack(packReq), ct);
                if (splitByCategory)
                {
                    CodParticleGenerator.GenerateCw25MuzzleParticles(packOut, iconsDir);
                    CodMaterialConverter.EnsureCw25SharedEnvmaps(Path.Combine(packOut, "materials", "cod_attachments"), "cod_attachments/");
                }
                File.WriteAllLines(Path.Combine(packOut, ".pack_inputs_v4.txt"), attCasts.OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
                log($"  -> 配件包 QC {packRes.Qcs.Count} 个，Lua {packRes.LuaFiles.Count} 个");

                if (autoCompileToGmod)
                {
                    var qcToCompile = packRes.Qcs.Where(qc => !qc.EndsWith("_hide.qc", StringComparison.OrdinalIgnoreCase)).ToArray();
                    log($"  -> 使用隔离 studiomdl 编译 {qcToCompile.Length} 个配件模型到 {sharedAddonDir}…");
                    await CompileQcsAndDeployAsync(env.StudioMdlExe, qcToCompile, packOut, sharedAddonDir, log, ct);
                    WriteAddonJson(sharedAddonDir, SharedPackInfo.TitleSuffix);
                }
                else if (deployWithoutCompile)
                {
                    DeployRuntimeAssets(packOut, sharedAddonDir);
                    WriteAddonJson(sharedAddonDir, SharedPackInfo.TitleSuffix);
                }
            }
            else
            {
                log($"[3/6] 共享 CW 2.5 配件包已是最新（{attCasts.Length} 个配件）。");
                if (splitByCategory)
                {
                    if (!File.Exists(Path.Combine(packOut, "particles", CodParticleGenerator.PcfFileName)))
                        CodParticleGenerator.GenerateCw25MuzzleParticles(packOut, iconsDir);
                    CodMaterialConverter.EnsureCw25SharedEnvmaps(Path.Combine(packOut, "materials", "cod_attachments"), "cod_attachments/");
                }
                if (autoCompileToGmod || deployWithoutCompile)
                {
                    DeployRuntimeAssets(packOut, sharedAddonDir);
                    if (splitByCategory)
                        WriteAddonJson(sharedAddonDir, SharedPackInfo.TitleSuffix);
                }
            }
        }
        else if (splitByCategory && (autoCompileToGmod || deployWithoutCompile))
        {
            CodParticleGenerator.GenerateCw25MuzzleParticles(sharedAddonDir, iconsDir);
            CodMaterialConverter.EnsureCw25SharedEnvmaps(Path.Combine(sharedAddonDir, "materials", "cod_attachments"), "cod_attachments/");
            Cw25Runtime.WriteTo(Path.Combine(sharedAddonDir, "lua"));
            WriteAddonJson(sharedAddonDir, SharedPackInfo.TitleSuffix);
        }

        // Stage 4-6: Generate QC + Lua + Icons + Particles + Compile & Deploy each selected weapon
        var effectiveCategory = string.IsNullOrWhiteSpace(category) ? "CW 2.5 - Infinite Warfare" : category.Trim();
        foreach (var entry in selected)
        {
            if (!bundles.TryGetValue(entry.WeaponId, out var bundle)) continue;
            ct.ThrowIfCancellationRequested();

            try
            {
                var weaponOut = Path.Combine(exportsIw7, $"cw25_{entry.Slug}_out");
                Directory.CreateDirectory(weaponOut);

                log($"[4/6] 生成武器 QC / 贴图 / Lua / 图标 / .pcf 粒子：{entry.DisplayName} -> {weaponOut}");
                var req = new QcProjectRequest(
                    Parts:
                    [
                        new(bundle.HandsCast, ModelPartKind.ViewHands),
                        new(bundle.WeaponCast, ModelPartKind.Weapon),
                    ],
                    AnimationDirectory: bundle.AnimationsDir,
                    LocomotionDirectory: "",
                    OutputDirectory: weaponOut,
                    ModelPath: $"weapons/{entry.Slug}",
                    MaterialsPath: "",
                    Target: QcTarget.Cw25,
                    Scale: null,
                    ConvertMaterials: true,
                    MaterialMaxSize: materialMaxSize,
                    IncludeHands: false,
                    PrintName: entry.DisplayName,
                    SoundDirectory: bundle.SoundsDir,
                    MwLayout: QcMwLayout.SingleFile,
                    GripDirectory: packSrcModels,
                    StatsFile: statsDir,
                    IconDirectory: iconsDir,
                    BlueprintDirectory: "",
                    BlueprintFilled: null,
                    SubCategory: entry.SubCategory,
                    Category: effectiveCategory,
                    Trivia: null,
                    SurfaceGgx: surfaceGgx,
                    Author: author.Trim());

                var qcRes = await Task.Run(() => QcProjectGenerator.Generate(req), ct);
                log($"  -> 序列 {qcRes.Sequences.Count} 个，握把 IK 层 {qcRes.Layers.Count} 个"
                    + (qcRes.Sounds is { } s ? $"，音效别名 {s.Aliases.Count}/{s.Aliases.Count + s.Missing.Count}" : ""));
                foreach (var note in (qcRes.Notes ?? []).Where(n => n.StartsWith("COD20 stats", StringComparison.Ordinal) || n.StartsWith("CoD attachment pack", StringComparison.Ordinal)))
                    log("     " + note);

                var weaponAddonDir = splitByCategory ? GetCategoryPackDir(addonsRoot, prefix, entry.SubCategory) : singleAddonDir;
                if (autoCompileToGmod)
                {
                    var qcsToCompile = new List<string> { qcRes.ViewModelQc, qcRes.WorldModelQc };
                    if (qcRes.AttachmentQcs is { Count: > 0 }) qcsToCompile.AddRange(qcRes.AttachmentQcs);
                    log($"[5/6] 隔离编译 {entry.DisplayName} 视角/世界模型 (.mdl) -> {weaponAddonDir}…");
                    await CompileQcsAndDeployAsync(env.StudioMdlExe, qcsToCompile, weaponOut, weaponAddonDir, log, ct,
                        weaponSlugOnly: splitByCategory ? entry.Slug : null);
                    if (splitByCategory)
                        WriteAddonJson(weaponAddonDir, ResolvePackInfo(entry.SubCategory).TitleSuffix);
                    log($"[6/6] 已安装 {entry.DisplayName} 到 {weaponAddonDir}");
                    entry.IsInstalled = IsWeaponInstalled(addonOutputFolder, entry.Slug, entry.SubCategory, splitByCategory, prefix);
                }
                else
                {
                    if (deployWithoutCompile)
                    {
                        if (splitByCategory)
                        {
                            DeployWeaponPackAssets(weaponOut, weaponAddonDir, entry.Slug);
                            WriteAddonJson(weaponAddonDir, ResolvePackInfo(entry.SubCategory).TitleSuffix);
                        }
                        else
                        {
                            DeployRuntimeAssets(weaponOut, weaponAddonDir);
                        }
                    }
                    log($"[5/6] 已生成工程到 {weaponOut}（未勾选自动编译 MDL）。");
                }
                succeeded++;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (selected.Count > 1)
            {
                failures.Add($"{entry.DisplayName} ({entry.WeaponId}): {ex.Message}");
                log($"  [跳过失败] {entry.DisplayName}: {ex.Message}");
            }
        }

        if (failures.Count > 0)
        {
            log($"\n[汇总] 成功 {succeeded}/{selected.Count} 把；失败 {failures.Count} 把：");
            foreach (var f in failures) log("  - " + f);
        }
        if (succeeded == 0 && failures.Count > 0)
            throw new InvalidOperationException(string.Join("\n", failures));
    }

    private static bool NeedsAttachmentPackRebuild(string[] attCasts, string packOut, string? addonDir)
    {
        var stampFile = Path.Combine(packOut, ".pack_inputs_v4.txt");
        var ordered = attCasts.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        if (!File.Exists(stampFile) || !File.ReadAllLines(stampFile).SequenceEqual(ordered, StringComparer.OrdinalIgnoreCase))
            return true;

        if (addonDir is null) return false;
        foreach (var qc in Directory.GetFiles(packOut, "att_cod_*.qc"))
        {
            if (qc.EndsWith("_hide.qc", StringComparison.OrdinalIgnoreCase)) continue;
            var cls = Path.GetFileNameWithoutExtension(qc);
            var luaPath = Path.Combine(addonDir, "lua", "cw", "shared", "attachments", cls + ".lua");
            var mdlPath = Path.Combine(addonDir, "models", "cod_attachments", cls + ".mdl");
            if (!File.Exists(luaPath) || !File.Exists(mdlPath))
                return true;
        }
        return false;
    }

    private static async Task<LegacyWeaponBundleManifest> EnsureWeaponBundleAsync(
        LegacyCodWeaponEntry entry,
        LegacyEnvironmentInfo env,
        string exportsIw7,
        bool forceReExtract,
        Action<string> log,
        CancellationToken ct)
    {
        var cacheDir = Path.Combine(exportsIw7, "auto_cache", entry.WeaponId);
        var bundleJson = Path.Combine(cacheDir, "weapon_bundle.json");

        // Reuse existing pre-verified NV4 bundle folders if present and not forcing re-extract
        if (!forceReExtract && entry.WeaponId.Equals("iw7_m4_mp", StringComparison.OrdinalIgnoreCase))
        {
            var hands = Path.Combine(exportsIw7, "nv4_models", "models", "viewmodel_base_viewhands_iw7", "viewmodel_base_viewhands_iw7_LOD0.cast");
            var weapon = Path.Combine(exportsIw7, "nv4_models", "models", "weapon_kb_m4_vm_camo", "weapon_kb_m4_vm_camo_LOD0.cast");
            var anims = Path.Combine(exportsIw7, "nv4_anims", "animations");
            var sounds = Path.Combine(exportsIw7, "nv4_sounds");
            if (File.Exists(hands) && File.Exists(weapon) && Directory.Exists(anims))
            {
                log("  -> 复用已有 NV4 导出缓存。");
                return new(entry.WeaponId, hands, weapon, anims, Directory.Exists(sounds) ? sounds : "",
                    Path.Combine(exportsIw7, "cw25_pack_src", "models"), 0);
            }
        }

        if (!forceReExtract && File.Exists(bundleJson))
        {
            var existing = ReadBundleManifest(bundleJson);
            if (existing is not null && File.Exists(existing.HandsCast) && File.Exists(existing.WeaponCast) && Directory.Exists(existing.AnimationsDir))
            {
                log($"  -> 复用缓存包：{bundleJson}");
                return existing with { NewAttachments = 0 };
            }
        }

        if (!File.Exists(env.SalukiCliExe))
            throw new FileNotFoundException($"找不到 SalukiCli.exe：{env.SalukiCliExe}");
        if (!Directory.Exists(env.Iw7GameDir))
            throw new DirectoryNotFoundException($"找不到 COD13 游戏目录：{env.Iw7GameDir}");

        if (forceReExtract && Directory.Exists(cacheDir))
            Directory.Delete(cacheDir, recursive: true);
        Directory.CreateDirectory(cacheDir);

        var psi = new ProcessStartInfo
        {
            FileName = env.SalukiCliExe,
            Arguments = $"export-weapon \"{entry.WeaponId}\" -o \"{cacheDir}\" --shared-dir \"{exportsIw7}\" --game-dir \"{env.Iw7GameDir}\"",
            WorkingDirectory = Path.GetDirectoryName(env.SalukiCliExe)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        log($"  -> 调用 SalukiCli 解包 {entry.WeaponId}（会自动重启并加载 FastFile）…");
        var outputTail = new List<string>();
        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("无法启动 SalukiCli.exe。");

        var outTask = Task.Run(async () =>
        {
            while (await proc.StandardOutput.ReadLineAsync(ct) is { } line)
            {
                lock (outputTail)
                {
                    outputTail.Add(line);
                    if (outputTail.Count > 30) outputTail.RemoveAt(0);
                }
                if (line.Length > 0) log("     " + line);
            }
        }, ct);

        var errTask = Task.Run(async () =>
        {
            while (await proc.StandardError.ReadLineAsync(ct) is { } line)
            {
                lock (outputTail)
                {
                    outputTail.Add(line);
                    if (outputTail.Count > 30) outputTail.RemoveAt(0);
                }
                if (line.Length > 0) log("     [err] " + line);
            }
        }, ct);

        await Task.WhenAll(outTask, errTask, proc.WaitForExitAsync(ct));
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"SalukiCli 解包 {entry.WeaponId} 失败（exit={proc.ExitCode}）：\n" + string.Join("\n", outputTail));

        return ReadBundleManifest(bundleJson)
            ?? throw new InvalidDataException($"SalukiCli 未生成有效清单：{bundleJson}");
    }

    private static LegacyWeaponBundleManifest? ReadBundleManifest(string jsonPath)
    {
        if (!File.Exists(jsonPath)) return null;
        try
        {
            using var stream = File.OpenRead(jsonPath);
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            return new LegacyWeaponBundleManifest(
                WeaponId: root.GetProperty("weapon_id").GetString() ?? "",
                HandsCast: root.GetProperty("hands_cast").GetString() ?? "",
                WeaponCast: root.GetProperty("weapon_cast").GetString() ?? "",
                AnimationsDir: root.GetProperty("animations_dir").GetString() ?? "",
                SoundsDir: root.GetProperty("sounds_dir").GetString() ?? "",
                SharedAttachmentsDir: root.GetProperty("shared_attachments_dir").GetString() ?? "",
                NewAttachments: root.TryGetProperty("new_attachments", out var na) ? na.GetInt32() : 0);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Copies the runtime folders (lua, materials, sound, particles) of a generated project into the addon, without studiomdl.</summary>
    public static void DeployRuntimeAssets(string sourceOutputDir, string addonDir)
    {
        foreach (var runtimeFolder in new[] { "lua", "materials", "sound", "particles" })
        {
            var src = Path.Combine(sourceOutputDir, runtimeFolder);
            if (Directory.Exists(src))
                CopyDirectory(src, Path.Combine(addonDir, runtimeFolder));
        }
        Cw25Runtime.CleanOlderFiles(Path.Combine(addonDir, "lua"));
    }

    /// <summary>
    /// Deploys ONLY weapon-exclusive runtime files plus the lightweight versioned runtime/base shell
    /// into a category weapon pack, intentionally excluding shared attachment/VFX/envmap assets.
    /// </summary>
    public static void DeployWeaponPackAssets(string sourceOutputDir, string weaponAddonDir, string slug)
    {
        var swepName = "cw_" + slug;
        CopyDirectoryIfExists(Path.Combine(sourceOutputDir, "lua", "weapons", swepName), Path.Combine(weaponAddonDir, "lua", "weapons", swepName));
        CopyFileIfExists(
            Path.Combine(sourceOutputDir, "lua", "cw", "shared", "attachments", $"{swepName}_atts.lua"),
            Path.Combine(weaponAddonDir, "lua", "cw", "shared", "attachments", $"{swepName}_atts.lua"));
        CopyDirectoryIfExists(Path.Combine(sourceOutputDir, "materials", "models", "weapons", slug), Path.Combine(weaponAddonDir, "materials", "models", "weapons", slug));
        CopyFileIfExists(
            Path.Combine(sourceOutputDir, "materials", "entities", $"{swepName}.png"),
            Path.Combine(weaponAddonDir, "materials", "entities", $"{swepName}.png"));
        CopyMatchingFiles(
            Path.Combine(sourceOutputDir, "materials", "vgui", "weaponicons"),
            Path.Combine(weaponAddonDir, "materials", "vgui", "weaponicons"),
            $"{swepName}.*");
        CopyDirectoryIfExists(Path.Combine(sourceOutputDir, "sound", "weapons", slug), Path.Combine(weaponAddonDir, "sound", "weapons", slug));
        Cw25Runtime.WriteTo(Path.Combine(weaponAddonDir, "lua"));
    }

    /// <summary>
    /// Splits an existing monolithic CW 2.5 addon directory into 1 Shared Content pack + N weapon category packs,
    /// verifies file parity, and optionally removes <paramref name="sourceAddonDir"/> after verification passes.
    /// </summary>
    public static void SplitMonolithicAddon(
        string sourceAddonDir,
        string targetAddonsRoot,
        string packPrefix,
        Action<string> log,
        bool deleteSourceAfterVerify = false)
    {
        var src = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceAddonDir));
        var dstRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetAddonsRoot));
        var prefix = string.IsNullOrWhiteSpace(packPrefix) ? "cw25_iw7" : packPrefix.Trim().TrimEnd('_', '-', ' ');
        if (!Directory.Exists(src))
            throw new DirectoryNotFoundException($"找不到源插件目录：{src}");

        var srcWeaponsLua = Path.Combine(src, "lua", "weapons");
        if (!Directory.Exists(srcWeaponsLua))
            throw new DirectoryNotFoundException($"源插件缺少 lua/weapons 目录：{srcWeaponsLua}");

        // Guard against unexpected top-level directories before modifying anything.
        var allowedTop = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "lua", "materials", "models", "sound", "particles", "addon.json" };
        var unexpectedTop = Directory.EnumerateFileSystemEntries(src)
            .Select(Path.GetFileName)
            .Where(name => name is not null && !allowedTop.Contains(name))
            .ToArray();
        if (unexpectedTop.Length > 0)
            throw new InvalidOperationException($"源插件包含未预期顶层项，已中止拆分：{string.Join(", ", unexpectedTop)}");

        Directory.CreateDirectory(dstRoot);
        var sharedDir = GetSharedPackDir(dstRoot, prefix);
        if (string.Equals(Path.GetFullPath(sharedDir), src, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"源目录与目标 Shared 目录相同：{sharedDir}");

        log($"[1/4] 构建 Shared Content 包：{sharedDir}");
        CopyDirectoryIfExists(Path.Combine(src, "models", "cod_attachments"), Path.Combine(sharedDir, "models", "cod_attachments"));
        CopyDirectoryIfExists(Path.Combine(src, "materials", "cod_attachments"), Path.Combine(sharedDir, "materials", "cod_attachments"));
        CopyDirectoryIfExists(Path.Combine(src, "materials", "cw2"), Path.Combine(sharedDir, "materials", "cw2"));
        CopyDirectoryIfExists(Path.Combine(src, "materials", "effects"), Path.Combine(sharedDir, "materials", "effects"));
        CopyDirectoryIfExists(Path.Combine(src, "particles"), Path.Combine(sharedDir, "particles"));
        CopyMatchingFiles(
            Path.Combine(src, "lua", "cw", "shared", "attachments"),
            Path.Combine(sharedDir, "lua", "cw", "shared", "attachments"),
            "att_cod_*.lua");
        CopyFileIfExists(
            Path.Combine(src, "lua", "autorun", "cw_cod_reticle_scale.lua"),
            Path.Combine(sharedDir, "lua", "autorun", "cw_cod_reticle_scale.lua"));
        Cw25Runtime.WriteTo(Path.Combine(sharedDir, "lua"));
        WriteAddonJson(sharedDir, SharedPackInfo.TitleSuffix);

        log($"[2/4] 按枪种拆分武器资产到 {dstRoot}\\{prefix}_* …");
        var swepDirs = Directory.GetDirectories(srcWeaponsLua)
            .Where(d => !string.Equals(Path.GetFileName(d), Cw25Runtime.BaseClassName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var routed = new List<(string SwepName, string Slug, string CatDir, Cw25AddonPackInfo Info)>();
        var touchedCategoryDirs = new Dictionary<string, Cw25AddonPackInfo>(StringComparer.OrdinalIgnoreCase);

        foreach (var swepDir in swepDirs)
        {
            var swepName = Path.GetFileName(swepDir);
            if (!swepName.StartsWith("cw_", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"检测到非 cw_ 前缀武器目录，已中止拆分：{swepName}");
            var slug = swepName[3..];
            var sharedLuaPath = Path.Combine(swepDir, "shared.lua");
            if (!File.Exists(sharedLuaPath))
                throw new FileNotFoundException($"缺少 {sharedLuaPath}");

            var sharedText = File.ReadAllText(sharedLuaPath);
            var subMatch = SubCategoryLineRegex().Match(sharedText);
            var currentSub = subMatch.Success ? subMatch.Groups[2].Value : "";
            var resolvedSub = ResolveWeaponSubCategory(slug, currentSub);
            var packInfo = ResolvePackInfo(resolvedSub);
            var catDir = GetCategoryPackDir(dstRoot, prefix, resolvedSub);
            touchedCategoryDirs[catDir] = packInfo;

            var dstSwepDir = Path.Combine(catDir, "lua", "weapons", swepName);
            CopyDirectory(swepDir, dstSwepDir);

            // Rewrite SWEP.SubCategory when profile rules reclassify Proteus / Classic M1 into Sniper rifles.
            var targetLuaSub = resolvedSub == "Sniper Rifles" ? "Sniper rifles" : null;
            if (targetLuaSub is not null && subMatch.Success && !string.Equals(currentSub, targetLuaSub, StringComparison.OrdinalIgnoreCase))
            {
                var updatedLua = SubCategoryLineRegex().Replace(sharedText, $"$1{targetLuaSub}$3", 1);
                File.WriteAllText(Path.Combine(dstSwepDir, "shared.lua"), updatedLua, new UTF8Encoding(false));
            }

            CopyFileIfExists(
                Path.Combine(src, "lua", "cw", "shared", "attachments", $"{swepName}_atts.lua"),
                Path.Combine(catDir, "lua", "cw", "shared", "attachments", $"{swepName}_atts.lua"));

            var srcModelsWep = Path.Combine(src, "models", "weapons");
            var dstModelsWep = Path.Combine(catDir, "models", "weapons");
            CopyMatchingFiles(srcModelsWep, dstModelsWep, $"v_{slug}.*");
            CopyMatchingFiles(srcModelsWep, dstModelsWep, $"w_{slug}.*");
            CopyMatchingFiles(srcModelsWep, dstModelsWep, $"v_{slug}_akimbo.*");

            CopyDirectoryIfExists(Path.Combine(src, "materials", "models", "weapons", slug), Path.Combine(catDir, "materials", "models", "weapons", slug));
            CopyFileIfExists(
                Path.Combine(src, "materials", "entities", $"{swepName}.png"),
                Path.Combine(catDir, "materials", "entities", $"{swepName}.png"));
            CopyMatchingFiles(
                Path.Combine(src, "materials", "vgui", "weaponicons"),
                Path.Combine(catDir, "materials", "vgui", "weaponicons"),
                $"{swepName}.*");
            CopyDirectoryIfExists(Path.Combine(src, "sound", "weapons", slug), Path.Combine(catDir, "sound", "weapons", slug));

            routed.Add((swepName, slug, catDir, packInfo));
        }

        foreach (var (catDir, info) in touchedCategoryDirs)
        {
            Cw25Runtime.WriteTo(Path.Combine(catDir, "lua"));
            WriteAddonJson(catDir, info.TitleSuffix);
        }

        log("[3/4] 校验拆分完整性与文件隔离…");
        void Require(bool ok, string message) { if (!ok) throw new InvalidOperationException($"拆分校验失败：{message}"); }

        var srcAttLuas = Directory.Exists(Path.Combine(src, "lua", "cw", "shared", "attachments"))
            ? Directory.GetFiles(Path.Combine(src, "lua", "cw", "shared", "attachments"), "att_cod_*.lua")
            : [];
        var dstAttLuas = Directory.Exists(Path.Combine(sharedDir, "lua", "cw", "shared", "attachments"))
            ? Directory.GetFiles(Path.Combine(sharedDir, "lua", "cw", "shared", "attachments"), "att_cod_*.lua")
            : [];
        Require(dstAttLuas.Length == srcAttLuas.Length && srcAttLuas.Length > 0, $"Shared att_cod_*.lua 数量不一致 ({dstAttLuas.Length} != {srcAttLuas.Length})");
        Require(Directory.Exists(Path.Combine(sharedDir, "models", "cod_attachments"))
            && Directory.GetFiles(Path.Combine(sharedDir, "models", "cod_attachments"), "att_cod_*.mdl").Length > 0, "Shared 缺少 att_cod_*.mdl");
        Require(Directory.Exists(Path.Combine(sharedDir, "materials", "cod_attachments")), "Shared 缺少 materials/cod_attachments");
        Require(File.Exists(Path.Combine(sharedDir, "particles", CodParticleGenerator.PcfFileName)), "Shared 缺少 particles/cod_cw25_muzzle.pcf");
        Require(Directory.Exists(Path.Combine(sharedDir, "materials", "effects", "cod_muzzle")), "Shared 缺少 materials/effects/cod_muzzle");
        Require(Directory.Exists(Path.Combine(sharedDir, "materials", "cw2", "shared", "envmaps")), "Shared 缺少 materials/cw2/shared/envmaps");
        Require(File.Exists(Path.Combine(sharedDir, "lua", "autorun", "cw_cod_reticle_scale.lua")), "Shared 缺少 cw_cod_reticle_scale.lua");
        Require(File.Exists(Path.Combine(sharedDir, "lua", "autorun", Cw25Runtime.FileName)), $"Shared 缺少 {Cw25Runtime.FileName}");
        Require(File.Exists(Path.Combine(sharedDir, "lua", "weapons", Cw25Runtime.BaseClassName, "shared.lua")), "Shared 缺少 weapon_cw_cod_base/shared.lua");
        Require(File.Exists(Path.Combine(sharedDir, "addon.json")), "Shared 缺少 addon.json");

        foreach (var (swepName, slug, catDir, _) in routed)
        {
            var matches = touchedCategoryDirs.Keys.Where(d => Directory.Exists(Path.Combine(d, "lua", "weapons", swepName))).ToArray();
            Require(matches.Length == 1 && string.Equals(matches[0], catDir, StringComparison.OrdinalIgnoreCase), $"{swepName} 应仅存在于 1 个分类包");
            Require(File.Exists(Path.Combine(catDir, "lua", "weapons", swepName, "shared.lua")), $"{swepName} 缺少 shared.lua");
            Require(File.Exists(Path.Combine(catDir, "lua", "cw", "shared", "attachments", $"{swepName}_atts.lua")), $"{swepName} 缺少 _atts.lua");
            Require(File.Exists(Path.Combine(catDir, "models", "weapons", $"v_{slug}.mdl")), $"{swepName} 缺少 v_{slug}.mdl");
            Require(File.Exists(Path.Combine(catDir, "models", "weapons", $"w_{slug}.mdl")), $"{swepName} 缺少 w_{slug}.mdl");
            if (File.Exists(Path.Combine(src, "models", "weapons", $"v_{slug}_akimbo.mdl")))
                Require(File.Exists(Path.Combine(catDir, "models", "weapons", $"v_{slug}_akimbo.mdl")), $"{swepName} 缺少 v_{slug}_akimbo.mdl");
            if (Directory.Exists(Path.Combine(src, "materials", "models", "weapons", slug)))
                Require(Directory.Exists(Path.Combine(catDir, "materials", "models", "weapons", slug)), $"{swepName} 缺少 materials/models/weapons/{slug}");
            if (Directory.Exists(Path.Combine(src, "sound", "weapons", slug)))
                Require(Directory.Exists(Path.Combine(catDir, "sound", "weapons", slug)), $"{swepName} 缺少 sound/weapons/{slug}");
        }

        foreach (var catDir in touchedCategoryDirs.Keys)
        {
            Require(File.Exists(Path.Combine(catDir, "addon.json")), $"{Path.GetFileName(catDir)} 缺少 addon.json");
            Require(File.Exists(Path.Combine(catDir, "lua", "autorun", Cw25Runtime.FileName)), $"{Path.GetFileName(catDir)} 缺少 {Cw25Runtime.FileName}");
            Require(!File.Exists(Path.Combine(catDir, "lua", "autorun", Cw25Runtime.UnversionedFileName)), $"{Path.GetFileName(catDir)} 残留无版本 cw_cod_runtime.lua");
            Require(!Directory.Exists(Path.Combine(catDir, "models", "cod_attachments")), $"{Path.GetFileName(catDir)} 泄漏了 models/cod_attachments");
            Require(!Directory.Exists(Path.Combine(catDir, "materials", "cod_attachments")), $"{Path.GetFileName(catDir)} 泄漏了 materials/cod_attachments");
            Require(!Directory.Exists(Path.Combine(catDir, "particles")), $"{Path.GetFileName(catDir)} 泄漏了 particles/");
            Require(!Directory.Exists(Path.Combine(catDir, "materials", "effects")), $"{Path.GetFileName(catDir)} 泄漏了 materials/effects/");
            Require(!Directory.Exists(Path.Combine(catDir, "materials", "cw2")), $"{Path.GetFileName(catDir)} 泄漏了 materials/cw2/");
            Require(!File.Exists(Path.Combine(catDir, "lua", "autorun", "cw_cod_reticle_scale.lua")), $"{Path.GetFileName(catDir)} 泄漏了 cw_cod_reticle_scale.lua");
        }

        foreach (var group in routed.GroupBy(r => r.CatDir, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            log($"  -> {Path.GetFileName(group.Key)}: {group.Count()} 把武器 [{string.Join(", ", group.Select(g => g.Slug))}]");

        if (deleteSourceAfterVerify)
        {
            log($"[4/4] 校验全部通过，删除旧单包目录：{src}");
            Directory.Delete(src, recursive: true);
        }
        else
        {
            log("[4/4] 校验全部通过（已按参数保留源目录）。");
        }
    }

    public static async Task CompileQcsAndDeployAsync(
        string studioMdlExe,
        IReadOnlyList<string> qcFiles,
        string sourceOutputDir,
        string addonDir,
        Action<string> log,
        CancellationToken ct = default,
        string? weaponSlugOnly = null)
    {
        if (!File.Exists(studioMdlExe))
            throw new FileNotFoundException($"找不到 studiomdl.exe：{studioMdlExe}");

        Directory.CreateDirectory(addonDir);
        var tempGameDir = Path.Combine(Path.GetTempPath(), "AlchemyStarsStudioMdl", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempGameDir);

        try
        {
            File.WriteAllText(
                Path.Combine(tempGameDir, "gameinfo.txt"),
                "\"GameInfo\"\n{\n    game \"AlchemyStarsCompile\"\n    FileSystem\n    {\n        SteamAppId 4000\n        SearchPaths { Game . }\n    }\n}\n",
                Encoding.ASCII);

            foreach (var qc in qcFiles)
            {
                ct.ThrowIfCancellationRequested();
                if (!File.Exists(qc))
                    throw new FileNotFoundException($"找不到要编译的 QC 文件：{qc}");

                var psi = new ProcessStartInfo
                {
                    FileName = studioMdlExe,
                    Arguments = $"-game \"{tempGameDir}\" -nop4 -nox360 \"{qc}\"",
                    WorkingDirectory = Path.GetDirectoryName(qc)!,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                };

                using var proc = Process.Start(psi)
                    ?? throw new InvalidOperationException($"无法启动 studiomdl.exe：{qc}");
                var stdOutTask = proc.StandardOutput.ReadToEndAsync(ct);
                var stdErrTask = proc.StandardError.ReadToEndAsync(ct);
                await Task.WhenAll(stdOutTask, stdErrTask, proc.WaitForExitAsync(ct));
                var combined = (stdOutTask.Result + "\n" + stdErrTask.Result).Trim();
                if (proc.ExitCode != 0)
                    throw new InvalidOperationException($"studiomdl 编译失败：{Path.GetFileName(qc)} (exit={proc.ExitCode})\n{combined}");

                log($"  -> 编译完成：{Path.GetFileName(qc)}");
            }

            // Copy compiled models from isolated tempGameDir\models -> addonDir\models
            var compiledModels = Path.Combine(tempGameDir, "models");
            if (!Directory.Exists(compiledModels) || !Directory.EnumerateFiles(compiledModels, "*.mdl", SearchOption.AllDirectories).Any())
                throw new InvalidOperationException("studiomdl 执行完毕但未输出任何 .mdl 文件。");

            CopyDirectory(compiledModels, Path.Combine(addonDir, "models"));

            // Deploy runtime GMod assets from sourceOutputDir into addonDir (skipping intermediate QC/SMD folders)
            if (weaponSlugOnly is { Length: > 0 } slug)
                DeployWeaponPackAssets(sourceOutputDir, addonDir, slug);
            else
                DeployRuntimeAssets(sourceOutputDir, addonDir);
        }
        finally
        {
            try { if (Directory.Exists(tempGameDir)) Directory.Delete(tempGameDir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public static LegacyFolderAutoFillResult AutoFillFromExportedFolder(string rootFolder)
    {
        var full = Path.GetFullPath(rootFolder);
        if (!Directory.Exists(full))
            throw new DirectoryNotFoundException(full);

        string? handsFile = null;
        string? weaponFile = null;
        var attachments = new List<string>();
        string? animationsFolder = null;
        string? soundsFolder = null;
        string? statsFolder = null;
        string? attachmentSource = null;
        string? iconFolder = null;
        string? reticleFolder = null;

        var allCasts = Directory.EnumerateFiles(full, "*.cast", SearchOption.AllDirectories)
            .Where(p => !LowerLodCast().IsMatch(Path.GetFileNameWithoutExtension(p)))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (var cast in allCasts)
        {
            var fileName = Path.GetFileNameWithoutExtension(cast);
            var normPath = cast.Replace('\\', '/');
            if (normPath.Contains("/animations/", StringComparison.OrdinalIgnoreCase)
                || fileName.EndsWith("_idle", StringComparison.OrdinalIgnoreCase))
            {
                animationsFolder ??= Path.GetDirectoryName(cast);
                continue;
            }

            if (normPath.Contains("/attachments/", StringComparison.OrdinalIgnoreCase))
            {
                attachmentSource ??= FindAncestorFolder(cast, "attachments") ?? Path.GetDirectoryName(Path.GetDirectoryName(cast));
                continue;
            }

            try
            {
                var cls = ModelPartClassifier.Classify(cast);
                switch (cls.Kind)
                {
                    case ModelPartKind.ViewHands:
                        handsFile ??= cast;
                        break;
                    case ModelPartKind.Weapon:
                        if (fileName.Contains("_wm", StringComparison.OrdinalIgnoreCase)) break;
                        weaponFile ??= cast;
                        break;
                    default:
                        if (!fileName.Contains("_wm", StringComparison.OrdinalIgnoreCase))
                            attachments.Add(cast);
                        break;
                }
            }
            catch (InvalidDataException)
            {
                animationsFolder ??= Path.GetDirectoryName(cast);
            }
            catch
            {
                // ignore unreadable cast
            }
        }

        if (animationsFolder is null)
        {
            animationsFolder = Directory.EnumerateDirectories(full, "animations", SearchOption.AllDirectories).FirstOrDefault();
        }

        var firstWav = Directory.EnumerateFiles(full, "*.wav", SearchOption.AllDirectories).FirstOrDefault();
        if (firstWav is not null)
        {
            soundsFolder = FindAncestorFolder(firstWav, "sounds")
                ?? FindAncestorFolder(firstWav, "sound")
                ?? Path.GetDirectoryName(firstWav);
        }

        var statsJson = Directory.EnumerateFiles(full, "*_weapons.json", SearchOption.AllDirectories).FirstOrDefault();
        if (statsJson is not null)
            statsFolder = Path.GetDirectoryName(statsJson);

        var firstIcon = Directory.EnumerateFiles(full, "*icon_*.png", SearchOption.AllDirectories).FirstOrDefault();
        if (firstIcon is not null)
            iconFolder = Path.GetDirectoryName(firstIcon);

        var firstReticle = Directory.EnumerateFiles(full, "reticle_*.png", SearchOption.AllDirectories).FirstOrDefault();
        if (firstReticle is not null)
            reticleFolder = Path.GetDirectoryName(firstReticle);

        return new LegacyFolderAutoFillResult(handsFile, weaponFile, attachments, animationsFolder, soundsFolder, statsFolder, attachmentSource, iconFolder, reticleFolder);
    }

    private static string? FindAncestorFolder(string filePath, string folderName)
    {
        var dir = Path.GetDirectoryName(filePath);
        while (!string.IsNullOrEmpty(dir))
        {
            if (string.Equals(Path.GetFileName(dir), folderName, StringComparison.OrdinalIgnoreCase))
                return dir;
            dir = Path.GetDirectoryName(dir);
        }
        return null;
    }

    private static void CopyDirectoryIfExists(string sourceDir, string destDir)
    {
        if (Directory.Exists(sourceDir))
            CopyDirectory(sourceDir, destDir);
    }

    private static void CopyFileIfExists(string sourceFile, string destFile)
    {
        if (!File.Exists(sourceFile)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(destFile)!);
        File.Copy(sourceFile, destFile, overwrite: true);
    }

    private static void CopyMatchingFiles(string sourceDir, string destDir, string searchPattern)
    {
        if (!Directory.Exists(sourceDir)) return;
        var files = Directory.GetFiles(sourceDir, searchPattern);
        if (files.Length == 0) return;
        Directory.CreateDirectory(destDir);
        foreach (var file in files)
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
    }

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, file);
            var target = Path.Combine(destDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    [GeneratedRegex(@"^(\s*SWEP\.SubCategory\s*=\s*"")([^""]*)("")", RegexOptions.Multiline)]
    private static partial Regex SubCategoryLineRegex();

    [GeneratedRegex(@"_(?:mp|mpl|mpr)$", RegexOptions.IgnoreCase)]
    private static partial Regex StripWeaponSuffix();

    [GeneratedRegex(@"^mp_weapon_view_(iw7_[a-z0-9]+)_tr$", RegexOptions.IgnoreCase)]
    private static partial Regex FastFileInnerToken();

    [GeneratedRegex(@"_LOD[1-9]\d*$", RegexOptions.IgnoreCase)]
    private static partial Regex LowerLodCast();
}

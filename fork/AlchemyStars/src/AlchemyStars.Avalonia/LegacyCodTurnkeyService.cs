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
    public bool HasSalukiCli => File.Exists(SalukiCliExe);
    public bool HasIw7Game => Directory.Exists(Iw7GameDir);
    public bool HasExports => Directory.Exists(ExportsIw7Dir);
    public bool HasStudioMdl => File.Exists(StudioMdlExe);
}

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

    public static IReadOnlyList<LegacyCodWeaponEntry> LoadCatalog(
        LegacyEnvironmentInfo env,
        string? addonOutputFolder,
        CodWeaponCatalog? codCatalog = null)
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

                    list.Add(new LegacyCodWeaponEntry
                    {
                        WeaponId = name,
                        Slug = slug,
                        DisplayName = dispName,
                        SubCategory = MapSubCategory(weapClass),
                        ClipSize = clip,
                        Rpm = rpm,
                        FastFileName = ff ?? "",
                        IsCached = cached,
                        IsInstalled = IsWeaponInstalled(addonOutputFolder, slug),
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
                list.Add(new LegacyCodWeaponEntry
                {
                    WeaponId = id,
                    Slug = slug,
                    DisplayName = disp,
                    SubCategory = "Assault Rifles",
                    ClipSize = 30,
                    Rpm = 600,
                    FastFileName = ff ?? "",
                    IsCached = cached,
                    IsInstalled = IsWeaponInstalled(addonOutputFolder, slug),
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
        string? addonOutputFolder)
    {
        foreach (var entry in entries)
        {
            entry.IsCached = IsWeaponCached(env.ExportsIw7Dir, entry.WeaponId);
            entry.IsInstalled = IsWeaponInstalled(addonOutputFolder, entry.Slug);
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

    private static bool IsWeaponInstalled(string? addonOutputFolder, string slug)
    {
        if (string.IsNullOrWhiteSpace(addonOutputFolder) || !Directory.Exists(addonOutputFolder)) return false;
        var lua = Path.Combine(addonOutputFolder, "lua", "weapons", $"cw_{slug}", "shared.lua");
        var mdl = Path.Combine(addonOutputFolder, "models", "weapons", $"v_{slug}.mdl");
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

    private static string MapSubCategory(string weapClass) => weapClass.ToLowerInvariant() switch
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
        bool deployWithoutCompile = false)
    {
        if (selected.Count == 0)
            throw new InvalidOperationException("请先在列表中勾选至少一把要生成的武器。");

        var exportsIw7 = Path.GetFullPath(env.ExportsIw7Dir);
        Directory.CreateDirectory(exportsIw7);
        var addonDir = string.IsNullOrWhiteSpace(addonOutputFolder) ? env.DefaultAddonOutput : Path.GetFullPath(addonOutputFolder);
        if (autoCompileToGmod)
        {
            if (!File.Exists(env.StudioMdlExe))
                throw new FileNotFoundException($"找不到 Garry's Mod studiomdl.exe：{env.StudioMdlExe}");
            Directory.CreateDirectory(addonDir);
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
            var needPackBuild = anyNewAttachments || !Directory.Exists(packOut) || NeedsAttachmentPackRebuild(attCasts, packOut, autoCompileToGmod ? addonDir : null);
            if (needPackBuild)
            {
                log($"[3/6] 生成共享 CW 2.5 配件包（{attCasts.Length} 个配件模型）…");
                var packReq = new MwAttachmentPackRequest(attCasts, reticlesDir, packOut, materialMaxSize, statsDir, iconsDir,
                    Target: QcTarget.Cw25, SurfaceGgx: surfaceGgx);
                var packRes = await Task.Run(() => QcProjectGenerator.GenerateAttachmentPack(packReq), ct);
                File.WriteAllLines(Path.Combine(packOut, ".pack_inputs_v3.txt"), attCasts.OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
                log($"  -> 配件包 QC {packRes.Qcs.Count} 个，Lua {packRes.LuaFiles.Count} 个");

                if (autoCompileToGmod)
                {
                    var qcToCompile = packRes.Qcs.Where(qc => !qc.EndsWith("_hide.qc", StringComparison.OrdinalIgnoreCase)).ToArray();
                    log($"  -> 使用隔离 studiomdl 编译 {qcToCompile.Length} 个配件模型…");
                    await CompileQcsAndDeployAsync(env.StudioMdlExe, qcToCompile, packOut, addonDir, log, ct);
                }
                else if (deployWithoutCompile)
                    DeployRuntimeAssets(packOut, addonDir);
            }
            else
            {
                log($"[3/6] 共享 CW 2.5 配件包已是最新（{attCasts.Length} 个配件）。");
                if (autoCompileToGmod || deployWithoutCompile)
                    DeployRuntimeAssets(packOut, addonDir);
            }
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
                    SurfaceGgx: surfaceGgx);

                var qcRes = await Task.Run(() => QcProjectGenerator.Generate(req), ct);
                log($"  -> 序列 {qcRes.Sequences.Count} 个，握把 IK 层 {qcRes.Layers.Count} 个"
                    + (qcRes.Sounds is { } s ? $"，音效别名 {s.Aliases.Count}/{s.Aliases.Count + s.Missing.Count}" : ""));
                foreach (var note in (qcRes.Notes ?? []).Where(n => n.StartsWith("COD20 stats", StringComparison.Ordinal) || n.StartsWith("CoD attachment pack", StringComparison.Ordinal)))
                    log("     " + note);

                if (autoCompileToGmod)
                {
                    var qcsToCompile = new List<string> { qcRes.ViewModelQc, qcRes.WorldModelQc };
                    if (qcRes.AttachmentQcs is { Count: > 0 }) qcsToCompile.AddRange(qcRes.AttachmentQcs);
                    log($"[5/6] 隔离编译 {entry.DisplayName} 视角/世界模型 (.mdl)…");
                    await CompileQcsAndDeployAsync(env.StudioMdlExe, qcsToCompile, weaponOut, addonDir, log, ct);
                    log($"[6/6] 已安装 {entry.DisplayName} 到 {addonDir}");
                    entry.IsInstalled = IsWeaponInstalled(addonDir, entry.Slug);
                }
                else
                {
                    if (deployWithoutCompile) DeployRuntimeAssets(weaponOut, addonDir);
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
        var stampFile = Path.Combine(packOut, ".pack_inputs_v3.txt");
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
    }

    public static async Task CompileQcsAndDeployAsync(
        string studioMdlExe,
        IReadOnlyList<string> qcFiles,
        string sourceOutputDir,
        string addonDir,
        Action<string> log,
        CancellationToken ct = default)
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
            foreach (var runtimeFolder in new[] { "lua", "materials", "sound", "particles" })
            {
                var src = Path.Combine(sourceOutputDir, runtimeFolder);
                if (Directory.Exists(src))
                    CopyDirectory(src, Path.Combine(addonDir, runtimeFolder));
            }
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

    [GeneratedRegex(@"_(?:mp|mpl|mpr)$", RegexOptions.IgnoreCase)]
    private static partial Regex StripWeaponSuffix();

    [GeneratedRegex(@"^mp_weapon_view_(iw7_[a-z0-9]+)_tr$", RegexOptions.IgnoreCase)]
    private static partial Regex FastFileInnerToken();

    [GeneratedRegex(@"_LOD[1-9]\d*$", RegexOptions.IgnoreCase)]
    private static partial Regex LowerLodCast();
}

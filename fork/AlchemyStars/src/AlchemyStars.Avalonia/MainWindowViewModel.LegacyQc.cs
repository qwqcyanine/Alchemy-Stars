using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace AlchemyStars.Avalonia;

public sealed partial class MainWindowViewModel
{
    private string legacyQcHandsFile = "", legacyQcWeaponFile = "", legacyQcAnimationsFolder = "", legacyQcSoundsFolder = "", legacyQcStatsFolder = "", legacyQcOutputFolder = "";
    private string legacyQcAttachmentSource = "", legacyQcReticleFolder = "", legacyQcIconFolder = "", legacyQcAttachmentPackOutput = "";
    private string legacyQcModelName = "", legacyQcMaterialsPath = "", legacyQcPrintName = "", legacyQcAutoPrintName = "", legacyQcCategory = "", legacyQcAuthor = "", legacyQcLog = "";
    private string? legacyQcSelectedAttachment;

    private LegacyEnvironmentInfo? legacyEnv;
    private readonly List<LegacyCodWeaponEntry> legacyAllWeapons = [];
    private string legacyAddonOutputFolder = "";
    private string legacyWeaponSearch = "";
    private int legacyWeaponClassFilterIndex;
    private bool legacyAutoCompileMdl = true;
    private bool legacyForceReExtract;
    private bool legacySplitAddonsByCategory = true;
    private string legacyAddonPackPrefix = "cw25_iw7";
    private string legacyEnvironmentStatus = "";
    private bool legacyEnvironmentInitialized;

    private static readonly string[] LegacyWeaponClassKeys = ["Assault Rifles", "Submachine Guns", "Light Machine Guns", "Sniper Rifles", "Shotguns", "Pistols", "Launchers"];
    public ObservableCollection<LegacyCodWeaponEntry> LegacyFilteredWeapons { get; } = [];

    public string LegacyEnvironmentStatus { get => legacyEnvironmentStatus; private set { legacyEnvironmentStatus = value; OnPropertyChanged(); } }
    public string LegacyAddonOutputFolder
    {
        get { EnsureLegacyInitialized(); return legacyAddonOutputFolder; }
        set { legacyAddonOutputFolder = value ?? ""; OnPropertyChanged(); RefreshLegacyCatalogStatuses(); }
    }
    public string LegacyWeaponSearch
    {
        get => legacyWeaponSearch;
        set { legacyWeaponSearch = value ?? ""; OnPropertyChanged(); ApplyLegacyWeaponFilter(); }
    }
    public int LegacyWeaponClassFilterIndex
    {
        get => legacyWeaponClassFilterIndex;
        set { legacyWeaponClassFilterIndex = Math.Clamp(value, 0, LegacyWeaponClassKeys.Length); OnPropertyChanged(); ApplyLegacyWeaponFilter(); }
    }
    public bool LegacyAutoCompileMdl { get => legacyAutoCompileMdl; set { legacyAutoCompileMdl = value; OnPropertyChanged(); } }
    public bool LegacyForceReExtract { get => legacyForceReExtract; set { legacyForceReExtract = value; OnPropertyChanged(); } }
    public bool LegacySplitAddonsByCategory
    {
        get => legacySplitAddonsByCategory;
        set
        {
            if (legacySplitAddonsByCategory == value) return;
            legacySplitAddonsByCategory = value;
            OnPropertyChanged();
            RefreshLegacyCatalogStatuses();
        }
    }
    public string LegacyAddonPackPrefix
    {
        get => legacyAddonPackPrefix;
        set
        {
            legacyAddonPackPrefix = value ?? "";
            OnPropertyChanged();
            RefreshLegacyCatalogStatuses();
        }
    }
    private string EffectiveLegacyPackPrefix => string.IsNullOrWhiteSpace(legacyAddonPackPrefix) ? "cw25_iw7" : legacyAddonPackPrefix.Trim();
    public string LegacySelectedCountLabel => string.Format(System.Globalization.CultureInfo.CurrentCulture, Text.LegacySelectedCountFormat, legacyAllWeapons.Count(w => w.IsSelected), legacyAllWeapons.Count);

    public string LegacyQcHandsFile { get => legacyQcHandsFile; set { legacyQcHandsFile = value ?? ""; OnPropertyChanged(); } }
    public string LegacyQcWeaponFile { get => legacyQcWeaponFile; set { legacyQcWeaponFile = value ?? ""; OnPropertyChanged(); _ = FillLegacyQcPrintNameAsync(); } }
    public string LegacyQcPrintName { get => legacyQcPrintName; set { legacyQcPrintName = value ?? ""; OnPropertyChanged(); } }
    public string LegacyQcCategory { get => legacyQcCategory; set { legacyQcCategory = value ?? ""; OnPropertyChanged(); } }
    public string LegacyQcAuthor { get => legacyQcAuthor; set { legacyQcAuthor = value ?? ""; OnPropertyChanged(); } }
    public ObservableCollection<string> LegacyQcAttachments { get; } = [];
    public string? LegacyQcSelectedAttachment { get => legacyQcSelectedAttachment; set { legacyQcSelectedAttachment = value; OnPropertyChanged(); } }
    public string LegacyQcAnimationsFolder { get => legacyQcAnimationsFolder; set { legacyQcAnimationsFolder = value ?? ""; OnPropertyChanged(); } }
    public string LegacyQcSoundsFolder { get => legacyQcSoundsFolder; set { legacyQcSoundsFolder = value ?? ""; OnPropertyChanged(); } }
    public string LegacyQcStatsFolder { get => legacyQcStatsFolder; set { legacyQcStatsFolder = value ?? ""; OnPropertyChanged(); } }
    public string LegacyQcOutputFolder { get => legacyQcOutputFolder; set { legacyQcOutputFolder = value ?? ""; OnPropertyChanged(); } }
    public string LegacyQcAttachmentSource { get => legacyQcAttachmentSource; set { legacyQcAttachmentSource = value ?? ""; OnPropertyChanged(); } }
    public string LegacyQcReticleFolder { get => legacyQcReticleFolder; set { legacyQcReticleFolder = value ?? ""; OnPropertyChanged(); } }
    public string LegacyQcIconFolder { get => legacyQcIconFolder; set { legacyQcIconFolder = value ?? ""; OnPropertyChanged(); } }
    public string LegacyQcAttachmentPackOutput { get => legacyQcAttachmentPackOutput; set { legacyQcAttachmentPackOutput = value ?? ""; OnPropertyChanged(); } }
    public string LegacyQcModelName { get => legacyQcModelName; set { legacyQcModelName = value ?? ""; OnPropertyChanged(); } }
    public string LegacyQcMaterialsPath { get => legacyQcMaterialsPath; set { legacyQcMaterialsPath = value ?? ""; OnPropertyChanged(); } }
    public string LegacyQcLog { get => legacyQcLog; private set { legacyQcLog = value; OnPropertyChanged(); } }

    private int legacyQcTargetIndex;
    private static readonly QcTarget[] LegacyQcTargets = [QcTarget.Cw25];
    public string[] LegacyQcTargetOptions => ["CW 2.5"];
    public int LegacyQcTargetIndex
    {
        get => legacyQcTargetIndex;
        set
        {
            legacyQcTargetIndex = Math.Clamp(value, 0, LegacyQcTargets.Length - 1);
            OnPropertyChanged();
            OnPropertyChanged(nameof(LegacyQcTargetHelp));
            OnPropertyChanged(nameof(LegacyQcCategoryLabel));
            OnPropertyChanged(nameof(LegacyQcCategoryPlaceholder));
        }
    }
    private QcTarget LegacyQcTarget => LegacyQcTargets[legacyQcTargetIndex];
    public string LegacyQcTargetHelp => Text.LegacyQcTargetCw25Help;
    public string LegacyQcCategoryLabel => Text.QcCategoryCw25;
    public string LegacyQcCategoryPlaceholder => "CW 2.5 - Infinite Warfare";

    private int legacyQcSubCategoryIndex;
    public int LegacyQcSubCategoryIndex { get => legacyQcSubCategoryIndex; set { legacyQcSubCategoryIndex = Math.Clamp(value, 0, MwBaseLua.SubCategories.Length); OnPropertyChanged(); } }
    private string LegacyQcSubCategoryValue => LegacyQcSubCategoryIndex > 0 ? MwBaseLua.SubCategories[LegacyQcSubCategoryIndex - 1] : "";

    private bool legacyQcConvertMaterials = true;
    private bool legacyQcSurfaceGgx;
    private bool legacyQcIncludeHands;
    private int legacyQcMaterialSizeIndex = 1;
    public bool LegacyQcIncludeHands { get => legacyQcIncludeHands; set { legacyQcIncludeHands = value; OnPropertyChanged(); } }
    public bool LegacyQcConvertMaterials { get => legacyQcConvertMaterials; set { legacyQcConvertMaterials = value; OnPropertyChanged(); } }
    public bool LegacyQcSurfaceGgx { get => legacyQcSurfaceGgx; set { legacyQcSurfaceGgx = value; OnPropertyChanged(); } }
    public int LegacyQcMaterialSizeIndex { get => legacyQcMaterialSizeIndex; set { legacyQcMaterialSizeIndex = Math.Clamp(value, 0, 2); OnPropertyChanged(); } }

    internal void EnsureLegacyInitialized()
    {
        if (legacyEnvironmentInitialized) return;
        legacyEnvironmentInitialized = true;
        RefreshLegacyEnvironment();
    }

    public void RefreshLegacyEnvironment()
    {
        legacyEnvironmentInitialized = true;
        legacyEnv = LegacyCodTurnkeyService.DetectEnvironment();
        if (string.IsNullOrWhiteSpace(legacyAddonOutputFolder))
            legacyAddonOutputFolder = legacySplitAddonsByCategory ? legacyEnv.GmodAddonsDir : legacyEnv.DefaultAddonOutput;

        var selectedIds = legacyAllWeapons.Where(w => w.IsSelected).Select(w => w.WeaponId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var old in legacyAllWeapons)
            old.PropertyChanged -= LegacyWeaponEntryChanged;
        legacyAllWeapons.Clear();

        var loaded = LegacyCodTurnkeyService.LoadCatalog(legacyEnv, legacyAddonOutputFolder, codCatalog,
            splitByCategory: legacySplitAddonsByCategory, packPrefix: EffectiveLegacyPackPrefix);
        foreach (var item in loaded)
        {
            item.SetLanguage(IsChinese);
            if (selectedIds.Contains(item.WeaponId)) item.IsSelected = true;
            item.PropertyChanged += LegacyWeaponEntryChanged;
            legacyAllWeapons.Add(item);
        }

        ApplyLegacyWeaponFilter();
        LegacyEnvironmentStatus = BuildLegacyEnvStatus(legacyEnv, legacyAllWeapons.Count);
        OnPropertyChanged(nameof(LegacyAddonOutputFolder));
        OnPropertyChanged(nameof(LegacySelectedCountLabel));
    }

    internal void RefreshLegacyLocalizedState()
    {
        foreach (var item in legacyAllWeapons) item.SetLanguage(IsChinese);
        if (legacyEnv is not null)
            LegacyEnvironmentStatus = BuildLegacyEnvStatus(legacyEnv, legacyAllWeapons.Count);
        OnPropertyChanged(nameof(LegacySelectedCountLabel));
    }

    private void RefreshLegacyCatalogStatuses()
    {
        if (legacyEnv is null) return;
        LegacyCodTurnkeyService.RefreshWeaponStatuses(legacyAllWeapons, legacyEnv, legacyAddonOutputFolder,
            splitByCategory: legacySplitAddonsByCategory, packPrefix: EffectiveLegacyPackPrefix);
        OnPropertyChanged(nameof(LegacySelectedCountLabel));
    }

    private void LegacyWeaponEntryChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LegacyCodWeaponEntry.IsSelected))
            OnPropertyChanged(nameof(LegacySelectedCountLabel));
    }

    private string BuildLegacyEnvStatus(LegacyEnvironmentInfo env, int weaponCount)
    {
        var saluki = env.HasSalukiCli ? Text.LegacySalukiReady : Text.LegacySalukiMissing;
        var iw7 = env.HasIw7Game ? Text.LegacyIw7Ready : Text.LegacyIw7Missing;
        var mdl = env.HasStudioMdl ? Text.LegacyStudioMdlReady : Text.LegacyStudioMdlMissing;
        return string.Format(System.Globalization.CultureInfo.CurrentCulture, Text.LegacyEnvSummaryFormat, iw7, saluki, mdl, weaponCount);
    }

    private void ApplyLegacyWeaponFilter()
    {
        var query = legacyWeaponSearch.Trim();
        var clsFilter = legacyWeaponClassFilterIndex > 0 && legacyWeaponClassFilterIndex <= LegacyWeaponClassKeys.Length
            ? LegacyWeaponClassKeys[legacyWeaponClassFilterIndex - 1]
            : null;

        LegacyFilteredWeapons.Clear();
        foreach (var item in legacyAllWeapons)
        {
            if (clsFilter is not null && !string.Equals(item.SubCategory, clsFilter, StringComparison.OrdinalIgnoreCase))
                continue;
            if (query.Length > 0
                && !item.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !item.WeaponId.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !item.SubCategory.Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;
            LegacyFilteredWeapons.Add(item);
        }
    }

    public void SelectAllFilteredLegacyWeapons()
    {
        foreach (var item in LegacyFilteredWeapons) item.IsSelected = true;
        OnPropertyChanged(nameof(LegacySelectedCountLabel));
    }

    public void ClearLegacyWeaponSelection()
    {
        foreach (var item in legacyAllWeapons) item.IsSelected = false;
        OnPropertyChanged(nameof(LegacySelectedCountLabel));
    }

    public async Task PickLegacyTurnkeyFolderAsync(string field)
    {
        if (field == "addon")
        {
            if (await picker.PickFolderAsync(LegacyAddonOutputFolder) is { } path)
                LegacyAddonOutputFolder = path;
        }
    }

    public void OpenLegacyAddonFolder()
    {
        EnsureLegacyInitialized();
        var dir = LegacySplitAddonsByCategory
            ? LegacyCodTurnkeyService.ResolveAddonsRootAndPrefix(LegacyAddonOutputFolder, EffectiveLegacyPackPrefix, legacyEnv).AddonsRoot
            : LegacyAddonOutputFolder;
        if (string.IsNullOrWhiteSpace(dir)) return;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
    }

    public async Task BuildSelectedLegacyWeaponsAsync()
    {
        if (IsBusy) return;
        EnsureLegacyInitialized();
        var selected = legacyAllWeapons.Where(w => w.IsSelected).ToArray();
        if (selected.Length == 0)
        {
            ShowDialog(Text.LegacyQcNavigation, "请先在武器列表中勾选至少一把要生成的武器。", true);
            return;
        }

        var logSb = new StringBuilder();
        void AppendLog(string line)
        {
            lock (logSb)
            {
                logSb.AppendLine(line);
                var snapshot = logSb.ToString();
                global::Avalonia.Threading.Dispatcher.UIThread.Post(() => LegacyQcLog = snapshot);
            }
        }

        try
        {
            IsBusy = true;
            BusyMessage = $"正在一键生成 {selected.Length} 把武器到 GMod 插件…";
            LegacyQcLog = "";

            await LegacyCodTurnkeyService.BuildSelectedWeaponsAsync(
                selected,
                legacyEnv!,
                LegacyAddonOutputFolder,
                LegacyQcCategory,
                LegacyAutoCompileMdl,
                LegacyForceReExtract,
                LegacyQcSurfaceGgx,
                QcMaterialSizes[LegacyQcMaterialSizeIndex],
                AppendLog,
                author: LegacyQcAuthor.Trim(),
                splitByCategory: LegacySplitAddonsByCategory,
                packPrefix: EffectiveLegacyPackPrefix);

            AppendLog("\n=== 全部完成！进入 GMod 重开地图或 spawn 菜单即可使用 ===");
            RefreshLegacyCatalogStatuses();
            FooterStatus = $"已一键生成 {selected.Length} 把武器";
        }
        catch (Exception ex)
        {
            AppendLog($"\n[错误] {ex.Message}");
            FooterStatus = Text.ExportFailed;
            ShowDialog(Text.LegacyQcNavigation, ex.Message, true);
        }
        finally
        {
            IsBusy = false;
            BusyMessage = "";
        }
    }

    public async Task PickLegacyQcAsync(string field)
    {
        if (field is "hands" or "weapon" or "attachments")
        {
            var files = await picker.PickFilesAsync(FilePickerPurpose.ModelPart, field == "attachments");
            if (files.Count == 0) return;
            if (field == "hands") LegacyQcHandsFile = files[0];
            else if (field == "weapon") SetLegacyQcWeapon(files[0]);
            else AddLegacyQcAttachments(files);
            return;
        }
        var current = field switch
        {
            "anims" => LegacyQcAnimationsFolder,
            "sounds" => LegacyQcSoundsFolder,
            "stats" => LegacyQcStatsFolder,
            "attsrc" => LegacyQcAttachmentSource,
            "reticles" => LegacyQcReticleFolder,
            "icons" => LegacyQcIconFolder,
            "attout" => LegacyQcAttachmentPackOutput,
            _ => LegacyQcOutputFolder,
        };
        if (await picker.PickFolderAsync(current) is not { } path) return;
        switch (field)
        {
            case "anims": LegacyQcAnimationsFolder = path; break;
            case "sounds": LegacyQcSoundsFolder = path; break;
            case "stats": LegacyQcStatsFolder = path; break;
            case "attsrc": LegacyQcAttachmentSource = path; break;
            case "reticles": LegacyQcReticleFolder = path; break;
            case "icons": LegacyQcIconFolder = path; break;
            case "attout": LegacyQcAttachmentPackOutput = path; break;
            default: LegacyQcOutputFolder = path; break;
        }
    }

    public void RemoveLegacyQcAttachment()
    {
        if (LegacyQcSelectedAttachment is { } item) LegacyQcAttachments.Remove(item);
    }

    public void DropLegacyQcPaths(IReadOnlyList<string> paths, string? field)
    {
        static string Folder(string path) => Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path;
        var casts = paths.Where(path => File.Exists(path) && path.EndsWith(".cast", StringComparison.OrdinalIgnoreCase)).ToArray();
        switch (field)
        {
            case "hands" when casts.Length > 0: LegacyQcHandsFile = casts[0]; return;
            case "weapon" when casts.Length > 0: SetLegacyQcWeapon(casts[0]); return;
            case "attachments": AddLegacyQcAttachments(casts); return;
            case "anims" when paths.Count > 0: LegacyQcAnimationsFolder = Folder(paths[0]); return;
            case "sounds" when paths.Count > 0: LegacyQcSoundsFolder = Folder(paths[0]); return;
            case "stats" when paths.Count > 0: LegacyQcStatsFolder = Folder(paths[0]); return;
            case "output" when paths.Count > 0: LegacyQcOutputFolder = Folder(paths[0]); return;
            case "attsrc" when paths.Count > 0: LegacyQcAttachmentSource = Folder(paths[0]); return;
            case "reticles" when paths.Count > 0: LegacyQcReticleFolder = Folder(paths[0]); return;
            case "icons" when paths.Count > 0: LegacyQcIconFolder = Folder(paths[0]); return;
            case "attout" when paths.Count > 0: LegacyQcAttachmentPackOutput = Folder(paths[0]); return;
            case "addon" when paths.Count > 0: LegacyAddonOutputFolder = Folder(paths[0]); return;
        }

        // Foolproof single root-folder auto-fill for Greyhound / Saluki exports (BO3 / MWR / AW / IW7)
        if (field is null && paths.Count == 1 && Directory.Exists(paths[0]))
        {
            var detected = LegacyCodTurnkeyService.AutoFillFromExportedFolder(paths[0]);
            var logLines = new List<string> { $"已自动扫描导出目录：{paths[0]}" };
            if (detected.HandsFile is not null) { LegacyQcHandsFile = detected.HandsFile; logLines.Add($"  手臂: {detected.HandsFile}"); }
            if (detected.WeaponFile is not null) { SetLegacyQcWeapon(detected.WeaponFile); logLines.Add($"  武器: {detected.WeaponFile}"); }
            if (detected.Attachments.Count > 0) { AddLegacyQcAttachments(detected.Attachments); logLines.Add($"  附加部件: {detected.Attachments.Count} 个"); }
            if (detected.AnimationsFolder is not null) { LegacyQcAnimationsFolder = detected.AnimationsFolder; logLines.Add($"  动画目录: {detected.AnimationsFolder}"); }
            if (detected.SoundsFolder is not null) { LegacyQcSoundsFolder = detected.SoundsFolder; logLines.Add($"  音效目录: {detected.SoundsFolder}"); }
            if (detected.StatsFolder is not null) { LegacyQcStatsFolder = detected.StatsFolder; logLines.Add($"  数据目录: {detected.StatsFolder}"); }
            if (detected.AttachmentSource is not null) { LegacyQcAttachmentSource = detected.AttachmentSource; logLines.Add($"  配件目录: {detected.AttachmentSource}"); }
            if (detected.IconFolder is not null) { LegacyQcIconFolder = detected.IconFolder; logLines.Add($"  图标目录: {detected.IconFolder}"); }
            if (detected.ReticleFolder is not null) { LegacyQcReticleFolder = detected.ReticleFolder; logLines.Add($"  准星目录: {detected.ReticleFolder}"); }
            LegacyQcLog = string.Join("\n", logLines);
            FooterStatus = "已自动填充导出目录中的老 COD 资源";
            return;
        }

        var unrecognized = 0;
        foreach (var path in paths)
        {
            if (Directory.Exists(path)) { LegacyQcAnimationsFolder = path; continue; }
            if (!casts.Contains(path)) { unrecognized++; continue; }
            ModelPartClassification classification;
            try { classification = ModelPartClassifier.Classify(path); }
            catch (InvalidDataException) { LegacyQcAnimationsFolder = Folder(path); continue; }
            catch (Exception) { unrecognized++; continue; }
            switch (classification.Kind)
            {
                case ModelPartKind.ViewHands: LegacyQcHandsFile = path; break;
                case ModelPartKind.Weapon when string.IsNullOrWhiteSpace(LegacyQcWeaponFile) || !File.Exists(LegacyQcWeaponFile): SetLegacyQcWeapon(path); break;
                default: AddLegacyQcAttachments([path]); break;
            }
        }
        if (unrecognized > 0) FooterStatus = Text.QcDropIgnored;
    }

    private void SetLegacyQcWeapon(string path)
    {
        LegacyQcWeaponFile = path;
        IReadOnlyList<string> siblings;
        try { siblings = AlchemyStars.Engine.QcAttachments.Siblings(path); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return; }
        var before = LegacyQcAttachments.Count;
        AddLegacyQcAttachments(siblings);
        if (LegacyQcAttachments.Count > before)
            FooterStatus = string.Format(System.Globalization.CultureInfo.CurrentCulture, Text.QcAttachmentsFound, LegacyQcAttachments.Count - before);
    }

    private void AddLegacyQcAttachments(IEnumerable<string> files)
    {
        foreach (var file in files.Where(file => !LegacyQcAttachments.Contains(file, StringComparer.OrdinalIgnoreCase)
            && !string.Equals(file, LegacyQcWeaponFile, StringComparison.OrdinalIgnoreCase)))
            LegacyQcAttachments.Add(file);
    }

    internal async Task FillLegacyQcPrintNameAsync()
    {
        var file = LegacyQcWeaponFile;
        if (string.IsNullOrWhiteSpace(file) || !await WaitForCodWeaponDbAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(true)) return;
        if (file != LegacyQcWeaponFile || codCatalog?.MatchAsset(file) is not { } match) return;
        if (LegacyQcPrintName.Length > 0 && LegacyQcPrintName != legacyQcAutoPrintName) return;
        LegacyQcPrintName = legacyQcAutoPrintName = match.Name;
        FooterStatus = string.Format(System.Globalization.CultureInfo.CurrentCulture, Text.QcPrintNameMatched, match.Name, match.GameLabel, match.Codename);
    }

    internal void SaveLegacyQcToWorkspace() => Workspace.LegacyQc = new()
    {
        HandsFile = LegacyQcHandsFile,
        WeaponFile = LegacyQcWeaponFile,
        Attachments = [.. LegacyQcAttachments],
        AnimationsFolder = LegacyQcAnimationsFolder,
        SoundsFolder = LegacyQcSoundsFolder,
        StatsFolder = LegacyQcStatsFolder,
        OutputFolder = LegacyQcOutputFolder,
        AttachmentSource = LegacyQcAttachmentSource,
        ReticleFolder = LegacyQcReticleFolder,
        IconFolder = LegacyQcIconFolder,
        AttachmentPackOutput = LegacyQcAttachmentPackOutput,
        ModelPath = LegacyQcModelName,
        MaterialsPath = LegacyQcMaterialsPath,
        PrintName = LegacyQcPrintName,
        Target = (int)LegacyQcTarget,
        SubCategory = LegacyQcSubCategoryValue,
        Category = LegacyQcCategory,
        Author = LegacyQcAuthor,
        SplitAddonsByCategory = LegacySplitAddonsByCategory,
        AddonPackPrefix = EffectiveLegacyPackPrefix,
        ConvertMaterials = LegacyQcConvertMaterials,
        SurfaceGgx = LegacyQcSurfaceGgx,
        MaterialMaxSize = QcMaterialSizes[LegacyQcMaterialSizeIndex],
        IncludeHands = LegacyQcIncludeHands,
    };

    private void LoadLegacyQcFromWorkspace()
    {
        var qc = Workspace.LegacyQc ?? new() { Target = (int)QcTarget.Cw25 };
        LegacyQcPrintName = qc.PrintName ?? ""; legacyQcAutoPrintName = "";
        LegacyQcHandsFile = qc.HandsFile; LegacyQcWeaponFile = qc.WeaponFile;
        LegacyQcAttachments.Clear();
        foreach (var file in qc.Attachments ?? []) LegacyQcAttachments.Add(file);
        LegacyQcAnimationsFolder = qc.AnimationsFolder;
        LegacyQcSoundsFolder = qc.SoundsFolder ?? "";
        LegacyQcStatsFolder = qc.StatsFolder ?? "";
        LegacyQcOutputFolder = qc.OutputFolder;
        LegacyQcAttachmentSource = qc.AttachmentSource;
        LegacyQcReticleFolder = qc.ReticleFolder;
        LegacyQcIconFolder = qc.IconFolder ?? "";
        LegacyQcAttachmentPackOutput = qc.AttachmentPackOutput;
        LegacyQcModelName = qc.ModelPath;
        LegacyQcMaterialsPath = qc.MaterialsPath;
        var savedTarget = Array.IndexOf(LegacyQcTargets, (QcTarget)qc.Target);
        LegacyQcTargetIndex = savedTarget >= 0 ? savedTarget : 0;
        LegacyQcSubCategoryIndex = Array.IndexOf(MwBaseLua.SubCategories, qc.SubCategory ?? "") + 1;
        LegacyQcCategory = qc.Category ?? "";
        LegacyQcAuthor = qc.Author ?? "";
        legacySplitAddonsByCategory = qc.SplitAddonsByCategory;
        legacyAddonPackPrefix = string.IsNullOrWhiteSpace(qc.AddonPackPrefix) ? "cw25_iw7" : qc.AddonPackPrefix.Trim();
        OnPropertyChanged(nameof(LegacySplitAddonsByCategory));
        OnPropertyChanged(nameof(LegacyAddonPackPrefix));
        LegacyQcConvertMaterials = qc.ConvertMaterials;
        LegacyQcSurfaceGgx = qc.SurfaceGgx;
        LegacyQcIncludeHands = qc.IncludeHands;
        LegacyQcMaterialSizeIndex = Math.Max(0, Array.IndexOf(QcMaterialSizes, qc.MaterialMaxSize));
        LegacyQcLog = "";
    }

    public async Task GenerateLegacyQcAsync()
    {
        if (IsBusy) return;
        EnsureLegacyInitialized();
        try
        {
            if (!File.Exists(LegacyQcHandsFile) || !File.Exists(LegacyQcWeaponFile) || !Directory.Exists(LegacyQcAnimationsFolder))
                throw new InvalidDataException(Text.QcMissingInput);

            var outDir = LegacyQcOutputFolder;
            if (string.IsNullOrWhiteSpace(outDir))
            {
                var stem = Path.GetFileNameWithoutExtension(LegacyQcWeaponFile);
                outDir = Path.Combine(legacyEnv!.ExportsIw7Dir, "manual_out", stem);
                LegacyQcOutputFolder = outDir;
            }

            IsBusy = true; BusyMessage = Text.QcGenerating;
            IReadOnlyList<ModelPartSpec> parts =
            [
                new(LegacyQcHandsFile, ModelPartKind.ViewHands),
                new(LegacyQcWeaponFile, ModelPartKind.Weapon),
                .. LegacyQcAttachments.Select(file => new ModelPartSpec(file, ModelPartKind.Attachment)),
            ];
            var request = new QcProjectRequest(
                parts,
                LegacyQcAnimationsFolder,
                LocomotionDirectory: "",
                outDir,
                LegacyQcModelName.Trim(),
                LegacyQcMaterialsPath.Trim(),
                LegacyQcTarget,
                Scale: null,
                ConvertMaterials: LegacyQcConvertMaterials,
                MaterialMaxSize: QcMaterialSizes[LegacyQcMaterialSizeIndex],
                IncludeHands: LegacyQcIncludeHands,
                PrintName: LegacyQcPrintName.Trim(),
                SoundDirectory: LegacyQcSoundsFolder.Trim(),
                MwLayout: QcMwLayout.SingleFile,
                GripDirectory: LegacyQcAttachmentSource.Trim(),
                StatsFile: LegacyQcStatsFolder.Trim(),
                IconDirectory: LegacyQcIconFolder.Trim(),
                BlueprintDirectory: "",
                BlueprintFilled: null,
                SubCategory: LegacyQcSubCategoryValue,
                Category: LegacyQcCategory.Trim(),
                Trivia: null,
                SurfaceGgx: LegacyQcSurfaceGgx,
                Author: LegacyQcAuthor.Trim());
            var result = await Task.Run(() => QcProjectGenerator.Generate(request));
            var sb = new StringBuilder();
            sb.AppendLine($"{result.ViewModelQc}\n{result.WorldModelQc}\n\n{Text.QcSequences} ({result.Sequences.Count}): {string.Join(", ", result.Sequences)}");
            sb.AppendLine($"\n{Text.QcLayers} ({result.Layers.Count}): {string.Join(", ", result.Layers)}");
            if (result.MissingLayers.Count > 0) sb.AppendLine($"\n{Text.QcMissingLayers}: {string.Join(", ", result.MissingLayers)}");
            if (result.Notes is { Count: > 0 } notes) sb.AppendLine("\n" + string.Join("\n", notes));
            if (result.Sounds is { } sounds)
                sb.AppendLine($"\n{Text.QcSounds} ({sounds.Aliases.Count}/{sounds.Aliases.Count + sounds.Missing.Count})");
            if (result.LuaDirectory is { } lua) sb.AppendLine($"\nLua: {lua}");

            if (LegacyAutoCompileMdl && legacyEnv is { HasStudioMdl: true } env && !string.IsNullOrWhiteSpace(LegacyAddonOutputFolder))
            {
                BusyMessage = "正在使用 studiomdl 编译手动模式模型并安装到 GMod 插件…";
                sb.AppendLine("\n[自动编译] 调用隔离 studiomdl.exe…");
                var qcsToCompile = new List<string> { result.ViewModelQc, result.WorldModelQc };
                if (result.AttachmentQcs is { Count: > 0 }) qcsToCompile.AddRange(result.AttachmentQcs);
                var manualSlug = Path.GetFileName(result.ViewModelQc).Replace("weapon_viewmodel", "", StringComparison.OrdinalIgnoreCase);
                var targetDir = LegacyAddonOutputFolder;
                string? slugOnly = null;
                if (LegacySplitAddonsByCategory)
                {
                    var (addonsRoot, prefix) = LegacyCodTurnkeyService.ResolveAddonsRootAndPrefix(LegacyAddonOutputFolder, EffectiveLegacyPackPrefix, env);
                    var sub = LegacyQcSubCategoryValue.Length > 0 ? LegacyQcSubCategoryValue : "Assault Rifles";
                    targetDir = LegacyCodTurnkeyService.GetCategoryPackDir(addonsRoot, prefix, sub);
                    var swepLua = Directory.Exists(Path.Combine(outDir, "lua", "weapons"))
                        ? Directory.GetDirectories(Path.Combine(outDir, "lua", "weapons"))
                            .Select(Path.GetFileName)
                            .FirstOrDefault(n => n is not null && n.StartsWith("cw_", StringComparison.OrdinalIgnoreCase))
                        : null;
                    slugOnly = swepLua is not null ? swepLua[3..] : null;
                }
                await LegacyCodTurnkeyService.CompileQcsAndDeployAsync(
                    env.StudioMdlExe,
                    qcsToCompile,
                    outDir,
                    targetDir,
                    line => sb.AppendLine(line),
                    weaponSlugOnly: slugOnly);
                if (LegacySplitAddonsByCategory)
                    LegacyCodTurnkeyService.WriteAddonJson(targetDir, LegacyCodTurnkeyService.ResolvePackInfo(LegacyQcSubCategoryValue).TitleSuffix);
                sb.AppendLine($"已部署到 GMod 插件：{targetDir}");
                RefreshLegacyCatalogStatuses();
            }

            LegacyQcLog = sb.ToString();
            FooterStatus = Text.QcDone;
        }
        catch (Exception ex) { FooterStatus = Text.ExportFailed; ShowDialog(Text.LegacyQcNavigation, ex.Message, true); }
        finally { IsBusy = false; BusyMessage = ""; }
    }

    public async Task GenerateLegacyAttachmentPackAsync()
    {
        if (IsBusy) return;
        EnsureLegacyInitialized();
        try
        {
            if (!Directory.Exists(LegacyQcAttachmentSource) || string.IsNullOrWhiteSpace(LegacyQcAttachmentPackOutput))
                throw new InvalidDataException(Text.QcAttachmentPackMissing);
            IsBusy = true; BusyMessage = Text.QcGeneratingAttachmentPack;
            var casts = FindLegacyAttachmentCasts(LegacyQcAttachmentSource);
            var request = new MwAttachmentPackRequest(
                casts,
                LegacyQcReticleFolder.Trim(),
                LegacyQcAttachmentPackOutput.Trim(),
                QcMaterialSizes[LegacyQcMaterialSizeIndex],
                LegacyQcStatsFolder.Trim(),
                LegacyQcIconFolder.Trim(),
                Target: LegacyQcTarget,
                SurfaceGgx: LegacyQcSurfaceGgx);
            var result = await Task.Run(() => QcProjectGenerator.GenerateAttachmentPack(request));
            var sb = new StringBuilder();
            sb.AppendLine($"{Text.QcAttachmentPackDone} ({result.Qcs.Count} QC, {result.LuaFiles.Count} lua)");

            if (LegacyAutoCompileMdl && legacyEnv is { HasStudioMdl: true } env && !string.IsNullOrWhiteSpace(LegacyAddonOutputFolder))
            {
                var qcs = result.Qcs.Where(qc => !qc.EndsWith("_hide.qc", StringComparison.OrdinalIgnoreCase)).ToArray();
                var packTargetDir = LegacyAddonOutputFolder;
                if (LegacySplitAddonsByCategory)
                {
                    var (addonsRoot, prefix) = LegacyCodTurnkeyService.ResolveAddonsRootAndPrefix(LegacyAddonOutputFolder, EffectiveLegacyPackPrefix, env);
                    packTargetDir = LegacyCodTurnkeyService.GetSharedPackDir(addonsRoot, prefix);
                    CodParticleGenerator.GenerateCw25MuzzleParticles(LegacyQcAttachmentPackOutput.Trim(), LegacyQcIconFolder.Trim());
                    CodMaterialConverter.EnsureCw25SharedEnvmaps(Path.Combine(LegacyQcAttachmentPackOutput.Trim(), "materials", "cod_attachments"), "cod_attachments/");
                }
                sb.AppendLine($"\n[自动编译] 正在编译 {qcs.Length} 个配件模型到 {packTargetDir}…");
                await LegacyCodTurnkeyService.CompileQcsAndDeployAsync(
                    env.StudioMdlExe,
                    qcs,
                    LegacyQcAttachmentPackOutput.Trim(),
                    packTargetDir,
                    line => sb.AppendLine(line));
                if (LegacySplitAddonsByCategory)
                    LegacyCodTurnkeyService.WriteAddonJson(packTargetDir, LegacyCodTurnkeyService.SharedPackInfo.TitleSuffix);
            }

            sb.AppendLine().Append(string.Join("\n", result.Log));
            LegacyQcLog = sb.ToString();
            FooterStatus = Text.QcAttachmentPackDone;
        }
        catch (Exception ex) { FooterStatus = Text.ExportFailed; ShowDialog(Text.LegacyQcNavigation, ex.Message, true); }
        finally { IsBusy = false; BusyMessage = ""; }
    }

    private static string[] FindLegacyAttachmentCasts(string directory)
    {
        var lod0 = Directory.GetFiles(directory, "*_LOD0.cast", SearchOption.AllDirectories)
            .Where(QcProjectGenerator.IsAttachmentPackCast).ToArray();
        if (lod0.Length > 0) return lod0;
        return Directory.GetFiles(directory, "*.cast", SearchOption.AllDirectories)
            .Where(path => !LowerLodCast().IsMatch(Path.GetFileNameWithoutExtension(path)) && QcProjectGenerator.IsAttachmentPackCast(path))
            .ToArray();
    }

    [GeneratedRegex(@"_LOD[1-9]\d*$", RegexOptions.IgnoreCase)]
    private static partial Regex LowerLodCast();
}

public sealed partial class UiText
{
    public string LegacyQcNavigation => L("老 COD QC", "Legacy COD QC");
    public string LegacyQcNavigationTooltip => L("老 COD 一键生成器（COD16 以前：全自动解包、转贴图、生成 CW 2.5 与编译进 GMod）", "Legacy COD Turnkey Builder (Pre-COD16: auto extract, convert, build CW 2.5 and compile to GMod)");
    public string LegacyQcHeader => L("老 COD 一键 GMod 生成器（COD16 以前）", "Legacy COD Turnkey GMod Builder (Pre-COD16)");
    public string LegacyQcAuthorLabel => L("作者名（SWEP.Author，留空 = Alchemy Stars）", "Author (SWEP.Author, blank = Alchemy Stars)");
    public string LegacyQcHelp => L("全包一键模式：勾选下面的老 COD 武器直接生成完整 CW 2.5 插件并自动编译进 GMod（后续将加入 MWC）。也可把任意 Greyhound / Saluki 导出的根文件夹直接拖入本页，自动填好下方高级路径。", "Turnkey one-click mode: check weapons below to auto-extract assets, build CW 2.5 Lua/icons/particles, compile .mdl files via studiomdl, and install into your GMod addon. MWC coming soon. You can also drop any exported weapon root folder here to auto-fill manual fields.");
    public string LegacyQcTargetCw25Help => L("CW 2.5：生成共享配件包、v_/w_ 武器 QC+MDL、9lbw 贴图、HUD/菜单图标、原生 .pcf 枪口火焰粒子与完整 Lua。（MWC 将在后续加入）", "CW 2.5: generates shared attachment pack, v_/w_ weapon models, 9lbw materials, HUD/menu icons, native .pcf muzzle particles & Lua. (MWC coming soon.)");
    public string LegacyQcWeaponFile => L("武器主体 CAST（如 iw7_nv4_vm / vm_*）", "Weapon CAST (e.g. iw7_nv4_vm / vm_*)");
    public string LegacyQcAttachments => L("附加部件 CAST（可选；武器专属 Bodygroup 部件，公共配件请走下方配件包）", "Extra weapon part CASTs (optional; weapon-specific bodygroups)");
    public string LegacyQcAttachmentSource => L("配件 CAST 目录（saluki / Greyhound 导出的 vm 配件目录，同时用于提取前握把 IK 姿势）", "Attachment CAST folder (saluki / Greyhound exported vm attachments)");
    public string LegacyQcIconFolder => L("图标与粒子贴图目录（可选，如 iw7_icons/images；会自动探测同级 iw7_vfx/images 生成 .pcf 开火粒子）", "Icon & VFX folder (optional, e.g. iw7_icons/images)");
    public string LegacyQcStatsFolder => L("武器数据目录（可选，如 iw7_stats；填入伤害、射速、后坐力、配件修正与描述）", "Weapon stats folder (optional, e.g. iw7_stats)");
    public string LegacyRefreshEnv => L("刷新检测", "Refresh");
    public string LegacyRefreshEnvName => L("刷新环境检测", "Refresh environment detection");
    public string LegacyAddonFolderLabel => L("GMod 插件输出目录（拆包模式下指向 addons 根目录）", "GMod addon output folder (addons root in split mode)");
    public string LegacySplitByCategoryLabel => L("按枪种拆分为独立插件包（1 个 Shared Content + 7 个枪种包，含 addon.json）", "Split into separate addon packs by weapon class (1 Shared Content + 7 packs, with addon.json)");
    public string LegacyPackPrefixLabel => L("拆包文件夹前缀（如 cw25_iw7 → cw25_iw7_shared / cw25_iw7_smgs）", "Split pack folder prefix (e.g. cw25_iw7 -> cw25_iw7_shared / cw25_iw7_smgs)");
    public string LegacyBrowseAddonTip => L("选择 GMod 插件目录", "Choose GMod addon folder");
    public string LegacyOpenAddon => L("打开目录", "Open Folder");
    public string LegacyOpenAddonName => L("打开 GMod 插件目录", "Open GMod addon folder");
    public string LegacyTurnkeyCardTitle => L("一键勾选武器生成 GMod 插件（全自动解包 + 转贴图 + 图标 + 粒子 + 编译 MDL）", "One-click weapon checklist (auto-extract + textures + icons + particles + compile MDL)");
    public string LegacySelectedCountFormat => L("已勾选 {0} 把武器 / 共 {1} 把可用 IW7 武器", "{0} selected / {1} available IW7 weapons");
    public string LegacySearchPlaceholder => L("搜索武器名或代号（如 R3K / KBAR / Volk / NV4）", "Search weapon name or ID (e.g. R3K / KBAR / Volk / NV4)");
    public string LegacySearchName => L("搜索武器", "Search weapons");
    public string LegacyFilterByClassName => L("按枪种筛选", "Filter by weapon class");
    public string LegacyClassAll => L("全部", "All");
    public string LegacySelectAllFiltered => L("全选当前", "Select All");
    public string LegacyClearSelection => L("清空", "Clear");
    public string LegacyWeaponListName => L("IW7 可用武器列表", "Available IW7 weapons");
    public string LegacyAutoCompileLabel => L("自动调用 GMod studiomdl.exe 编译 .mdl 并直接安装到插件目录（进游戏即玩）", "Compile .mdl via GMod studiomdl.exe and install directly into the addon folder");
    public string LegacyForceReExtractLabel => L("强制重新从游戏解包已缓存的武器资源", "Force re-extract cached weapon assets from game files");
    public string LegacyBuildSelectedButton => L("一键全自动生成并安装选中武器到 GMod", "Build & Install Selected Weapons to GMod");
    public string LegacyManualExpanderHeader => L("其他老 COD 导出目录拖入 / 高级手动模式（BO3 / MWR / AW 等）", "Drop Exported Folder / Advanced Manual Mode (BO3 / MWR / AW...)");
    public string LegacyManualDropHelp => L("可直接将任意已导出的老 COD 武器根文件夹拖入本页，会自动识别手臂、武器、动画、音效与配件目录。", "Drop any exported legacy CoD weapon root folder onto this page to auto-detect hands, weapon, animations, sounds, and attachments.");
    public string LegacyOutputPlaceholder => L("留空自动使用中间目录", "Leave blank to use default staging directory");
    public string LegacySalukiReady => L("SalukiCli 就绪", "SalukiCli ready");
    public string LegacySalukiMissing => L("未找到 SalukiCli", "SalukiCli not found");
    public string LegacyIw7Ready => L("IW7 游戏库已连接", "IW7 game connected");
    public string LegacyIw7Missing => L("未找到 IW7 游戏目录", "IW7 game not found");
    public string LegacyStudioMdlReady => L("studiomdl.exe 就绪", "studiomdl.exe ready");
    public string LegacyStudioMdlMissing => L("未找到 studiomdl.exe", "studiomdl.exe not found");
    public string LegacyEnvSummaryFormat => L("{0} · {1} · {2} · 已索引 {3} 把可用武器", "{0} · {1} · {2} · {3} weapons indexed");
}

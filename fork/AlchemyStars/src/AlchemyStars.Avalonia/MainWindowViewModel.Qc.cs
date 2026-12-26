using System.Collections.ObjectModel;

namespace AlchemyStars.Avalonia;

public sealed partial class MainWindowViewModel
{
    private string qcHandsFile = "", qcWeaponFile = "", qcAnimationsFolder = "", qcLocomotionFolder = "", qcSoundsFolder = "", qcStatsFolder = "", qcAmmoFile = "", qcOutputFolder = "";
    private string qcAttachmentSource = "", qcReticleFolder = "", qcIconFolder = "", qcBlueprintFolder = "", qcAttachmentPackOutput = "";
    private string qcModelName = "", qcMaterialsPath = "", qcPrintName = "", qcAutoPrintName = "", qcLog = "";
    private string? qcSelectedAttachment;
    public bool IsQcPage => SelectedPage == WorkspacePage.QcGenerator;
    public bool IsLegacyQcPage => SelectedPage == WorkspacePage.LegacyQcGenerator;
    public bool IsAnyQcPage => IsQcPage || IsLegacyQcPage;
    // The model merger works on folders; the QC page saves its inputs in the project file.
    public bool ShowsProjectToolbar => !IsModelMergerPage;
    public string QcHandsFile { get => qcHandsFile; set { qcHandsFile = value ?? ""; OnPropertyChanged(); } }
    public string QcWeaponFile { get => qcWeaponFile; set { qcWeaponFile = value ?? ""; OnPropertyChanged(); _ = FillQcPrintNameAsync(); } }
    public string QcPrintName { get => qcPrintName; set { qcPrintName = value ?? ""; OnPropertyChanged(); } }
    private string qcCategory = "";
    public string QcCategory { get => qcCategory; set { qcCategory = value ?? ""; OnPropertyChanged(); } }
    // ARC9 SWEP.Trivia; blank manufacturer/caliber are filled from the CoD dump, blank country/weight are left out.
    public string QcTriviaManufacturer { get; set; } = "";
    public string QcTriviaCaliber { get; set; } = "";
    public string QcTriviaCountry { get; set; } = "";
    public string QcTriviaWeight { get; set; } = "";
    public ObservableCollection<string> QcAttachments { get; } = [];
    public string? QcSelectedAttachment { get => qcSelectedAttachment; set { qcSelectedAttachment = value; OnPropertyChanged(); } }
    public string QcAnimationsFolder { get => qcAnimationsFolder; set { qcAnimationsFolder = value ?? ""; OnPropertyChanged(); } }
    public string QcLocomotionFolder { get => qcLocomotionFolder; set { qcLocomotionFolder = value ?? ""; OnPropertyChanged(); } }
    public string QcAmmoFile { get => qcAmmoFile; set { qcAmmoFile = value ?? ""; OnPropertyChanged(); } }
    public string QcAttachmentSource { get => qcAttachmentSource; set { qcAttachmentSource = value ?? ""; OnPropertyChanged(); } }
    public string QcReticleFolder { get => qcReticleFolder; set { qcReticleFolder = value ?? ""; OnPropertyChanged(); } }
    public string QcIconFolder { get => qcIconFolder; set { qcIconFolder = value ?? ""; OnPropertyChanged(); } }
    public string QcBlueprintFolder { get => qcBlueprintFolder; set { qcBlueprintFolder = value ?? ""; OnPropertyChanged(); } }
    public string QcAttachmentPackOutput { get => qcAttachmentPackOutput; set { qcAttachmentPackOutput = value ?? ""; OnPropertyChanged(); } }
    public string QcSoundsFolder { get => qcSoundsFolder; set { qcSoundsFolder = value ?? ""; OnPropertyChanged(); } }
    public string QcStatsFolder { get => qcStatsFolder; set { qcStatsFolder = value ?? ""; OnPropertyChanged(); } }
    public string QcOutputFolder { get => qcOutputFolder; set { qcOutputFolder = value ?? ""; OnPropertyChanged(); } }
    public string QcModelName { get => qcModelName; set { qcModelName = value ?? ""; OnPropertyChanged(); } }
    public string QcMaterialsPath { get => qcMaterialsPath; set { qcMaterialsPath = value ?? ""; OnPropertyChanged(); } }
    public string QcLog { get => qcLog; private set { qcLog = value; OnPropertyChanged(); } }
    private int qcTargetIndex;
    public string[] QcTargetOptions => ["MW Base (Modern Wokefare)", "ARC9"];
    public int QcTargetIndex
    {
        get => qcTargetIndex;
        set
        {
            qcTargetIndex = Math.Clamp(value, 0, 1);
            OnPropertyChanged();
            OnPropertyChanged(nameof(QcTargetHelp));
            OnPropertyChanged(nameof(QcIsMwBase));
            OnPropertyChanged(nameof(QcIsArc9));
            OnPropertyChanged(nameof(QcShowCategory));
            OnPropertyChanged(nameof(QcCategoryLabel));
            OnPropertyChanged(nameof(QcCategoryPlaceholder));
        }
    }
    private int qcMwLayoutIndex;
    public bool QcIsMwBase => qcTargetIndex == 0;
    public bool QcIsArc9 => qcTargetIndex == 1;
    public bool QcShowCategory => QcIsArc9;
    public string QcCategoryLabel => Text.QcCategory;
    public string QcCategoryPlaceholder => "ARC9 - MW2023";
    public int QcMwLayoutIndex { get => qcMwLayoutIndex; set { qcMwLayoutIndex = Math.Clamp(value, 0, 1); OnPropertyChanged(); } }
    // 0 = detect from the CoD class segment of the receiver name (sm_ -> Submachine Guns).
    private int qcSubCategoryIndex;
    public int QcSubCategoryIndex { get => qcSubCategoryIndex; set { qcSubCategoryIndex = Math.Clamp(value, 0, MwBaseLua.SubCategories.Length); OnPropertyChanged(); } }
    private string QcSubCategoryValue => QcSubCategoryIndex > 0 ? MwBaseLua.SubCategories[QcSubCategoryIndex - 1] : "";
    private double qcWalkScale = 1, qcJogScale = 1, qcSprintScale = 0.5, qcSuperSprintScale = 0.5;
    private bool qcConvertMaterials = true;
    private bool qcSurfaceGgx;
    private bool qcIncludeHands;
    public bool QcIncludeHands { get => qcIncludeHands; set { qcIncludeHands = value; OnPropertyChanged(); } }
    private int qcMaterialSizeIndex = 1;
    private static readonly int[] QcMaterialSizes = [1024, 2048, 4096];
    public bool QcConvertMaterials { get => qcConvertMaterials; set { qcConvertMaterials = value; OnPropertyChanged(); } }
    public bool QcSurfaceGgx { get => qcSurfaceGgx; set { qcSurfaceGgx = value; OnPropertyChanged(); } }
    public string[] QcMaterialSizeOptions => ["1024", "2048", "4096"];
    public int QcMaterialSizeIndex { get => qcMaterialSizeIndex; set { qcMaterialSizeIndex = Math.Clamp(value, 0, 2); OnPropertyChanged(); } }
    public double QcWalkScale { get => qcWalkScale; set { qcWalkScale = Math.Clamp(value, 0, 1.5); OnPropertyChanged(); } }
    public double QcJogScale { get => qcJogScale; set { qcJogScale = Math.Clamp(value, 0, 1.5); OnPropertyChanged(); } }
    public double QcSprintScale { get => qcSprintScale; set { qcSprintScale = Math.Clamp(value, 0, 1.5); OnPropertyChanged(); } }
    public double QcSuperSprintScale { get => qcSuperSprintScale; set { qcSuperSprintScale = Math.Clamp(value, 0, 1.5); OnPropertyChanged(); } }
    public string QcTargetHelp => qcTargetIndex switch
    {
        1 => Text.QcTargetArc9Help,
        _ => Text.QcTargetMwHelp,
    };

    public async Task PickQcAsync(string field)
    {
        if (field is "hands" or "weapon" or "attachments" or "ammo")
        {
            var files = await picker.PickFilesAsync(FilePickerPurpose.ModelPart, field == "attachments");
            if (files.Count == 0) return;
            if (field == "hands") QcHandsFile = files[0];
            else if (field == "weapon") SetQcWeapon(files[0]);
            else if (field == "ammo") QcAmmoFile = files[0];
            else AddQcAttachments(files);
            return;
        }
        var current = field switch
        {
            "anims" => QcAnimationsFolder, "loco" => QcLocomotionFolder, "sounds" => QcSoundsFolder, "stats" => QcStatsFolder, "attsrc" => QcAttachmentSource,
            "reticles" => QcReticleFolder, "icons" => QcIconFolder, "blueprints" => QcBlueprintFolder, "attout" => QcAttachmentPackOutput, _ => QcOutputFolder,
        };
        if (await picker.PickFolderAsync(current) is not { } path) return;
        switch (field)
        {
            case "anims": QcAnimationsFolder = path; break;
            case "loco": QcLocomotionFolder = path; break;
            case "sounds": QcSoundsFolder = path; break;
            case "stats": QcStatsFolder = path; break;
            case "attsrc": QcAttachmentSource = path; break;
            case "reticles": QcReticleFolder = path; break;
            case "icons": QcIconFolder = path; break;
            case "blueprints": QcBlueprintFolder = path; break;
            case "attout": QcAttachmentPackOutput = path; break;
            default: QcOutputFolder = path; break;
        }
    }

    public void RemoveQcAttachment()
    {
        if (QcSelectedAttachment is { } item) QcAttachments.Remove(item);
    }

    /// <summary>
    /// Fills QC inputs from dropped paths. A named field takes the drop directly (folder fields accept a
    /// folder or any file inside it). Without a field, model CASTs are classified (hands / receiver /
    /// attachment) and animation CASTs or folders set the animations folder.
    /// </summary>
    public void DropQcPaths(IReadOnlyList<string> paths, string? field)
    {
        static string Folder(string path) => Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path;
        var casts = paths.Where(path => File.Exists(path) && path.EndsWith(".cast", StringComparison.OrdinalIgnoreCase)).ToArray();
        switch (field)
        {
            case "hands" when casts.Length > 0: QcHandsFile = casts[0]; return;
            case "weapon" when casts.Length > 0: SetQcWeapon(casts[0]); return;
            case "ammo" when casts.Length > 0: QcAmmoFile = casts[0]; return;
            case "attachments": AddQcAttachments(casts); return;
            case "anims" when paths.Count > 0: QcAnimationsFolder = Folder(paths[0]); return;
            case "loco" when paths.Count > 0: QcLocomotionFolder = Folder(paths[0]); return;
            case "sounds" when paths.Count > 0: QcSoundsFolder = Folder(paths[0]); return;
            case "stats" when paths.Count > 0: QcStatsFolder = Folder(paths[0]); return;
            case "output" when paths.Count > 0: QcOutputFolder = Folder(paths[0]); return;
            case "attsrc" when paths.Count > 0: QcAttachmentSource = Folder(paths[0]); return;
            case "reticles" when paths.Count > 0: QcReticleFolder = Folder(paths[0]); return;
            case "icons" when paths.Count > 0: QcIconFolder = Folder(paths[0]); return;
            case "blueprints" when paths.Count > 0: QcBlueprintFolder = Folder(paths[0]); return;
            case "attout" when paths.Count > 0: QcAttachmentPackOutput = Folder(paths[0]); return;
        }
        var unrecognized = 0;
        foreach (var path in paths)
        {
            if (Directory.Exists(path)) { QcAnimationsFolder = path; continue; }
            if (!casts.Contains(path)) { unrecognized++; continue; }
            if (QcAmmoFiller.IsAmmo(path)) { QcAmmoFile = path; continue; }
            ModelPartClassification classification;
            try { classification = ModelPartClassifier.Classify(path); }
            catch (InvalidDataException) { QcAnimationsFolder = Folder(path); continue; } // no model node = animation clip
            catch (Exception) { unrecognized++; continue; }
            switch (classification.Kind)
            {
                case ModelPartKind.ViewHands: QcHandsFile = path; break;
                case ModelPartKind.Weapon when string.IsNullOrWhiteSpace(QcWeaponFile) || !File.Exists(QcWeaponFile): SetQcWeapon(path); break;
                default: AddQcAttachments([path]); break;
            }
        }
        if (unrecognized > 0) FooterStatus = Text.QcDropIgnored;
    }

    /// <summary>
    /// Sets the receiver picked or dropped by the user and adds the same weapon's other exported parts
    /// (QcAttachments.Siblings: vm_jup_jp03_sm_pmike_* next to vm_jup_jp03_sm_pmike_rec_000). Removed parts stay removed
    /// until the receiver is set again. Project loading assigns QcWeaponFile directly, so saved lists are kept as is.
    /// </summary>
    private void SetQcWeapon(string path)
    {
        QcWeaponFile = path;
        IReadOnlyList<string> siblings;
        try { siblings = AlchemyStars.Engine.QcAttachments.Siblings(path); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return; }
        var before = QcAttachments.Count;
        AddQcAttachments(siblings);
        if (QcAttachments.Count > before)
            FooterStatus = string.Format(System.Globalization.CultureInfo.CurrentCulture, Text.QcAttachmentsFound, QcAttachments.Count - before);
        var fileDir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (fileDir is not null)
        {
            var modelsDir = Path.GetDirectoryName(fileDir);
            var rootDir = modelsDir is not null && string.Equals(Path.GetFileName(modelsDir), "models", StringComparison.OrdinalIgnoreCase)
                ? Path.GetDirectoryName(modelsDir) ?? fileDir
                : fileDir;
            if (string.IsNullOrWhiteSpace(QcLocomotionFolder) && AlchemyStars.Engine.QcAttachments.FindNearbyLocomotionDir(rootDir) is { Length: > 0 } locoDir)
                QcLocomotionFolder = locoDir;
            if (string.IsNullOrWhiteSpace(QcSoundsFolder) && AlchemyStars.Engine.QcAttachments.FindNearbySoundsDir(rootDir) is { Length: > 0 } soundsDir)
                QcSoundsFolder = soundsDir;
            if (string.IsNullOrWhiteSpace(QcStatsFolder) && AlchemyStars.Engine.QcAttachments.FindNearbyStatsDir(rootDir) is { Length: > 0 } statsDir)
                QcStatsFolder = statsDir;
            if (string.IsNullOrWhiteSpace(QcIconFolder) && AlchemyStars.Engine.QcAttachments.FindNearbyIconsDir(rootDir) is { Length: > 0 } iconDir)
                QcIconFolder = iconDir;
        }
    }

    private void AddQcAttachments(IEnumerable<string> files)
    {
        foreach (var file in files.Where(file => !QcAttachments.Contains(file, StringComparer.OrdinalIgnoreCase)
            && !string.Equals(file, QcWeaponFile, StringComparison.OrdinalIgnoreCase)))
            QcAttachments.Add(file);
        // Magazines ship without rounds; pick the matching ammo_unspent_<calibre> once, the user can change or clear it.
        if (string.IsNullOrWhiteSpace(QcAmmoFile) && QcAmmoFiller.Guess(QcAttachments) is { } ammo) QcAmmoFile = ammo;
    }

    /// <summary>
    /// Looks the receiver's codename (vm_jup_jp03_sm_pmike_rec_000 → sm_pmike) up in the COD weapon
    /// database and fills the display name. A name the user typed is kept; only a blank or previously
    /// auto-filled name is replaced.
    /// </summary>
    internal async Task FillQcPrintNameAsync()
    {
        var file = QcWeaponFile;
        if (string.IsNullOrWhiteSpace(file) || !await WaitForCodWeaponDbAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(true)) return;
        if (file != QcWeaponFile || codCatalog?.MatchAsset(file) is not { } match) return;
        if (QcPrintName.Length > 0 && QcPrintName != qcAutoPrintName) return;
        QcPrintName = qcAutoPrintName = match.Name;
        FooterStatus = string.Format(System.Globalization.CultureInfo.CurrentCulture, Text.QcPrintNameMatched, match.Name, match.GameLabel, match.Codename);
    }

    internal void SaveQcToWorkspace() => Workspace.Qc = new()
    {
        HandsFile = QcHandsFile, WeaponFile = QcWeaponFile, Attachments = [.. QcAttachments],
        AnimationsFolder = QcAnimationsFolder, LocomotionFolder = QcLocomotionFolder, SoundsFolder = QcSoundsFolder, StatsFolder = QcStatsFolder, AmmoFile = QcAmmoFile, OutputFolder = QcOutputFolder,
        AttachmentSource = QcAttachmentSource, ReticleFolder = QcReticleFolder, IconFolder = QcIconFolder, BlueprintFolder = QcBlueprintFolder, AttachmentPackOutput = QcAttachmentPackOutput,
        ModelPath = QcModelName, MaterialsPath = QcMaterialsPath, PrintName = QcPrintName, Target = QcTargetIndex + 1, MwLayout = QcMwLayoutIndex, SubCategory = QcSubCategoryValue, Category = QcCategory,
        TriviaManufacturer = QcTriviaManufacturer, TriviaCaliber = QcTriviaCaliber, TriviaCountry = QcTriviaCountry, TriviaWeight = QcTriviaWeight,
        WalkScale = (float)QcWalkScale, JogScale = (float)QcJogScale, SprintScale = (float)QcSprintScale, SuperSprintScale = (float)QcSuperSprintScale,
        ConvertMaterials = QcConvertMaterials, SurfaceGgx = QcSurfaceGgx, MaterialMaxSize = QcMaterialSizes[QcMaterialSizeIndex], IncludeHands = QcIncludeHands,
    };

    private void LoadQcFromWorkspace()
    {
        var qc = Workspace.Qc ?? new();
        // Name first: setting the receiver auto-fills only a blank name, so a saved name survives the load.
        QcPrintName = qc.PrintName ?? ""; qcAutoPrintName = "";
        QcAmmoFile = qc.AmmoFile ?? "";
        QcHandsFile = qc.HandsFile; QcWeaponFile = qc.WeaponFile;
        QcAttachments.Clear();
        foreach (var file in qc.Attachments ?? []) QcAttachments.Add(file);
        QcAnimationsFolder = qc.AnimationsFolder; QcLocomotionFolder = qc.LocomotionFolder; QcSoundsFolder = qc.SoundsFolder ?? ""; QcStatsFolder = qc.StatsFolder ?? ""; QcOutputFolder = qc.OutputFolder;
        QcAttachmentSource = qc.AttachmentSource; QcReticleFolder = qc.ReticleFolder; QcIconFolder = qc.IconFolder ?? ""; QcBlueprintFolder = qc.BlueprintFolder ?? ""; QcAttachmentPackOutput = qc.AttachmentPackOutput;
        QcModelName = qc.ModelPath; QcMaterialsPath = qc.MaterialsPath; QcTargetIndex = qc.Target - 1; QcMwLayoutIndex = qc.MwLayout;
        QcSubCategoryIndex = Array.IndexOf(MwBaseLua.SubCategories, qc.SubCategory ?? "") + 1;
        QcCategory = qc.Category ?? "";
        QcTriviaManufacturer = qc.TriviaManufacturer ?? ""; QcTriviaCaliber = qc.TriviaCaliber ?? ""; QcTriviaCountry = qc.TriviaCountry ?? ""; QcTriviaWeight = qc.TriviaWeight ?? "";
        OnPropertyChanged(nameof(QcTriviaManufacturer)); OnPropertyChanged(nameof(QcTriviaCaliber)); OnPropertyChanged(nameof(QcTriviaCountry)); OnPropertyChanged(nameof(QcTriviaWeight));
        QcWalkScale = qc.WalkScale; QcJogScale = qc.JogScale; QcSprintScale = qc.SprintScale; QcSuperSprintScale = qc.SuperSprintScale;
        QcConvertMaterials = qc.ConvertMaterials; QcSurfaceGgx = qc.SurfaceGgx; QcIncludeHands = qc.IncludeHands; QcMaterialSizeIndex = Math.Max(0, Array.IndexOf(QcMaterialSizes, qc.MaterialMaxSize));
        QcLog = "";
    }

    public async Task GenerateQcAsync()
    {
        if (IsBusy) return;
        try
        {
            if (!File.Exists(QcHandsFile) || !File.Exists(QcWeaponFile) || !Directory.Exists(QcAnimationsFolder) || string.IsNullOrWhiteSpace(QcOutputFolder))
                throw new InvalidDataException(Text.QcMissingInput);
            IsBusy = true; BusyMessage = Text.QcGenerating;
            IReadOnlyList<ModelPartSpec> parts =
            [
                new(QcHandsFile, ModelPartKind.ViewHands),
                new(QcWeaponFile, ModelPartKind.Weapon),
                .. QcAttachments.Select(file => new ModelPartSpec(file, ModelPartKind.Attachment)),
            ];
            IReadOnlyList<string>? ammoLog = null;
            IReadOnlyDictionary<string, string>? blueprintFilled = null;
            var ammoStaging = Path.Combine(Path.GetTempPath(), "AlchemyStarsQcAmmo", Guid.NewGuid().ToString("N"));
            if (!string.IsNullOrWhiteSpace(QcAmmoFile))
            {
                if (!File.Exists(QcAmmoFile)) throw new FileNotFoundException(Text.QcAmmoMissing, QcAmmoFile);
                BusyMessage = Text.QcFillingAmmo;
                (parts, ammoLog) = await QcAmmoFiller.FillAsync(new ModelMergerService(), parts, QcAmmoFile, ammoStaging);
                if (Directory.Exists(QcBlueprintFolder.Trim()))
                {
                    var (filled, blueprintLog) = await QcAmmoFiller.FillBlueprintsAsync(new ModelMergerService(), QcBlueprintFolder.Trim(), QcAmmoFile,
                        Path.Combine(ammoStaging, "blueprints"));
                    blueprintFilled = filled;
                    ammoLog = [.. ammoLog, .. blueprintLog.Select(line => "blueprint " + line)];
                }
                BusyMessage = Text.QcGenerating;
            }
            var request = new QcProjectRequest(parts, QcAnimationsFolder, QcLocomotionFolder, QcOutputFolder, QcModelName.Trim(), QcMaterialsPath.Trim(), (QcTarget)(QcTargetIndex + 1),
                new QcLocomotionScale((float)QcWalkScale, (float)QcJogScale, (float)QcSprintScale, (float)QcSuperSprintScale),
                QcConvertMaterials, QcMaterialSizes[QcMaterialSizeIndex], QcIncludeHands, QcPrintName.Trim(), QcSoundsFolder.Trim(), (QcMwLayout)QcMwLayoutIndex,
                // The attachment pack's CoD source: each grip there gets its own left-hand pose on this weapon.
                GripDirectory: QcAttachmentSource.Trim(), StatsFile: QcStatsFolder.Trim(), IconDirectory: QcIconFolder.Trim(),
                BlueprintDirectory: QcBlueprintFolder.Trim(), BlueprintFilled: blueprintFilled, SubCategory: QcSubCategoryValue, Category: QcCategory.Trim(),
                Trivia: new(QcTriviaManufacturer, QcTriviaCaliber, QcTriviaCountry, QcTriviaWeight), SurfaceGgx: QcSurfaceGgx);
            QcProjectResult result;
            try { result = await Task.Run(() => QcProjectGenerator.Generate(request)); }
            finally { try { if (Directory.Exists(ammoStaging)) Directory.Delete(ammoStaging, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            QcLog = $"{result.ViewModelQc}\n{result.WorldModelQc}\n\n{Text.QcSequences} ({result.Sequences.Count}): {string.Join(", ", result.Sequences)}\n\n"
                + $"{Text.QcLayers} ({result.Layers.Count}): {string.Join(", ", result.Layers)}"
                + (result.MissingLayers.Count == 0 ? "" : $"\n\n{Text.QcMissingLayers}: {string.Join(", ", result.MissingLayers)}")
                + (result.AttachmentQcs is { Count: > 0 } atts ? $"\n\n{Text.QcAttachmentModels} ({atts.Count}):\n{string.Join("\n", atts)}" : "")
                + (result.Notes is { Count: > 0 } notes ? "\n\n" + string.Join("\n", notes) : "")
                + (result.Sounds is { } sounds
                    ? $"\n\n{Text.QcSounds} ({sounds.Aliases.Count}/{sounds.Aliases.Count + sounds.Missing.Count})" + (sounds.SoundScript is { } script ? $": {script}" : "")
                        + (sounds.Missing.Count == 0 ? "" : $"\n{Text.QcMissingSounds} ({sounds.Missing.Count}):\n{string.Join("\n", sounds.Missing)}")
                    : "")
                + (ammoLog is null ? "" : $"\n\n{Text.QcAmmo} ({ammoLog.Count(line => line.StartsWith("ok", StringComparison.Ordinal))}):\n{string.Join("\n", ammoLog)}")
                + (result.LuaDirectory is { } lua ? $"\n\nLua: {lua}" : "")
                + (result.MaterialLog is { } mats ? $"\n\n{Text.QcMaterials} ({mats.Count(line => line.StartsWith("ok", StringComparison.Ordinal))}/{mats.Count}):\n{string.Join("\n", mats)}" : "");
            FooterStatus = Text.QcDone;
        }
        catch (Exception ex) { FooterStatus = Text.ExportFailed; ShowDialog(Text.QcNavigation, ex.Message, true); }
        finally { IsBusy = false; BusyMessage = ""; }
    }

    public async Task DumpQcAnimNotesAsync()
    {
        if (IsBusy) return;
        try
        {
            var dir = QcAnimationsFolder.Trim();
            if (!Directory.Exists(dir))
                throw new DirectoryNotFoundException(Text.QcDumpAnimNotesMissing);
            IsBusy = true; BusyMessage = Text.QcDumpingAnimNotes;
            var summary = await Task.Run(() => CastAnimNoteDumper.DumpDirectory(dir));
            var samples = summary.Reports.Where(r => r.Entries.Count > 0)
                .OrderByDescending(r => r.Entries.Count).Take(12)
                .Select(r => $"  {Path.GetFileName(r.SourceFile)} ({r.Entries.Count})");
            QcLog = $"{Text.QcDumpAnimNotesDone}: {summary.OutputFiles.Count} clip(s) -> {dir}\n"
                + $"Total notifications: {summary.TotalNotifications} (sound={summary.SoundNotifications}, ik={summary.IkNotifications}, checkpoint={summary.CheckpointNotifications})\n\n"
                + (samples.Any() ? string.Join("\n", samples) : "(no notification tracks found)");
            FooterStatus = Text.QcDumpAnimNotesDone;
        }
        catch (Exception ex) { FooterStatus = Text.ExportFailed; ShowDialog(Text.QcDumpAnimNotes, ex.Message, true); }
        finally { IsBusy = false; BusyMessage = ""; }
    }

    /// <summary>
    /// Converts every extracted CoD attachment CAST under the source folder into a drop-in MW Base pack: QC projects, SMDs,
    /// materials and one ATTACHMENT lua per part. Weapons generated next to the pack list its parts in their customization.lua.
    /// </summary>
    public async Task GenerateAttachmentPackAsync()
    {
        if (IsBusy) return;
        try
        {
            if (!Directory.Exists(QcAttachmentSource) || string.IsNullOrWhiteSpace(QcAttachmentPackOutput))
                throw new InvalidDataException(Text.QcAttachmentPackMissing);
            IsBusy = true; BusyMessage = Text.QcGeneratingAttachmentPack;
            var request = new MwAttachmentPackRequest(
                Directory.GetFiles(QcAttachmentSource, "*_LOD0.cast", SearchOption.AllDirectories).Where(QcProjectGenerator.IsAttachmentPackCast).ToArray(),
                QcReticleFolder.Trim(), QcAttachmentPackOutput.Trim(), QcMaterialSizes[QcMaterialSizeIndex], QcStatsFolder.Trim(), QcIconFolder.Trim(),
                Target: (QcTarget)(QcTargetIndex + 1), SurfaceGgx: QcSurfaceGgx);
            var result = await Task.Run(() => QcProjectGenerator.GenerateAttachmentPack(request));
            QcLog = $"{Text.QcAttachmentPackDone} ({result.Qcs.Count} QC, {result.LuaFiles.Count} lua)\n\n{string.Join("\n", result.Qcs)}\n\n{string.Join("\n", result.LuaFiles)}\n\n{string.Join("\n", result.Log)}";
            FooterStatus = Text.QcAttachmentPackDone;
        }
        catch (Exception ex) { FooterStatus = Text.ExportFailed; ShowDialog(Text.QcNavigation, ex.Message, true); }
        finally { IsBusy = false; BusyMessage = ""; }
    }
}

public sealed partial class UiText
{
    public string QcMaterials => L("贴图（VMT/VTF）", "Materials (VMT/VTF)");
    public string QcIncludeHands => L("导出手臂网格（bodygroup \"hands\"，仅供 HLMV++ 预览手部动画；发布时关闭，游戏里用 c_hands）", "Export hands mesh (bodygroup \"hands\", for previewing hand animation in HLMV++; turn off for release, games use c_hands)");
    public string QcConvertMaterials => L("自动转换贴图：COD 的 _c&_s~ / NOG → Source phong 材质（_rgb / _n / _e），输出到 materials/<$cdmaterials>", "Convert textures: CoD _c&_s~ / NOG → Source phong materials (_rgb / _n / _e) in materials/<$cdmaterials>");
    public string QcSurfaceGgx => L("使用 SurfaceGGX 真 PBR 着色器（仅限 DX11 GMod 分支；默认关闭使用兼容全分支的 9lbw Phong）", "Use SurfaceGGX PBR shader (DX11 GMod branch only; off = 9lbw Phong compatible with all branches)");
    public string QcMaterialSize => L("贴图最大尺寸", "Maximum texture size");
    public string QcDropHelp => L("可直接拖入 .cast 或文件夹：拖到某个字段上只填该字段；拖到其他位置会自动识别手臂 / 武器主体 / 附件，动画 .cast 或文件夹则设为动画目录。参数随工程保存（Ctrl+S）。", "Drop .cast files or folders: onto a field to fill only that field, or anywhere else to auto-detect hands / receiver / attachments; an animation .cast or folder sets the animations folder. Settings are saved with the project (Ctrl+S).");
    public string QcDropIgnored => L("部分拖入的文件不是可识别的 .cast，已忽略", "Some dropped files are not recognizable CAST files and were ignored");
    public string QcScaleHeader => L("共享 locomotion 幅度（仅影响从共享目录借用的 walk / jog / sprint）", "Shared locomotion amplitude (only clips borrowed from the shared folder)");
    public string QcTarget => L("目标武器 Base", "Target weapon base");
    public string QcTargetMwHelp => L("MW Base：jog/walk/sprint/aim_offset 等 poseparameter 叠加层与 5004/9011/9021/9031 事件。", "MW Base: jog/walk/sprint/aim_offset pose-parameter layers and 5004/9011/9021/9031 events.");
    public string QcTargetArc9Help => L("仅 ARC9：QCA 1 枪口 / 2 抛壳 / 4 镜头，ARC9 命名序列；不写 MW Base 叠加层（ARC9 自己做程序化晃动）。", "ARC9 only: QCA 1 muzzle / 2 shell / 4 camera and ARC9-named sequences; no MW Base layers (ARC9 sways procedurally).");
    public string QcTargetCw25Help => L("CW 2.5：精简核心动作 + 前握把 IK 叠加层，生成 cw_<武器>/shared.lua、sh_sounds.lua、Bodygroup 配件、3D 镜片模板准星与 PiP 倍镜。", "CW 2.5: lean core sequences + foregrip IK layers; generates cw_<weapon>/shared.lua, sh_sounds.lua, bodygroup attachments, 3D stencil reticles and PiP scopes.");
    public string QcSubCategory => L("Q 菜单子分类（SWEP.SubCategory）", "Spawn menu subcategory (SWEP.SubCategory)");
    public string QcTrivia => L("ARC9 资料（SWEP.Trivia：厂商 / 口径 / 产地 / 重量；厂商和口径留空 = 从 COD 数据自动识别，其余留空 = 不显示）",
        "ARC9 trivia (SWEP.Trivia: manufacturer / caliber / country / weight; blank manufacturer or caliber = detect from the COD dump, other blanks are omitted)");
    public string QcCategory => L("ARC9 Q 菜单标签（SWEP.Category，留空 = ARC9 - Generated）", "ARC9 spawn menu tab (SWEP.Category, blank = ARC9 - Generated)");
    public string QcCategoryCw25 => L("CW 2.5 Q 菜单标签（SWEP.Category，留空 = CW 2.5 - Generated）", "CW 2.5 spawn menu tab (SWEP.Category, blank = CW 2.5 - Generated)");
    public string QcSubCategoryAuto => L("自动（按 CoD 武器类型，如 sm_ → Submachine Guns）", "Auto (from the CoD class, e.g. sm_ -> Submachine Guns)");
    public string QcMwLayout => L("MW Base 工程布局", "MW Base project layout");
    public string QcMwLayoutOfficial => L("官方（Source-Files-MW-Public：weapon_viewmodel.qc + 分文件，配件为独立 bonemerge 模型）", "Official (Source-Files-MW-Public: weapon_viewmodel.qc + includes, attachments as bonemerged models)");
    public string QcMwLayoutSingle => L("单文件（第三方 v_xxx.qc，配件为 bodygroup）", "Single file (third-party v_xxx.qc, attachments as bodygroups)");
    public string QcNavigation => L("新 COD QC", "New COD QC");
    public string QcNavigationTooltip => L("新 COD QC 生成（COD16+：MW Base / ARC9）", "New COD QC generator (COD16+: MW Base / ARC9)");
    public string QcHeader => L("新 COD QC 生成（COD16+）", "New COD QC Generator (COD16+)");
    public string QcHelp => L("适配 COD16 及以后（MW19 / MWII / MWIII / BO6 等模块化武器与新动画系统），生成兼容 MW Base 或 ARC9 的视角模型与世界模型 QC 工程。COD16 以前（IW7 / BO3 / MWR 等）请使用左侧「老 COD QC」。", "For COD16+ (MW19 / MWII / MWIII / BO6 modular weapons & modern animation system). Generates Source viewmodel + worldmodel QC projects for MW Base or ARC9. For pre-COD16 titles (IW7 / BO3 / MWR, etc.), use Legacy COD QC in the sidebar.");
    public string QcHandsFile => L("手臂 CAST", "View hands CAST");
    public string QcWeaponFile => L("武器主体 CAST（receiver）", "Receiver CAST");
    public string QcAttachments => L("附件 CAST", "Attachment CASTs");
    public string QcAddAttachments => L("添加附件", "Add attachments");
    public string QcRemoveAttachment => L("移除选中附件", "Remove selected attachment");
    public string QcAnimationsFolder => L("武器动画目录", "Weapon animations folder");
    public string QcDumpAnimNotes => L("导出音轨", "Dump Notes");
    public string QcDumpingAnimNotes => L("正在导出 .cast 动画音轨与 Notetracks…", "Dumping .cast animation notetracks…");
    public string QcDumpAnimNotesDone => L("动画音轨已导出（*_notes.txt）", "Animation notes dumped (*_notes.txt)");
    public string QcDumpAnimNotesMissing => L("请选择有效的武器动画目录。", "Choose a valid weapon animations folder.");
    public string QcLocomotionFolder => L("共享 locomotion 目录（可选）", "Shared locomotion folder (optional)");
    public string QcAmmoFile => L("子弹 CAST（可选；弹匣模型默认没有子弹，生成前用 ModelMerger 填入空的 j_ammo 槽位；添加弹匣附件时按口径自动选择 ammo_unspent_*）", "Round CAST (optional; magazine models ship without rounds, ModelMerger fills the empty j_ammo slots before generating; ammo_unspent_* is picked by calibre when a magazine is added)");
    public string QcAmmo => L("弹匣填弹", "Magazine rounds");
    public string QcAttachmentPack => L("配件包", "Attachment pack");
    public string QcAttachmentSource => L("配件 CAST 目录（saluki 导出的 models/attachments，递归查找 *_LOD0.cast，只取 vm 模型）", "Attachment CAST folder (saluki-exported models/attachments; *_LOD0.cast is searched recursively, vm models only)");
    public string QcBlueprintFolder => L("蓝图目录（可选，saluki 导出的某套蓝图；MW Base 官方布局会在输出目录旁生成 <输出>_blueprints 插件）", "Blueprint folder (optional, one saluki blueprint export; MW Base official layout writes a <output>_blueprints addon beside the output)");
    public string QcIconFolder => L("图标目录（可选，含 icon_attachment_*.png / icon_weapon_*.png 的任意目录，或其上级 images；也会查找同级 icon_weapon）", "Icon folder (optional, any folder with icon_attachment_*.png / icon_weapon_*.png, or the images folder above them; a sibling icon_weapon is also checked)");
    public string QcReticleFolder => L("准星图片目录（可选，含准星 PNG 的任意目录或其上级；会查找 reticle、reticle_composed、reticle_preview 子目录/同级目录）", "Reticle PNG folder (optional, any folder with reticle PNGs or one above it; reticle, reticle_composed and reticle_preview are checked as children or siblings)");
    public string QcAttachmentPackOutput => L("配件包输出目录（跟随目标 Base；重新生成会清理另一 Base 的旧生成 Lua）", "Attachment pack output folder (uses target base; regeneration removes the other base's generated Lua)");
    public string QcGenerateAttachmentPack => L("生成配件包", "Generate attachment pack");
    public string QcGeneratingAttachmentPack => L("正在生成配件包（QC、材质、lua）…", "Generating the attachment pack (QCs, materials, lua)…");
    public string QcAttachmentPackDone => L("配件包已生成", "Attachment pack generated");
    public string QcAttachmentPackMissing => L("请选择配件 CAST 目录和配件包输出目录。", "Choose the attachment CAST folder and the attachment pack output folder.");
    public string QcAmmoMissing => L("找不到子弹 CAST", "Round CAST not found");
    public string QcFillingAmmo => L("正在为弹匣填入子弹…", "Filling magazines with rounds…");
    public string QcSoundsFolder => L("声音目录（可选，导出的 sounds；sndbanks 的 csv 别名表可在其内部、子目录或同级；按动画 .cast 的 wfoly 音效事件自动复制）", "Sounds folder (optional, exported sounds; the sndbanks CSV alias tables may be inside it, in a child or in a sibling folder; copied by the animation CASTs' wfoly sound events)");
    public string QcStatsFolder => L("武器数据（可选，数据 JSON 文件或其所在目录；localize.json 可在同目录或任意子目录；填伤害、射程、射速、ADS、后坐力、配件修正和描述）", "Weapon stats (optional, the stats JSON or its folder; localize.json may sit beside it or in any subfolder; fills damage, range, RPM, ADS, recoil, attachment modifiers and descriptions)");
    public string QcSounds => L("声音（已匹配别名 / 动画引用别名）", "Sounds (resolved aliases / aliases used by animations)");
    public string QcMissingSounds => L("缺失的声音", "Missing sounds");
    public string QcOutputFolder => L("输出目录", "Output folder");
    public string QcModelName => L("模型路径（生成 v_/w_，留空自动）", "Model path (writes v_/w_, blank = automatic)");
    public string QcPrintName => L("武器显示名（SWEP.PrintName，选择武器主体后按代号自动从 COD 武器库填入）", "Weapon display name (SWEP.PrintName, auto-filled from the COD weapon database by the receiver codename)");
    public string QcPrintNameMatched => L("COD 武器库匹配：{0}（{1} · {2}）", "COD weapon database match: {0} ({1} · {2})");
    public string QcAttachmentsFound => L("已自动添加同一武器的 {0} 个附件，可在列表中移除不需要的", "Added {0} attachments of the same weapon; remove any you do not want from the list");
    public string QcMaterialsPath => L("$cdmaterials（留空自动）", "$cdmaterials (blank = automatic)");
    public string QcGenerate => L("生成 QC", "Generate QC");
    public string QcGenerating => L("正在生成 QC 与 SMD…", "Generating QC and SMDs…");
    public string QcDone => L("QC 工程已生成", "QC project generated");
    public string QcMissingInput => L("请选择手臂、武器主体、动画目录和输出目录。", "Choose the view hands, receiver, animations folder and output folder.");
    public string QcSequences => L("序列", "Sequences");
    public string QcLayers => L("叠加层", "Layers");
    public string QcMissingLayers => L("缺少源动画的层", "Layers without source clips");
    public string QcAttachmentModels => L("配件模型 QC（MW Base 独立 bonemerge）", "Attachment model QCs (MW Base bonemerge)");
}

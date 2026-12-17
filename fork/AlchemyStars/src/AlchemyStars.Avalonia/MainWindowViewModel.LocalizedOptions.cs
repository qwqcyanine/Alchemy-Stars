namespace AlchemyStars.Avalonia;

public sealed class LocalizedOption(string label) : ObservableModel
{
    private string label = label;
    public string Label { get => label; set => SetProperty(ref label, value); }
    public override string ToString() => Label;
}

public sealed partial class MainWindowViewModel
{
    // Keep the option identities stable: replacing localized strings resets ComboBox selection.
    public IReadOnlyList<LocalizedOption> LayerTypeOptions { get; private set; } = [];
    public IReadOnlyList<LocalizedOption> PartTypeOptions { get; private set; } = [];
    public IReadOnlyList<LocalizedOption> WeaponFollowOptions { get; private set; } = [];
    public IReadOnlyList<LocalizedOption> DualModeOptions { get; private set; } = [];
    public IReadOnlyList<LocalizedOption> OutputUpAxes { get; private set; } = [];
    public IReadOnlyList<LocalizedOption> QcMwLayoutOptions { get; private set; } = [];
    public IReadOnlyList<LocalizedOption> QcSubCategoryOptions { get; private set; } = [];
    public IReadOnlyList<LocalizedOption> LegacyWeaponClassOptions { get; private set; } = [];

    private void InitializeLocalizedOptions()
    {
        LayerTypeOptions = Text.LayerTypes.Select(label => new LocalizedOption(label)).ToArray();
        PartTypeOptions = Text.PartTypes.Select(label => new LocalizedOption(label)).ToArray();
        WeaponFollowOptions = Text.WeaponFollowModes.Select(label => new LocalizedOption(label)).ToArray();
        DualModeOptions = Text.DualModes.Select(label => new LocalizedOption(label)).ToArray();
        OutputUpAxes = [new(Text.KeepSceneAxis), new("Z-up"), new("Y-up")];
        QcMwLayoutOptions = [new(Text.QcMwLayoutOfficial), new(Text.QcMwLayoutSingle)];
        QcSubCategoryOptions = [new(Text.QcSubCategoryAuto), .. MwBaseLua.SubCategories.Select(label => new LocalizedOption(label))];
        LegacyWeaponClassOptions = [new(Text.LegacyClassAll), .. LegacyWeaponClassKeys.Select(label => new LocalizedOption(label))];
    }

    private void RefreshLocalizedOptions()
    {
        Refresh(LayerTypeOptions, Text.LayerTypes);
        Refresh(PartTypeOptions, Text.PartTypes);
        Refresh(WeaponFollowOptions, Text.WeaponFollowModes);
        Refresh(DualModeOptions, Text.DualModes);
        OutputUpAxes[0].Label = Text.KeepSceneAxis;
        QcMwLayoutOptions[0].Label = Text.QcMwLayoutOfficial;
        QcMwLayoutOptions[1].Label = Text.QcMwLayoutSingle;
        QcSubCategoryOptions[0].Label = Text.QcSubCategoryAuto;
        LegacyWeaponClassOptions[0].Label = Text.LegacyClassAll;
        OnPropertyChanged(nameof(QcTargetHelp));
        OnPropertyChanged(nameof(QcCategoryLabel));
        OnPropertyChanged(nameof(LegacyQcTargetHelp));
        OnPropertyChanged(nameof(LegacyQcCategoryLabel));
        RefreshLegacyLocalizedState();
        RefreshCodLocalizedOptions();
        static void Refresh(IReadOnlyList<LocalizedOption> options, string[] labels)
        {
            for (var index = 0; index < options.Count; index++) options[index].Label = labels[index];
        }
    }
}

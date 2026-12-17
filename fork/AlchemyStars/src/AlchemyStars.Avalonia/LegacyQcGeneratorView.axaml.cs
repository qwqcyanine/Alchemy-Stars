using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace AlchemyStars.Avalonia;

public partial class LegacyQcGeneratorView : UserControl
{
    public LegacyQcGeneratorView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = e.DataTransfer.Formats.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        });
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            var paths = e.DataTransfer.TryGetFiles()?.Select(item => item.Path.LocalPath)
                .Where(path => !string.IsNullOrWhiteSpace(path)).ToArray() ?? [];
            var field = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<StackPanel>()
                .Select(panel => panel.Tag as string).FirstOrDefault(tag => tag is not null);
            ViewModel.DropLegacyQcPaths(paths, field);
            e.Handled = true;
        });
    }

    private MainWindowViewModel ViewModel => (MainWindowViewModel)DataContext!;
    private void RefreshEnvClick(object? sender, RoutedEventArgs e) => ViewModel.RefreshLegacyEnvironment();
    private async void BrowseTurnkeyClick(object? sender, RoutedEventArgs e) => await ViewModel.PickLegacyTurnkeyFolderAsync((string)((Control)sender!).Tag!);
    private void OpenAddonClick(object? sender, RoutedEventArgs e) => ViewModel.OpenLegacyAddonFolder();
    private void SelectAllFilteredClick(object? sender, RoutedEventArgs e) => ViewModel.SelectAllFilteredLegacyWeapons();
    private void ClearSelectionClick(object? sender, RoutedEventArgs e) => ViewModel.ClearLegacyWeaponSelection();
    private async void BuildSelectedClick(object? sender, RoutedEventArgs e) => await ViewModel.BuildSelectedLegacyWeaponsAsync();
    private async void BrowseClick(object? sender, RoutedEventArgs e) => await ViewModel.PickLegacyQcAsync((string)((Control)sender!).Tag!);
    private void RemoveAttachmentClick(object? sender, RoutedEventArgs e) => ViewModel.RemoveLegacyQcAttachment();
    private async void GenerateClick(object? sender, RoutedEventArgs e) => await ViewModel.GenerateLegacyQcAsync();
    private async void GenerateAttachmentPackClick(object? sender, RoutedEventArgs e) => await ViewModel.GenerateLegacyAttachmentPackAsync();
}

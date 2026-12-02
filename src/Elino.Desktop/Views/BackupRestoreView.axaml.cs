using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Elino.Desktop.ViewModels;

namespace Elino.Desktop.Views;

public partial class BackupRestoreView : UserControl
{
    public BackupRestoreView() => InitializeComponent();

    private async void OnExportBackupClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not BackupRestoreViewModel vm) return;
        var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (sp is null) return;
        var file = await sp.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export Elino Backup", SuggestedFileName = $"elino-backup-{DateTime.Now:yyyyMMdd}.elino-backup" });
        var path = file?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            await vm.ExportToFileAsync(path);
        }
    }

    private async void OnPickRestoreFileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not BackupRestoreViewModel vm) return;
        var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (sp is null) return;
        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Select Elino Backup", AllowMultiple = false });
        if (files.Count > 0)
        {
            vm.RestorePath = files[0].TryGetLocalPath() ?? string.Empty;
            await vm.LoadPreviewCommand.ExecuteAsync(null);
        }
    }
}

using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Elino.Desktop.ViewModels;

namespace Elino.Desktop.Views;

public partial class GeneralSettingsView : UserControl
{
    public GeneralSettingsView() => InitializeComponent();

    private async void OnExportSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not GeneralSettingsViewModel vm) return;
        var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (sp is null) return;
        var file = await sp.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export Settings", SuggestedFileName = "elino-settings.json" });
        if (file is null) return;
        await using var s = await file.OpenWriteAsync();
        using var w = new StreamWriter(s);
        await w.WriteAsync(await vm.ExportSettingsJsonAsync());
        vm.StatusMessage = "Settings exported.";
    }

    private async void OnImportSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not GeneralSettingsViewModel vm) return;
        var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (sp is null) return;
        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Import Settings", AllowMultiple = false });
        if (files.Count == 0) return;
        await using var s = await files[0].OpenReadAsync();
        using var r = new StreamReader(s);
        await vm.ImportSettingsJsonAsync(await r.ReadToEndAsync());
    }
}

using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Elino.Desktop.ViewModels;

namespace Elino.Desktop.Views;

public partial class PersonalizationView : UserControl
{
    public PersonalizationView() => InitializeComponent();

    private async void OnPickBgImageClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PersonalizationViewModel vm) return;
        var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (sp is null) return;
        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Select Background Image", AllowMultiple = false, FileTypeFilter = [FilePickerFileTypes.ImageAll] });
        if (files.Count > 0)
        {
            vm.BackgroundImagePath = files[0].TryGetLocalPath();
            vm.PreviewLiveCommand.Execute(null);
        }
    }

    private async void OnExportThemeClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PersonalizationViewModel vm) return;
        var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (sp is null) return;
        var file = await sp.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export Theme JSON", SuggestedFileName = "elino-theme.json" });
        if (file is null) return;
        await using var s = await file.OpenWriteAsync();
        using var w = new StreamWriter(s);
        await w.WriteAsync(vm.ExportCurrentThemeJson());
        vm.StatusMessage = "Theme exported.";
    }

    private async void OnImportThemeClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PersonalizationViewModel vm) return;
        var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (sp is null) return;
        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Import Theme JSON", AllowMultiple = false });
        if (files.Count == 0) return;
        await using var s = await files[0].OpenReadAsync();
        using var r = new StreamReader(s);
        await vm.ImportThemeJsonAsync(await r.ReadToEndAsync());
    }
}

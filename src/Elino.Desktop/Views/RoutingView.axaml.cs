using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Elino.Desktop.ViewModels;

namespace Elino.Desktop.Views;

public partial class RoutingView : UserControl
{
    public RoutingView() => InitializeComponent();

    private async void OnExportRulesClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not RoutingViewModel vm) return;
        var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (sp is null) return;
        var file = await sp.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export Routing Rules", SuggestedFileName = "elino-routing.json" });
        if (file is null) return;
        await using var s = await file.OpenWriteAsync();
        using var w = new StreamWriter(s);
        await w.WriteAsync(vm.ExportRulesJson());
        vm.StatusMessage = "Routing rules exported.";
    }

    private async void OnImportRulesClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not RoutingViewModel vm) return;
        var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (sp is null) return;
        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Import Routing Rules", AllowMultiple = false });
        if (files.Count == 0) return;
        await using var s = await files[0].OpenReadAsync();
        using var r = new StreamReader(s);
        await vm.ImportRulesJsonAsync(await r.ReadToEndAsync());
    }
}

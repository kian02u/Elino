using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Elino.Desktop.ViewModels;

namespace Elino.Desktop.Views;

public partial class LogsView : UserControl
{
    public LogsView() => InitializeComponent();

    private async void OnExportLogsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not LogsViewModel vm) return;
        var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (sp is null) return;
        var file = await sp.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export Redacted Logs", SuggestedFileName = "elino-logs.txt" });
        if (file is null) return;
        await using var s = await file.OpenWriteAsync();
        using var w = new StreamWriter(s);
        await w.WriteAsync(vm.ExportAllText());
    }
}

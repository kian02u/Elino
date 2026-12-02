using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Elino.Desktop.ViewModels;

namespace Elino.Desktop.Views;

public partial class DiagnosticsView : UserControl
{
    public DiagnosticsView() => InitializeComponent();

    private async void OnExportReportClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DiagnosticsViewModel vm) return;
        var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (sp is null) return;
        var file = await sp.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export Sanitized Diagnostic Report", SuggestedFileName = $"elino-diag-{DateTime.Now:yyyyMMdd-HHmm}.txt" });
        var path = file?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            await vm.ExportReportToAsync(path);
        }
    }
}

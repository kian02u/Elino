using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Elino.Desktop.ViewModels;

namespace Elino.Desktop.Views;

public partial class ServersView : UserControl
{
    public ServersView() => InitializeComponent();

    private async void OnImportClipboardClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ServersViewModel vm) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;
        var text = await clipboard.TryGetTextAsync();
        if (!string.IsNullOrWhiteSpace(text))
        {
            await vm.ImportTextBatchCommand.ExecuteAsync(text);
        }
    }

    private async void OnImportFileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ServersViewModel vm) return;
        var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (sp is null) return;
        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Import Configuration File", AllowMultiple = false });
        if (files.Count == 0) return;

        await using var stream = await files[0].OpenReadAsync();
        using var reader = new StreamReader(stream);
        var content = await reader.ReadToEndAsync();
        await vm.ImportTextBatchCommand.ExecuteAsync(content);
    }

    private async void OnImportQrClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ServersViewModel vm) return;
        var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (sp is null) return;
        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select QR Code Image",
            AllowMultiple = false,
            FileTypeFilter = [FilePickerFileTypes.ImageAll]
        });
        if (files.Count == 0) return;

        var path = files[0].TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            await vm.ImportQrImageFileCommand.ExecuteAsync(path);
        }
    }

    private async void OnExportSelectedClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ServersViewModel vm) return;
        var uris = vm.GetSelectedShareUris();
        if (string.IsNullOrWhiteSpace(uris)) return;

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            await clipboard.SetTextAsync(uris);
            vm.StatusMessage = "Exported selected server URIs to clipboard.";
        }
    }
}

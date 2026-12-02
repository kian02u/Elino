using System.Reflection;
using System.Text.Json;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Elino.Desktop.Localization;

/// <summary>
/// Dynamic resource-based localization manager supporting instant runtime switching
/// between English (LTR) and Persian (RTL) with proper typography.
/// </summary>
public sealed partial class LocalizationManager : ObservableObject
{
    private readonly Dictionary<string, Dictionary<string, string>> _catalogs = new(StringComparer.OrdinalIgnoreCase);

    [ObservableProperty]
    private string _currentLanguage = "en";

    [ObservableProperty]
    private FlowDirection _flowDirection = FlowDirection.LeftToRight;

    [ObservableProperty]
    private FontFamily _preferredFontFamily = new("avares://Elino/Assets/Fonts/Vazirmatn-Regular.ttf#Vazirmatn, Inter, Segoe UI");

    public LocalizationManager()
    {
        LoadEmbeddedLanguage("en");
        LoadEmbeddedLanguage("fa");
    }

    public string this[string key]
    {
        get
        {
            if (_catalogs.TryGetValue(CurrentLanguage, out var dict) && dict.TryGetValue(key, out var val))
            {
                return val;
            }
            if (_catalogs.TryGetValue("en", out var en) && en.TryGetValue(key, out var fallback))
            {
                return fallback;
            }
            return key;
        }
    }

    public void SetLanguage(string languageCode)
    {
        var normalized = languageCode.Equals("fa", StringComparison.OrdinalIgnoreCase) ? "fa" : "en";
        CurrentLanguage = normalized;
        FlowDirection = normalized == "fa" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        PreferredFontFamily = normalized == "fa"
            ? new FontFamily("avares://Elino/Assets/Fonts/#Vazirmatn, Tahoma, Segoe UI")
            : new FontFamily("Inter, Segoe UI, avares://Elino/Assets/Fonts/#Vazirmatn");

        OnPropertyChanged("Item[]");
        OnPropertyChanged(nameof(IsRtl));
    }

    public bool IsRtl => CurrentLanguage.Equals("fa", StringComparison.OrdinalIgnoreCase);

    public string Get(string key) => this[key];

    private void LoadEmbeddedLanguage(string code)
    {
        var asm = Assembly.GetExecutingAssembly();
        var resourceName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith($"Strings.{code}.json", StringComparison.OrdinalIgnoreCase));

        if (resourceName is null) return;
        using var stream = asm.GetManifestResourceStream(resourceName);
        if (stream is null) return;

        var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
        if (parsed is not null)
        {
            _catalogs[code] = parsed;
        }
    }
}

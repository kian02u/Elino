using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Elino.Domain.Entities;
using Elino.Domain.Enums;
using Microsoft.Win32;

namespace Elino.Desktop.Themes;

/// <summary>Applies ThemeDefinition color palettes, corner radii, fonts, opacity, and Windows theme syncing live.</summary>
public static class ThemeEngine
{
    public static event EventHandler<ThemeDefinition>? ThemeApplied;

    public static ThemeDefinition CurrentTheme { get; private set; } = ThemePresets.GetBuiltInPresets()[0];

    public static void Apply(ThemeDefinition theme, Window? window = null)
    {
        var effective = theme;
        if (theme.BaseMode == ThemeBaseMode.FollowWindows)
        {
            var isLight = IsWindowsLightTheme();
            var basePreset = isLight
                ? ThemePresets.GetBuiltInPresets().First(p => p.Id == "minimal-white")
                : ThemePresets.GetBuiltInPresets().First(p => p.Id == "elino-midnight");

            effective = new ThemeDefinition
            {
                Id = theme.Id,
                Name = theme.Name,
                BaseMode = isLight ? ThemeBaseMode.Light : ThemeBaseMode.Dark,
                MainBackground = basePreset.MainBackground,
                SecondaryBackground = basePreset.SecondaryBackground,
                CardBackground = basePreset.CardBackground,
                BorderColor = basePreset.BorderColor,
                PrimaryAccent = theme.PrimaryAccent,
                SecondaryAccent = theme.SecondaryAccent,
                PrimaryText = basePreset.PrimaryText,
                SecondaryText = basePreset.SecondaryText,
                SuccessColor = basePreset.SuccessColor,
                ErrorColor = basePreset.ErrorColor,
                WarningColor = basePreset.WarningColor,
                BorderRadius = theme.BorderRadius,
                FontSize = theme.FontSize,
                FontFamily = theme.FontFamily,
                WindowOpacity = theme.WindowOpacity,
                EnableMicaOrAcrylic = theme.EnableMicaOrAcrylic,
                BackgroundImagePath = theme.BackgroundImagePath,
                BackgroundOpacity = theme.BackgroundOpacity,
                CompactMode = theme.CompactMode,
                CompactSidebar = theme.CompactSidebar,
                AnimationSpeed = theme.AnimationSpeed,
                DisableAnimations = theme.DisableAnimations,
                TrafficChartStyle = theme.TrafficChartStyle,
                ConnectButtonStyle = theme.ConnectButtonStyle,
                TrayIconStyle = theme.TrayIconStyle,
                DashboardWidgetOrder = theme.DashboardWidgetOrder,
                DashboardWidgetVisibility = theme.DashboardWidgetVisibility
            };
        }

        CurrentTheme = effective;
        var app = Avalonia.Application.Current;
        if (app is not null)
        {
            app.RequestedThemeVariant = effective.BaseMode == ThemeBaseMode.Light
                ? ThemeVariant.Light
                : ThemeVariant.Dark;

            var res = app.Resources;
            SetBrush(res, "ElinoMainBgBrush", effective.MainBackground);
            SetBrush(res, "ElinoSecondaryBgBrush", effective.SecondaryBackground);
            SetBrush(res, "ElinoCardBgBrush", effective.CardBackground);
            SetBrush(res, "ElinoBorderBrush", effective.BorderColor);
            SetBrush(res, "ElinoAccentBrush", effective.PrimaryAccent);
            SetBrush(res, "ElinoSecondaryAccentBrush", effective.SecondaryAccent);
            SetBrush(res, "ElinoTextPrimaryBrush", effective.PrimaryText);
            SetBrush(res, "ElinoTextSecondaryBrush", effective.SecondaryText);
            SetBrush(res, "ElinoSuccessBrush", effective.SuccessColor);
            SetBrush(res, "ElinoErrorBrush", effective.ErrorColor);
            SetBrush(res, "ElinoWarningBrush", effective.WarningColor);

            res["ElinoCardCornerRadius"] = new CornerRadius(effective.BorderRadius);
            res["ElinoBaseFontSize"] = effective.FontSize;
            res["ElinoCardPadding"] = effective.CompactMode ? new Thickness(12) : new Thickness(18);
        }

        if (window is not null)
        {
            window.Opacity = Math.Clamp(effective.WindowOpacity, 0.45, 1.0);
            window.TransparencyLevelHint = effective.EnableMicaOrAcrylic
                ? [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Mica, WindowTransparencyLevel.Blur]
                : [WindowTransparencyLevel.None];
        }

        ThemeApplied?.Invoke(null, effective);
    }

    private static void SetBrush(IResourceDictionary res, string key, string hex)
    {
        if (Color.TryParse(hex, out var c))
        {
            res[key] = new SolidColorBrush(c);
            res[key + "Color"] = c;
        }
    }

    private static bool IsWindowsLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("AppsUseLightTheme") as int?;
            return val == 1;
        }
        catch
        {
            return false;
        }
    }
}

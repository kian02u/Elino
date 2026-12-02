using Elino.Domain.Entities;
using Elino.Domain.Enums;

namespace Elino.Desktop.Themes;

/// <summary>Built-in curated Elino theme presets.</summary>
public static class ThemePresets
{
    public static IReadOnlyList<ThemeDefinition> GetBuiltInPresets() =>
    [
        new ThemeDefinition
        {
            Id = "elino-midnight",
            Name = "Elino Midnight",
            BaseMode = ThemeBaseMode.Dark,
            MainBackground = "#080D19",
            SecondaryBackground = "#101827",
            CardBackground = "#172235",
            BorderColor = "#23324D",
            PrimaryAccent = "#00E5B0",
            SecondaryAccent = "#6366F1",
            PrimaryText = "#F8FAFC",
            SecondaryText = "#94A3B8",
            SuccessColor = "#22C55E",
            ErrorColor = "#EF4444",
            WarningColor = "#F59E0B",
            BorderRadius = 14
        },
        new ThemeDefinition
        {
            Id = "neon-green",
            Name = "Neon Green",
            BaseMode = ThemeBaseMode.Dark,
            MainBackground = "#050A08",
            SecondaryBackground = "#0B1510",
            CardBackground = "#11221A",
            BorderColor = "#1D3B2C",
            PrimaryAccent = "#10B981",
            SecondaryAccent = "#34D399",
            PrimaryText = "#ECFDF5",
            SecondaryText = "#86EFAC",
            SuccessColor = "#22C55E",
            ErrorColor = "#EF4444",
            WarningColor = "#F59E0B",
            BorderRadius = 12
        },
        new ThemeDefinition
        {
            Id = "cyber-purple",
            Name = "Cyber Purple",
            BaseMode = ThemeBaseMode.Dark,
            MainBackground = "#0B0617",
            SecondaryBackground = "#150C2B",
            CardBackground = "#1E123D",
            BorderColor = "#3B2273",
            PrimaryAccent = "#A855F7",
            SecondaryAccent = "#EC4899",
            PrimaryText = "#FAF5FF",
            SecondaryText = "#C4B5FD",
            SuccessColor = "#22C55E",
            ErrorColor = "#FB7185",
            WarningColor = "#FBBF24",
            BorderRadius = 16
        },
        new ThemeDefinition
        {
            Id = "ocean-blue",
            Name = "Ocean Blue",
            BaseMode = ThemeBaseMode.Dark,
            MainBackground = "#06111E",
            SecondaryBackground = "#0D1D31",
            CardBackground = "#142A45",
            BorderColor = "#1E4068",
            PrimaryAccent = "#38BDF8",
            SecondaryAccent = "#0EA5E9",
            PrimaryText = "#F0F9FF",
            SecondaryText = "#7DD3FC",
            SuccessColor = "#22C55E",
            ErrorColor = "#F87171",
            WarningColor = "#FBBF24",
            BorderRadius = 14
        },
        new ThemeDefinition
        {
            Id = "amoled-black",
            Name = "AMOLED Black",
            BaseMode = ThemeBaseMode.Amoled,
            MainBackground = "#000000",
            SecondaryBackground = "#050505",
            CardBackground = "#0D0D0D",
            BorderColor = "#1F2937",
            PrimaryAccent = "#00E5B0",
            SecondaryAccent = "#6366F1",
            PrimaryText = "#FFFFFF",
            SecondaryText = "#9CA3AF",
            SuccessColor = "#22C55E",
            ErrorColor = "#EF4444",
            WarningColor = "#F59E0B",
            BorderRadius = 12
        },
        new ThemeDefinition
        {
            Id = "frosted-glass",
            Name = "Frosted Glass",
            BaseMode = ThemeBaseMode.Dark,
            MainBackground = "#CC0D1524",
            SecondaryBackground = "#D9142033",
            CardBackground = "#CC1C2B42",
            BorderColor = "#334155",
            PrimaryAccent = "#2DD4BF",
            SecondaryAccent = "#818CF8",
            PrimaryText = "#F8FAFC",
            SecondaryText = "#CBD5E1",
            SuccessColor = "#22C55E",
            ErrorColor = "#EF4444",
            WarningColor = "#F59E0B",
            WindowOpacity = 0.94,
            EnableMicaOrAcrylic = true,
            BorderRadius = 18
        },
        new ThemeDefinition
        {
            Id = "rose",
            Name = "Rose",
            BaseMode = ThemeBaseMode.Dark,
            MainBackground = "#16080F",
            SecondaryBackground = "#220D17",
            CardBackground = "#2E1421",
            BorderColor = "#4C1D35",
            PrimaryAccent = "#F43F5E",
            SecondaryAccent = "#FB7185",
            PrimaryText = "#FFF1F2",
            SecondaryText = "#FDA4AF",
            SuccessColor = "#22C55E",
            ErrorColor = "#EF4444",
            WarningColor = "#F59E0B",
            BorderRadius = 14
        },
        new ThemeDefinition
        {
            Id = "minimal-white",
            Name = "Minimal White",
            BaseMode = ThemeBaseMode.Light,
            MainBackground = "#F8FAFC",
            SecondaryBackground = "#F1F5F9",
            CardBackground = "#FFFFFF",
            BorderColor = "#CBD5E1",
            PrimaryAccent = "#0D9488",
            SecondaryAccent = "#4F46E5",
            PrimaryText = "#0F172A",
            SecondaryText = "#475569",
            SuccessColor = "#16A34A",
            ErrorColor = "#DC2626",
            WarningColor = "#D97706",
            BorderRadius = 12
        }
    ];
}

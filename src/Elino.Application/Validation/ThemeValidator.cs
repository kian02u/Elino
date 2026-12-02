using System.Text.RegularExpressions;
using Elino.Domain.Entities;

namespace Elino.Application.Validation;

/// <summary>Validates theme definitions before applying or importing JSON themes.</summary>
public static partial class ThemeValidator
{
    private static readonly HashSet<string> AllowedImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".bmp"
    };

    [GeneratedRegex(@"^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$", RegexOptions.Compiled)]
    private static partial Regex HexColorRegex();

    public static IReadOnlyList<string> Validate(ThemeDefinition theme)
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(theme.Id))
        {
            errors.Add("Theme Id is required.");
        }

        if (string.IsNullOrWhiteSpace(theme.Name))
        {
            errors.Add("Theme Name is required.");
        }

        ValidateHex(theme.MainBackground, nameof(theme.MainBackground), errors);
        ValidateHex(theme.SecondaryBackground, nameof(theme.SecondaryBackground), errors);
        ValidateHex(theme.CardBackground, nameof(theme.CardBackground), errors);
        ValidateHex(theme.BorderColor, nameof(theme.BorderColor), errors);
        ValidateHex(theme.PrimaryAccent, nameof(theme.PrimaryAccent), errors);
        ValidateHex(theme.SecondaryAccent, nameof(theme.SecondaryAccent), errors);
        ValidateHex(theme.PrimaryText, nameof(theme.PrimaryText), errors);
        ValidateHex(theme.SecondaryText, nameof(theme.SecondaryText), errors);
        ValidateHex(theme.SuccessColor, nameof(theme.SuccessColor), errors);
        ValidateHex(theme.ErrorColor, nameof(theme.ErrorColor), errors);
        ValidateHex(theme.WarningColor, nameof(theme.WarningColor), errors);

        if (theme.BorderRadius is < 0 or > 32)
        {
            errors.Add("BorderRadius must be between 0 and 32.");
        }

        if (theme.FontSize is < 9 or > 26)
        {
            errors.Add("FontSize must be between 9 and 26.");
        }

        if (theme.BackgroundOpacity is < 0.0 or > 1.0)
        {
            errors.Add("BackgroundOpacity must be between 0.0 and 1.0.");
        }

        if (theme.WindowOpacity is < 0.45 or > 1.0)
        {
            errors.Add("WindowOpacity must be between 0.45 and 1.0.");
        }

        if (theme.AnimationSpeed is < 0.25 or > 3.0)
        {
            errors.Add("AnimationSpeed must be between 0.25 and 3.0.");
        }

        if (!string.IsNullOrWhiteSpace(theme.BackgroundImagePath))
        {
            if (Uri.TryCreate(theme.BackgroundImagePath, UriKind.Absolute, out var uri) && !uri.IsFile)
            {
                errors.Add("Remote URLs are not permitted for BackgroundImagePath; use a local image file.");
            }
            else
            {
                var ext = Path.GetExtension(theme.BackgroundImagePath);
                if (!AllowedImageExtensions.Contains(ext))
                {
                    errors.Add($"Unsupported background image extension '{ext}'.");
                }
            }
        }

        return errors;
    }

    private static void ValidateHex(string? value, string field, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value) || !HexColorRegex().IsMatch(value.Trim()))
        {
            errors.Add($"{field} must be a valid #RRGGBB or #AARRGGBB hex color.");
        }
    }
}

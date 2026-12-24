using System.Globalization;
using System.Windows.Controls;
using EzShell.Core;

namespace EzShell.Settings;

/// <summary>
/// Lets only complete colours from a colour box into the settings. Without it every keystroke went into the live
/// settings, and a half-typed colour kept all other changes from being saved, even after the window was closed.
/// </summary>
public sealed class ColorRule : ValidationRule
{
    /// <summary>#AARRGGBB is allowed too.</summary>
    public bool AllowsTransparency { get; set; }

    public bool IsValid(string? text) => AllowsTransparency ? TaskbarSettings.IsValidTint(text) : StartMenuSettings.IsValidColor(text);

    public override ValidationResult Validate(object? value, CultureInfo cultureInfo) =>
        IsValid(value as string) ? ValidationResult.ValidResult : new ValidationResult(false, null);
}

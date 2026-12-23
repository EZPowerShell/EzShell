using EzShell.Core;
using System.Globalization;
using System.Windows.Controls;

namespace EzShell.Settings;

/// <summary>
/// Lets only complete colours from the tint box into the settings. Without it every keystroke went into the live
/// settings, and a half-typed colour kept all other changes from being saved, even after the window was closed.
/// </summary>
public sealed class TintRule : ValidationRule
{
    public override ValidationResult Validate(object? value, CultureInfo cultureInfo) =>
        TaskbarSettings.IsValidTint(value as string) ? ValidationResult.ValidResult : new ValidationResult(false, null);
}

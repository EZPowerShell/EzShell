using System.IO;
using System.Runtime.CompilerServices;
using EzShell.Core;

namespace EzShell.Tests;

internal static class TestData
{
    /// <summary>Keeps the tests away from the settings, log and backup of an EzShell installed on the same PC.</summary>
    [ModuleInitializer]
    internal static void Init() => AppSettings.DataDir = Path.Combine(Path.GetTempPath(), "EzShell.Tests");
}

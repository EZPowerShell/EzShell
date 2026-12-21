using System.IO;
using EzShell.Core;
using EzShell.Tweaks;
using Microsoft.Win32;

namespace EzShell.Tests;

/// <summary>
/// The promise that matters most: what EzShell changes can be put back. The registry ones use a throwaway key and
/// a temporary data folder, never the real settings or backup.
/// </summary>
public sealed class RegistryBackupTests : IDisposable
{
    private readonly string _key = @"Software\EzShell.Tests\" + Guid.NewGuid().ToString("N");
    private readonly string _oldDataDir = AppSettings.DataDir;
    private readonly string _dataDir = Directory.CreateTempSubdirectory("EzShell.Tests").FullName;

    public RegistryBackupTests() => AppSettings.DataDir = _dataDir;

    public void Dispose()
    {
        AppSettings.DataDir = _oldDataDir;
        Directory.Delete(_dataDir, recursive: true);
        if (!OperatingSystem.IsWindows()) return;
        Registry.CurrentUser.DeleteSubKeyTree(_key, throwOnMissingSubKey: false);
        using var parent = Registry.CurrentUser.OpenSubKey(@"Software\EzShell.Tests");
        if (parent is { SubKeyCount: 0 }) Registry.CurrentUser.DeleteSubKey(@"Software\EzShell.Tests", throwOnMissingSubKey: false);
    }

    [WindowsFact]
    public void Changed_values_are_put_back()
    {
        RegIo.Write(_key, "Number", RegistryValueKind.DWord, 7);
        RegIo.Write(_key, "Path", RegistryValueKind.ExpandString, "%TEMP%\\x");
        foreach (var name in new[] { "Number", "Path", "Added" })
        {
            Assert.NotNull(RegistryBackup.EnsureValue(_key, name));
            RegIo.Write(_key, name, RegistryValueKind.DWord, 1);
            Assert.Null(RegistryBackup.EnsureValue(_key, name)); // the first original is the one that counts
        }

        Assert.Equal((3, true), RegistryBackup.RestoreAll());

        Assert.Equal(7, RegIo.GetDword(_key, "Number"));
        Assert.True(RegIo.TryRead(_key, "Path", out var kind, out var data));
        Assert.Equal((RegistryValueKind.ExpandString, "%TEMP%\\x"), (kind, (string)data!));
        Assert.False(RegIo.TryRead(_key, "Added", out _, out _));
        Assert.False(File.Exists(RegistryBackup.FilePath));
    }

    [WindowsFact]
    public void A_deleted_tree_is_put_back_and_a_created_one_removed()
    {
        string existing = _key + @"\Existing", created = _key + @"\Created";
        RegIo.Write(existing + @"\InprocServer32", "", RegistryValueKind.String, "mine.dll");
        RegistryBackup.EnsureTree(existing);
        RegIo.DeleteTree(existing);
        RegistryBackup.EnsureTree(created);
        RegIo.Write(created + @"\InprocServer32", "", RegistryValueKind.String, "");

        Assert.Equal((2, true), RegistryBackup.RestoreAll());

        Assert.True(RegIo.TryRead(existing + @"\InprocServer32", "", out _, out var data));
        Assert.Equal("mine.dll", data);
        Assert.False(RegIo.KeyExists(created));
    }

    [WindowsFact]
    public void An_entry_that_is_original_again_is_forgotten()
    {
        RegistryBackup.EnsureValue(_key, "V");
        RegIo.Write(_key, "V", RegistryValueKind.DWord, 1);
        RegistryBackup.DropRestored(_ => true);
        Assert.True(RegistryBackup.Any(_ => true)); // still changed

        RegIo.DeleteValue(_key, "V");
        RegistryBackup.DropRestored(_ => true);
        Assert.False(RegistryBackup.Any(_ => true));
        Assert.False(RegIo.KeyExists(_key)); // created only to hold the value
    }

    private static KeySnap Key(string path, params ValueSnap[] values) => new() { Path = path, Values = values.ToList() };
    private static ValueSnap Value(string name, string data) => new() { Name = name, Data = data };

    [Fact]
    public void Trees_are_compared_whatever_their_order()
    {
        Assert.True(RegistryBackup.SameTree([Key("", Value("A", "1")), Key("x")], [Key("X"), Key("", Value("a", "1"))]));
        Assert.False(RegistryBackup.SameTree([Key("", Value("A", "1"))], [Key("", Value("A", "2"))]));
    }

    [Fact]
    public void A_damaged_backup_is_not_an_empty_one()
    {
        Assert.Null(RegistryBackup.Parse("null"));
        Assert.Null(RegistryBackup.Parse("{"));
        Assert.NotNull(RegistryBackup.Parse("{}"));
    }
}

using System.Reflection;
using EzShell.Core;
using EzShell.Tweaks;

namespace EzShell.Tests;

/// <summary>Marks a public static method as a test. It passes unless it throws.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class TestAttribute : Attribute { }

/// <summary>Thrown by a test that can't or mustn't run here.</summary>
public sealed class SkipException(string why) : Exception(why);

public static class Check
{
    public static void Equal<T>(T expected, T actual, string what = "")
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{(what == "" ? "" : what + ": ")}expected <{expected}>, got <{actual}>");
    }

    public static void True(bool condition, string what)
    {
        if (!condition) throw new Exception(what);
    }

    /// <summary>Same items in the same order.</summary>
    public static void List<T>(IEnumerable<T> expected, IEnumerable<T> actual, string what = "") =>
        Equal("[" + string.Join(", ", expected) + "]", "[" + string.Join(", ", actual) + "]", what);

    public static T Throws<T>(Action action, string what) where T : Exception
    {
        try { action(); }
        catch (T ex) { return ex; }
        throw new Exception($"{what}: expected {typeof(T).Name}, nothing was thrown");
    }
}

/// <summary>The temporary folder that stands in for %AppData%\EzShell.</summary>
public static class TestData
{
    /// <summary>Empties the folder and makes RegistryBackup forget what it read from it.</summary>
    public static void Fresh()
    {
        if (Directory.Exists(AppSettings.DataDir)) Directory.Delete(AppSettings.DataDir, true);
        Directory.CreateDirectory(AppSettings.DataDir);
        ForgetBackup();
    }

    /// <summary>What a new process would know about the backup: nothing until it reads the files.</summary>
    public static void ForgetBackup() =>
        typeof(RegistryBackup).GetField("_file", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, null);

    public static string PathOf(string file) => Path.Combine(AppSettings.DataDir, file);
}

public static class Program
{
    /// <summary>--registry: also run the tests that change this machine's registry (in CI only).</summary>
    public static bool RegistryRequested { get; private set; }

    public static int Main(string[] args)
    {
        // Settings, the backup and the log go to a throwaway folder, never the real %AppData%\EzShell.
        // This has to come first: the log remembers the folder the first time it is used.
        string temp = Directory.CreateTempSubdirectory("EzShell.Tests-").FullName;
        AppSettings.DataDir = temp;

        RegistryRequested = args.Contains("--registry");
        string filter = args.FirstOrDefault(a => !a.StartsWith("--")) ?? "";
        int failed = 0, passed = 0, skipped = 0;
        foreach (var m in typeof(Program).Assembly.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
                     .Where(m => m.GetCustomAttribute<TestAttribute>() != null)
                     .Where(m => $"{m.DeclaringType!.Name}.{m.Name}".Contains(filter, StringComparison.OrdinalIgnoreCase)))
        {
            string name = $"{m.DeclaringType!.Name}.{m.Name}";
            try
            {
                m.Invoke(null, null);
                passed++;
            }
            catch (TargetInvocationException ex) when (ex.InnerException is SkipException skip)
            {
                skipped++;
                Console.WriteLine($"SKIP  {name}: {skip.Message}");
            }
            catch (TargetInvocationException ex)
            {
                failed++;
                Console.WriteLine($"FAIL  {name}\n      {ex.InnerException!.Message}\n{ex.InnerException.StackTrace}");
            }
        }
        try { Directory.Delete(temp, true); } catch (Exception ex) { Console.WriteLine($"Couldn't delete {temp}: {ex.Message}"); }
        Console.WriteLine($"{passed} passed, {failed} failed, {skipped} skipped");
        return failed == 0 && passed + skipped > 0 ? 0 : 1;
    }
}

using System.Reflection;

namespace EzShell.Tests;

/// <summary>Marks a public static method as a test. It passes unless it throws.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class TestAttribute : Attribute { }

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
}

public static class Program
{
    public static int Main(string[] args)
    {
        // Settings, the backup and the log go to a throwaway folder, never the real %AppData%\EzShell.
        string filter = args.FirstOrDefault() ?? "";
        int failed = 0, passed = 0;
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
            catch (TargetInvocationException ex)
            {
                failed++;
                Console.WriteLine($"FAIL  {name}\n      {ex.InnerException!.Message}\n{ex.InnerException.StackTrace}");
            }
        }
        Console.WriteLine($"{passed} passed, {failed} failed");
        return failed == 0 && passed > 0 ? 0 : 1;
    }
}

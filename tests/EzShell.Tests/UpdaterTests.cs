using EzShell.Core;

namespace EzShell.Tests;

public static class UpdaterTests
{
    [Test]
    public static void Versions_are_ordered_like_semantic_versions()
    {
        string[] ascending = { "0.1.20", "0.2.0-beta.1", "0.2.0-beta.2", "0.2.0-beta.10", "0.2.0-dev.21", "0.2.0-dev.130", "0.2.0-rc.1", "0.2.0", "0.2.1-dev.131", "0.2.1", "0.10.0", "1.0.0" };
        for (int i = 0; i < ascending.Length; i++)
            for (int j = 0; j < ascending.Length; j++)
                Check.Equal(Math.Sign(i - j), Math.Sign(SemVer.Compare(ascending[i], ascending[j])), $"{ascending[i]} vs {ascending[j]}");
    }
}

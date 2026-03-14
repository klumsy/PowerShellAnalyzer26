namespace PowerShellAnalyzer.Tests;

internal static class TestPaths
{
    public static string FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);

        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "PowerShellAnalyzer26.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root from test base directory.");
    }

    public static string GetFixturePath(params string[] segments)
    {
        return Path.Combine([FindRepoRoot(), "tests", "PowerShellAnalyzer.Tests", "Fixtures", .. segments]);
    }
}

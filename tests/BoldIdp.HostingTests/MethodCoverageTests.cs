using System.Text.RegularExpressions;
using BoldIdp.Hosting;
using Xunit;

namespace BoldIdp.HostingTests;

/// <summary>Every method of the library is used by a test that expects it to work (SV-HOSTING AC-15).</summary>
public sealed partial class MethodCoverageTests
{
    [Fact]
    public void Every_method_has_a_test()
    {
        var called = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(PackageTests.Root(), "tests", "BoldIdp.HostingTests"), "*.cs"))
        {
            // PermissionTests calls every method, but only to see it refused.
            if (Path.GetFileName(file) is "PermissionTests.cs" or "MethodCoverageTests.cs") continue;
            called.UnionWith(Calls(File.ReadAllText(file)));
        }

        var missing = Operations.All.Keys.Where(name => !called.Contains(name)).Order(StringComparer.Ordinal).ToArray();
        Assert.True(missing.Length == 0, "No test expects these methods to work: " + string.Join(", ", missing));
    }

    [Fact]
    public void Only_calls_that_should_work_are_counted()
    {
        const string Test = """
            var sources = app.Idp.ApiSources;
            await sources.ListAsync(admin);
            await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => sources.GetAsync(admin, id));
            await app.Idp.Users.ListAsync(admin);
            """;
        Assert.Equal(["ApiSources.ListAsync", "Users.ListAsync"], Calls(Test).Order(StringComparer.Ordinal));
    }

    /// <summary>"Group.Method" for each call in the text. A name such as "sources" stands for the group it was last given.</summary>
    private static IEnumerable<string> Calls(string text)
    {
        var groups = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in Part().Matches(text))
        {
            if (m.Groups["name"].Success) groups[m.Groups["name"].Value] = m.Groups["group"].Value;
            else if (m.Groups["direct"].Success) yield return m.Groups["direct"].Value;
            else if (m.Groups["via"].Success && groups.TryGetValue(m.Groups["via"].Value, out var group)) yield return $"{group}.{m.Groups["method"].Value}";
        }
    }

    // A call that is expected to fail is matched first and not counted.
    [GeneratedRegex("""Assert\.ThrowsAsync<\w+>\(\(\) => [\w.]+|var (?<name>\w+) = \w+\.Idp\.(?<group>\w+);|\.Idp\.(?<direct>\w+\.\w+)|\b(?<via>\w+)\.(?<method>\w+Async)\b""")]
    private static partial Regex Part();
}

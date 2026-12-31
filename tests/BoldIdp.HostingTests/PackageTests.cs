using System.Xml.Linq;
using Xunit;

namespace BoldIdp.HostingTests;

/// <summary>The one published package brings along everything the shared core needs.</summary>
public sealed class PackageTests
{
    [Fact]
    public void The_library_asks_for_the_same_packages_and_versions_as_the_shared_core()
    {
        // Needed only to create database migrations; not part of a running app.
        string[] developmentOnly = ["Microsoft.EntityFrameworkCore.Design"];
        var core = new[] { "Application", "Contracts", "Domain", "Infrastructure", "SharedKernel" }
            .SelectMany(p => Packages($"BoldIdp.{p}")).Where(p => !developmentOnly.Contains(p.Split(' ')[0]));

        Assert.Equal(core.Distinct().Order(StringComparer.Ordinal), Packages("BoldIdp.Hosting").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_sample_and_the_guide_name_the_current_version_of_the_package()
    {
        var project = XDocument.Load(Path.Combine(Root(), "src", "BoldIdp.Hosting", "BoldIdp.Hosting.csproj"));
        var version = project.Descendants("Version").Single().Value;
        var sample = XDocument.Load(Path.Combine(Root(), "samples", "BoldIdp.Hosting.Sample", "BoldIdp.Hosting.Sample.csproj"));
        var guide = File.ReadAllText(Path.Combine(Root(), "docs", "guides", "Hosting-Library-Guide.md"));

        Assert.Equal(version, sample.Descendants("PackageReference").Single().Attribute("Version")!.Value);
        Assert.Contains($"BoldIdp.Hosting.{version}.nupkg", guide, StringComparison.Ordinal);
        Assert.Contains($"dotnet add package BoldIdp.Hosting --version {version}", guide, StringComparison.Ordinal);
    }

    private static IEnumerable<string> Packages(string project) =>
        XDocument.Load(Path.Combine(Root(), "src", project, project + ".csproj")).Descendants("PackageReference")
            .Select(p => $"{p.Attribute("Include")!.Value} {p.Attribute("Version")!.Value}");

    internal static string Root()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "BoldIdp.Server.sln"))) folder = folder.Parent!;
        return folder.FullName;
    }
}

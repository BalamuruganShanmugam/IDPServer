using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace BoldIdp.ArchitectureTests;

/// <summary>
/// The projects of SV-HOSTING section 1: BoldIdp.Server holds the web layer, BoldIdp.Api only starts it, and the server and the
/// library do not know each other. The Docker image is built from project files that are listed by hand, so that list is checked too.
/// </summary>
public sealed class ServerStructureTests
{
    [Fact]
    public void The_start_up_project_holds_no_code_of_its_own()
    {
        var own = typeof(global::Program).Assembly.GetTypes()
            .Where(t => t.Namespace?.StartsWith("BoldIdp", StringComparison.Ordinal) == true)
            .Select(t => t.FullName)
            .ToList();
        Assert.True(own.Count == 0, "Move to BoldIdp.Server, where the security rules look: " + string.Join(", ", own));
        Assert.DoesNotContain(typeof(global::Program).Assembly.GetTypes(), t => typeof(ControllerBase).IsAssignableFrom(t));
    }

    [Fact]
    public void The_server_project_holds_the_controllers() =>
        Assert.Contains(typeof(BoldIdp.Server.ServerApp).Assembly.GetTypes(), t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract);

    [Fact]
    public void The_server_and_the_library_do_not_reference_each_other()
    {
        Assert.DoesNotContain("BoldIdp.Hosting", References("BoldIdp.Api"));
        Assert.DoesNotContain("BoldIdp.Server", References("BoldIdp.Hosting"));
    }

    [Fact]
    public void The_docker_build_copies_every_project_file_the_server_needs()
    {
        var dockerfile = File.ReadAllText(RepoFile("Dockerfile"));
        foreach (var project in References("BoldIdp.Api"))
        {
            Assert.Contains($"COPY src/{project}/{project}.csproj src/{project}/", dockerfile);
        }

        Assert.Contains("ENTRYPOINT [\"dotnet\", \"BoldIdp.Api.dll\"]", dockerfile);
    }

    /// <summary>The project itself and all projects it references, also indirectly.</summary>
    private static HashSet<string> References(string project)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        var open = new Queue<string>([project]);
        while (open.TryDequeue(out var next))
        {
            if (!found.Add(next))
            {
                continue;
            }

            foreach (Match reference in Regex.Matches(File.ReadAllText(RepoFile($"src/{next}/{next}.csproj")), @"<ProjectReference Include=""[^""]*?([^""\\/]+)\.csproj"""))
            {
                open.Enqueue(reference.Groups[1].Value);
            }
        }

        return found;
    }

    private static string RepoFile(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BoldIdp.Server.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return Path.Combine(directory.FullName, relativePath);
    }
}

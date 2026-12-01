using System.Reflection;
using System.Text.Json;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.SchemaPackages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class SchemaPackageFactoryTests
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class SeqIds : IPackageIdGenerator
    {
        private int _n;
        public PackageId Next() => new($"pkg-test-{++_n}");
    }

    private static readonly DateTimeOffset Now = new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
    private static readonly SystemSchemaPackageLibrary Library = new();

    private static SchemaPackageFactory Factory() => new(Library, new FixedClock(Now), new SeqIds());

    public static IEnumerable<object[]> Templates() =>
        new SystemSchemaPackageLibrary().GetAll().Select(p => new object[] { p.DocumentType, p.SchemaName });

    [Theory]
    [MemberData(nameof(Templates))]
    public void Creates_Complete_Package_From_Library(string type, string schema)
    {
        var r = Factory().Create(type, schema);
        Assert.True(r.Succeeded);
        Assert.Equal(SchemaPackageFactoryError.None, r.Error);
        var p = r.Package!;
        var t = Library.FindByDocumentType(type)!;
        Assert.Equal(t.DocumentType, p.DocumentType);
        Assert.Equal(t.SchemaName, p.SchemaName);
        Assert.Equal(t.Schema, p.Schema);
        Assert.Equal(t.Classifier, p.Classifier);
        Assert.Equal(t.Documentation, p.Documentation);
        Assert.Equal(t.Mappings, p.Mappings);
        Assert.Equal(t.Tests, p.Tests);
        Assert.NotEmpty(p.Schema.Fields);
        Assert.NotEmpty(p.Mappings);
        Assert.NotEmpty(p.Tests);
    }

    [Fact]
    public void Metadata_Uses_Injected_Clock_And_Id_Generator()
    {
        var p = Factory().Create("Invoice", "Invoice Processing").Package!;
        Assert.Equal("pkg-test-1", p.PackageId.Value);
        Assert.Equal(Now, p.CreatedDate);
        Assert.Equal(Now, p.UpdatedDate);
        Assert.Equal("1.0.0", p.PackageVersion.Value);
        Assert.Equal("1.0", p.SchemaVersion.Value);
        Assert.Equal(SchemaSource.System, p.SchemaSource);
        Assert.True(p.Enabled);
        Assert.NotEqual(Library.FindByDocumentType("Invoice")!.PackageId, p.PackageId);
    }

    [Fact]
    public void Same_Inputs_Give_Identical_Output()
    {
        var a = Factory().Create("Passport", "Passport Processing").Package!;
        var b = Factory().Create("Passport", "Passport Processing").Package!;
        Assert.Equal(a.Metadata, b.Metadata);
        Assert.Equal(Json(a), Json(b));
    }

    [Fact]
    public void Each_Call_Gets_A_New_Id_And_Independent_Package()
    {
        var f = Factory();
        var a = f.Create("Invoice", "Invoice Processing").Package!;
        var b = f.Create("Invoice", "Invoice Processing").Package!;
        Assert.NotEqual(a.PackageId, b.PackageId);
        Assert.NotSame(a, b);
        Assert.NotSame(Library.FindByDocumentType("Invoice"), a);
        Assert.NotSame(a.Mappings, b.Mappings);
    }

    [Fact]
    public void Template_Library_Is_Not_Modified()
    {
        var before = Library.GetAll().Select(p => (p.PackageId, p.UpdatedDate, p.Mappings.Count, p.Tests.Count)).ToArray();
        Factory().Create("Invoice", "Invoice Processing");
        var after = Library.GetAll().Select(p => (p.PackageId, p.UpdatedDate, p.Mappings.Count, p.Tests.Count)).ToArray();
        Assert.Equal(before, after);
    }

    [Fact]
    public void Matching_Is_Case_Insensitive()
        => Assert.True(Factory().Create("invoice", "INVOICE processing").Succeeded);

    [Theory]
    [InlineData("Contract")]
    [InlineData("Unknown ")]
    [InlineData("")]
    [InlineData(null)]
    public void Unknown_Document_Type_Fails_Without_Fallback(string? type)
    {
        var r = Factory().Create(type, "Document Classifier");
        Assert.False(r.Succeeded);
        Assert.Null(r.Package);
        Assert.Equal(SchemaPackageFactoryError.UnknownDocumentType, r.Error);
    }

    [Fact]
    public void Unknown_Type_Has_Its_Own_Template()
        => Assert.True(Factory().Create("Unknown", "Document Classifier").Succeeded);

    [Theory]
    [InlineData("Invoice", "Purchase Orders")]
    [InlineData("Invoice", "")]
    [InlineData("Invoice", null)]
    public void Schema_Name_Must_Match_Template(string type, string? schema)
    {
        var r = Factory().Create(type, schema);
        Assert.False(r.Succeeded);
        Assert.Equal(SchemaPackageFactoryError.SchemaNameMismatch, r.Error);
    }

    [Fact]
    public void Failure_Does_Not_Consume_An_Id()
    {
        var f = Factory();
        f.Create("Nope", "x");
        Assert.Equal("pkg-test-1", f.Create("Invoice", "Invoice Processing").Package!.PackageId.Value);
    }

    [Theory]
    [MemberData(nameof(Templates))]
    public void Generated_Package_Passes_Validator(string type, string schema)
    {
        var p = Factory().Create(type, schema).Package!;
        var files = ToFiles(p);
        var validator = new SchemaPackageValidator(Options.Create(new SchemaPackageValidationOptions()), Library);
        var result = validator.Validate(files, isImport: false);
        Assert.True(result.IsValid, string.Join(";", result.Errors.Select(e => $"{e.Code}:{e.Target}")));
    }

    [Fact]
    public void Constructor_Rejects_Null_Dependencies()
    {
        Assert.Throws<ArgumentNullException>(() => new SchemaPackageFactory(null!, TimeProvider.System, new SeqIds()));
        Assert.Throws<ArgumentNullException>(() => new SchemaPackageFactory(Library, null!, new SeqIds()));
        Assert.Throws<ArgumentNullException>(() => new SchemaPackageFactory(Library, TimeProvider.System, null!));
    }

    [Fact]
    public void Default_Id_Generator_Gives_Valid_Unique_Ids()
    {
        var g = new GuidPackageIdGenerator();
        Assert.NotEqual(g.Next(), g.Next());
    }

    [Fact]
    public void Is_Registered_Through_Application_Di()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ISchemaPackageSource>(Library);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IPackageIdGenerator, GuidPackageIdGenerator>();
        services.AddSingleton<ISchemaPackageFactory, SchemaPackageFactory>();
        using var sp = services.BuildServiceProvider();
        Assert.IsType<SchemaPackageFactory>(sp.GetRequiredService<ISchemaPackageFactory>());

        var app = File.ReadAllText(RepoFile("src/BoldIdp.Application/Application.cs"));
        Assert.Contains("ISchemaPackageFactory, BoldIdp.Application.SchemaPackages.SchemaPackageFactory", app);
    }

    [Fact]
    public void Factory_Is_Not_Referenced_By_Query_Handlers_Or_Controllers()
    {
        var factory = typeof(ISchemaPackageFactory);
        var asms = new[] { typeof(ISchemaPackageFactory).Assembly };
        foreach (var t in asms.SelectMany(a => a.GetTypes()).Where(t => t != typeof(SchemaPackageFactory) && t.Namespace?.StartsWith("BoldIdp.Application.SchemaPackages") != true))
        {
            var used = t.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).SelectMany(c => c.GetParameters().Select(p => p.ParameterType))
                .Concat(t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly).Select(f => f.FieldType));
            Assert.DoesNotContain(factory, used);
        }
    }

    [Fact]
    public void Factory_Source_Has_No_Io_Network_Or_Direct_Clock()
    {
        var text = File.ReadAllText(RepoFile("src/BoldIdp.Application/SchemaPackages/SchemaPackageFactory.cs"));
        foreach (var banned in new[] { "System.IO", "System.Net", "HttpClient", "File.", "Directory.", "DateTime.UtcNow", "DateTimeOffset.UtcNow" })
            Assert.DoesNotContain(banned, text);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, @"Guid\.NewGuid"));
    }

    private static string Json(SchemaPackage p) => JsonSerializer.Serialize(new { p.Metadata, p.DocumentType, p.SchemaName, p.Schema, p.Classifier, p.Mappings, p.Tests, p.Documentation });

    private static List<SchemaPackageFile> ToFiles(SchemaPackage p)
    {
        string J(object o) => JsonSerializer.Serialize(o, JsonSerializerOptions.Web);
        var files = new List<SchemaPackageFile>
        {
            new("package.json", J(new Dictionary<string, object?>
            {
                ["packageId"] = p.PackageId.Value, ["packageVersion"] = p.PackageVersion.Value, ["schemaVersion"] = p.SchemaVersion.Value,
                ["source"] = p.SchemaSource.ToString(), ["documentType"] = p.DocumentType, ["schemaName"] = p.SchemaName,
                ["createdDate"] = p.CreatedDate, ["updatedDate"] = p.UpdatedDate, ["enabled"] = p.Enabled
            })),
            new("schema.json", J(p.Schema)),
            new("classifier.json", J(p.Classifier)),
            new("README.md", p.Documentation.ToMarkdown())
        };
        for (var i = 0; i < p.Mappings.Count; i++) files.Add(new($"mappings/m{i}.json", J(p.Mappings[i])));
        for (var i = 0; i < p.Tests.Count; i++) files.Add(new($"tests/t{i}.json", J(p.Tests[i])));
        return files;
    }

    private static string RepoFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, relative))) dir = dir.Parent;
        return dir is null ? throw new FileNotFoundException(relative) : Path.Combine(dir.FullName, relative);
    }
}

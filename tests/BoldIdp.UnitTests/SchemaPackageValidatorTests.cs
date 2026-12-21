using System.Text;
using System.Text.Json;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.SchemaPackages;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class SchemaPackageValidatorTests
{
    private static readonly SystemSchemaPackageLibrary Library = new();

    private static SchemaPackageValidator Validator(SchemaPackageValidationOptions? o = null) =>
        new(Options.Create(o ?? new SchemaPackageValidationOptions()), Library);

    private static string J(object o) => JsonSerializer.Serialize(o, JsonSerializerOptions.Web);

    private static List<SchemaPackageFile> Files(SchemaPackage p, string source = "Imported", string? id = "acme.invoice", string? schemaName = null)
    {
        var meta = new Dictionary<string, object?>
        {
            ["packageId"] = id,
            ["packageVersion"] = p.PackageVersion.Value,
            ["schemaVersion"] = p.SchemaVersion.Value,
            ["source"] = source,
            ["documentType"] = p.DocumentType,
            ["schemaName"] = schemaName ?? p.SchemaName,
            ["createdDate"] = p.CreatedDate,
            ["updatedDate"] = p.UpdatedDate,
            ["enabled"] = true
        };
        var files = new List<SchemaPackageFile>
        {
            new("package.json", J(meta)),
            new("schema.json", J(p.Schema)),
            new("classifier.json", J(p.Classifier)),
            new("README.md", p.Documentation.ToMarkdown())
        };
        for (var i = 0; i < p.Mappings.Count; i++) files.Add(new($"mappings/m{i}.json", J(p.Mappings[i])));
        for (var i = 0; i < p.Tests.Count; i++) files.Add(new($"tests/t{i}.json", J(p.Tests[i])));
        return files;
    }

    private static SchemaPackage Invoice => Library.FindByDocumentType("Invoice")!;

    private static List<SchemaPackageFile> Valid() => Files(Invoice);

    private static void Replace(List<SchemaPackageFile> files, string path, string content)
    {
        var i = files.FindIndex(x => x.Path == path);
        files[i] = new SchemaPackageFile(path, content);
    }

    private static void AssertCode(SchemaPackageValidationResult r, SchemaPackageValidationErrorCode code)
    {
        Assert.False(r.IsValid);
        Assert.Contains(r.Errors, e => e.Code == code);
    }

    [Fact]
    public void Valid_Package_Passes()
    {
        var r = Validator().Validate(Valid());
        Assert.True(r.IsValid, string.Join(";", r.Errors.Select(e => $"{e.Code}:{e.Target}:{e.Message}")));
    }

    public static IEnumerable<object[]> LibraryTypes() =>
        Library.GetAll().Select(p => new object[] { p.DocumentType });

    [Theory]
    [MemberData(nameof(LibraryTypes))]
    public void Every_Library_Package_Passes_As_System(string documentType)
    {
        var p = Library.FindByDocumentType(documentType)!;
        var r = Validator().Validate(Files(p, "System", p.PackageId.Value), isImport: false);
        Assert.True(r.IsValid, string.Join(";", r.Errors.Select(e => $"{e.Code}:{e.Target}:{e.Message}")));
    }

    [Fact]
    public void Null_And_Empty_Input_Are_Outcomes_Not_Exceptions()
    {
        AssertCode(Validator().Validate(null), SchemaPackageValidationErrorCode.NoFiles);
        AssertCode(Validator().Validate([]), SchemaPackageValidationErrorCode.NoFiles);
    }

    [Theory]
    [InlineData("schema.json")]
    [InlineData("classifier.json")]
    [InlineData("README.md")]
    [InlineData("package.json")]
    public void Missing_Required_File(string path)
    {
        var files = Valid();
        files.RemoveAll(x => x.Path == path);
        var r = Validator().Validate(files);
        Assert.Contains(r.Errors, e => e.Code == SchemaPackageValidationErrorCode.MissingRequiredFile && e.Target == path);
    }

    [Fact]
    public void Empty_Mappings_And_Tests_Are_Allowed()
    {
        var files = Valid().Where(x => !x.Path.StartsWith("mappings/") && !x.Path.StartsWith("tests/")).ToList();
        Assert.True(Validator().Validate(files).IsValid);
    }

    [Fact]
    public void Unexpected_Entry()
    {
        var files = Valid(); files.Add(new("run.sh", "echo hi"));
        AssertCode(Validator().Validate(files), SchemaPackageValidationErrorCode.UnexpectedEntry);
    }

    [Theory]
    [InlineData("../evil.json")]
    [InlineData("mappings/../../evil.json")]
    [InlineData("..\\evil.json")]
    [InlineData("mappings\\..\\evil.json")]
    public void Path_Traversal(string path)
    {
        var files = Valid(); files.Add(new(path, "{}"));
        AssertCode(Validator().Validate(files), SchemaPackageValidationErrorCode.PathTraversal);
    }

    [Theory]
    [InlineData("/etc/passwd")]
    [InlineData("C:/x.json")]
    public void Absolute_Path(string path)
    {
        var files = Valid(); files.Add(new(path, "{}"));
        AssertCode(Validator().Validate(files), SchemaPackageValidationErrorCode.AbsolutePath);
    }

    [Theory]
    [InlineData("schema.json")]
    [InlineData("SCHEMA.JSON")]
    public void Duplicate_Entries(string again)
    {
        var files = Valid(); files.Add(new(again, "{}"));
        AssertCode(Validator().Validate(files), SchemaPackageValidationErrorCode.DuplicateEntry);
    }

    [Fact]
    public void Too_Many_Files()
    {
        var o = new SchemaPackageValidationOptions { MaxFileCount = 3 };
        AssertCode(Validator(o).Validate(Valid()), SchemaPackageValidationErrorCode.TooManyFiles);
    }

    [Fact]
    public void Oversized_File_And_Package()
    {
        var o = new SchemaPackageValidationOptions { MaxFileSizeBytes = 100, MaxPackageSizeBytes = 200 };
        var r = Validator(o).Validate(Valid());
        Assert.Contains(r.Errors, e => e.Code == SchemaPackageValidationErrorCode.FileTooLarge);
        Assert.Contains(r.Errors, e => e.Code == SchemaPackageValidationErrorCode.PackageTooLarge);
    }

    [Fact]
    public void Oversized_Json()
    {
        var o = new SchemaPackageValidationOptions { MaxJsonSizeBytes = 100 };
        AssertCode(Validator(o).Validate(Valid()), SchemaPackageValidationErrorCode.JsonTooLarge);
    }

    [Fact]
    public void Deeply_Nested_Json()
    {
        var files = Valid();
        Replace(files, "schema.json", new string('[', 5000) + new string(']', 5000));
        AssertCode(Validator().Validate(files), SchemaPackageValidationErrorCode.JsonTooDeep);
    }

    [Fact]
    public void Malformed_Json()
    {
        var files = Valid(); Replace(files, "classifier.json", "{ not json");
        AssertCode(Validator().Validate(files), SchemaPackageValidationErrorCode.MalformedJson);
    }

    [Fact]
    public void Invalid_Package_Version()
    {
        var files = Valid(); Replace(files, "package.json", files.First(x => x.Path == "package.json").Content.Replace("1.0.0", "1.0"));
        AssertCode(Validator().Validate(files), SchemaPackageValidationErrorCode.InvalidPackageVersion);
    }

    [Fact]
    public void Invalid_Schema_Version()
    {
        var files = Valid(); Replace(files, "package.json", files.First(x => x.Path == "package.json").Content.Replace("\"1.0\"", "\"v1\""));
        AssertCode(Validator().Validate(files), SchemaPackageValidationErrorCode.InvalidSchemaVersion);
    }

    [Fact]
    public void Metadata_Missing_Field()
    {
        var files = Valid(); Replace(files, "package.json", "{}");
        AssertCode(Validator().Validate(files), SchemaPackageValidationErrorCode.MetadataMissing);
    }

    [Fact]
    public void Invalid_Schema_Definition()
    {
        var files = Valid(); Replace(files, "schema.json", "{\"schemaName\":\"\",\"documentType\":\"Invoice\",\"fields\":[]}");
        AssertCode(Validator().Validate(files), SchemaPackageValidationErrorCode.InvalidSchema);
    }

    [Fact]
    public void Schema_Without_Fields()
    {
        var files = Valid(); Replace(files, "schema.json", J(new SchemaDefinition("Invoice Processing", "Invoice", [])));
        AssertCode(Validator().Validate(files), SchemaPackageValidationErrorCode.SchemaNoFields);
    }

    [Fact]
    public void Duplicate_Field_Names_And_Display_Order()
    {
        var f = (string n, int o) => new FieldDefinition(n, FieldDataType.String, false, null, o);
        var files = Valid(); Replace(files, "schema.json", J(new SchemaDefinition("Invoice Processing", "Invoice", [f("A", 1), f("a", 1)])));
        var r = Validator().Validate(files);
        Assert.Contains(r.Errors, e => e.Code == SchemaPackageValidationErrorCode.DuplicateFieldName);
        Assert.Contains(r.Errors, e => e.Code == SchemaPackageValidationErrorCode.DuplicateDisplayOrder);
    }

    [Fact]
    public void Invalid_Classifier_Definition()
    {
        var files = Valid(); Replace(files, "classifier.json", "{\"threshold\":7}");
        AssertCode(Validator().Validate(files), SchemaPackageValidationErrorCode.InvalidClassifier);
    }

    private static List<SchemaPackageFile> WithRegex(string pattern)
    {
        var c = new ClassifierDefinition(null, [pattern], null, 0.7, null, null);
        var files = Valid(); Replace(files, "classifier.json", J(c));
        return files;
    }

    [Fact]
    public void Regex_That_Does_Not_Compile() =>
        AssertCode(Validator().Validate(WithRegex("([a-z")), SchemaPackageValidationErrorCode.InvalidRegex);

    [Theory]
    [InlineData("(a+)+$")]
    [InlineData("(.*)*x")]
    [InlineData("(\\w+\\s?)*end")]
    public void Catastrophic_Regex(string pattern) =>
        AssertCode(Validator().Validate(WithRegex(pattern)), SchemaPackageValidationErrorCode.UnsafeRegex);

    [Fact]
    public void Oversized_Regex() =>
        AssertCode(Validator().Validate(WithRegex(new string('a', 400))), SchemaPackageValidationErrorCode.UnsafeRegex);

    [Fact]
    public void Validation_Never_Runs_A_Regex_Against_Input()
    {
        // A catastrophic pattern is rejected in far less time than a single match attempt would take.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Validator().Validate(WithRegex("(a+)+$"));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Invalid_Mapping_Definition()
    {
        var files = Valid(); Replace(files, files.First(x => x.Path.StartsWith("mappings/")).Path, "{\"destination\":\"Nope\",\"entries\":[]}");
        AssertCode(Validator().Validate(files), SchemaPackageValidationErrorCode.InvalidMapping);
    }

    [Fact]
    public void Unknown_Mapping_Schema_Field()
    {
        var m = new MappingDefinition(MappingDestination.SAP, [new MappingEntryDefinition("Ghost", "X")]);
        var files = Valid(); Replace(files, files.First(x => x.Path.StartsWith("mappings/")).Path, J(m));
        AssertCode(Validator().Validate(files), SchemaPackageValidationErrorCode.UnknownMappingSchemaField);
    }

    [Fact]
    public void Invalid_Test_Definition()
    {
        var files = Valid(); Replace(files, files.First(x => x.Path.StartsWith("tests/")).Path, "{\"sampleFile\":\"../x\"}");
        AssertCode(Validator().Validate(files), SchemaPackageValidationErrorCode.InvalidTest);
    }

    [Fact]
    public void Test_Reference_Mismatches()
    {
        var t = new TestDefinition("a.pdf", "Receipt", "Other Schema", ["Ghost"], null);
        var files = Valid(); Replace(files, files.First(x => x.Path.StartsWith("tests/")).Path, J(t));
        var r = Validator().Validate(files);
        Assert.Contains(r.Errors, e => e.Code == SchemaPackageValidationErrorCode.TestClassificationMismatch);
        Assert.Contains(r.Errors, e => e.Code == SchemaPackageValidationErrorCode.TestSchemaMismatch);
        Assert.Contains(r.Errors, e => e.Code == SchemaPackageValidationErrorCode.UnknownTestField);
    }

    [Fact]
    public void Document_Type_Mismatch_Across_Files()
    {
        var files = Valid(); Replace(files, "schema.json", J(new SchemaDefinition("Invoice Processing", "Receipt", Invoice.Schema.Fields)));
        AssertCode(Validator().Validate(files), SchemaPackageValidationErrorCode.DocumentTypeMismatch);
    }

    [Fact]
    public void Custom_Document_Type_Can_Be_Imported()
    {
        // A tenant-defined schema (catalog type "Other") exports with its own document type and must import again.
        var p = Invoice;
        var files = Files(p);
        Replace(files, "package.json", files.First(x => x.Path == "package.json").Content.Replace("\"Invoice\"", "\"Spaceship\""));
        Replace(files, "schema.json", J(new SchemaDefinition(p.SchemaName, "Spaceship", p.Schema.Fields)));
        foreach (var t in files.Where(x => x.Path.StartsWith("tests/")).ToList())
            Replace(files, t.Path, t.Content.Replace("\"Invoice\"", "\"Spaceship\""));
        var result = Validator().Validate(files);
        Assert.DoesNotContain(result.Errors, e => e.Code is SchemaPackageValidationErrorCode.UnknownDocumentType or SchemaPackageValidationErrorCode.TestClassificationMismatch);
    }

    [Fact]
    public void Empty_Document_Type()
    {
        var p = Invoice;
        var files = Files(p);
        Replace(files, "schema.json", J(new SchemaDefinition(p.SchemaName, " ", p.Schema.Fields)));
        AssertCode(Validator().Validate(files), SchemaPackageValidationErrorCode.UnknownDocumentType);
    }

    [Fact]
    public void Exported_Prebuilt_Package_Can_Be_Imported()
    {
        // Import always assigns a new id and the Imported source, so a System export never overwrites the prebuilt package.
        var id = Library.GetAll().First(p => p.DocumentType == "Invoice").PackageId.Value;
        var result = Validator().Validate(Files(Invoice, "System", id, "Acme Invoice"));
        Assert.DoesNotContain(result.Errors, e => e.Code is SchemaPackageValidationErrorCode.ImportedSourceSystem or SchemaPackageValidationErrorCode.SystemPackageOverwrite);
    }

    [Fact]
    public void Invalid_Source_Value()
    {
        var files = Valid(); Replace(files, "package.json", files.First(x => x.Path == "package.json").Content.Replace("Imported", "Hacked"));
        AssertCode(Validator().Validate(files), SchemaPackageValidationErrorCode.InvalidMetadata);
    }

    [Fact]
    public void Multiple_Failures_Are_All_Returned()
    {
        var files = Valid();
        files.RemoveAll(x => x.Path == "README.md");
        files.Add(new("../x.json", "{}"));
        Replace(files, "classifier.json", "{ bad");
        var r = Validator().Validate(files);
        Assert.True(r.ErrorCount >= 3);
        Assert.Equal(r.Errors.Count, r.ErrorCount);
        Assert.StartsWith("Invalid", r.ValidationSummary);
    }

    [Fact]
    public void Output_Is_Deterministic()
    {
        var files = Valid();
        files.RemoveAll(x => x.Path == "README.md");
        files.Add(new("../x.json", "{}"));
        Replace(files, "classifier.json", "{ bad");
        Assert.Equal(J(Validator().Validate(files)), J(Validator().Validate(files)));
    }

    [Fact]
    public void Result_Is_Serializable_With_Stable_Codes()
    {
        var r = Validator().Validate(null);
        var json = J(r);
        Assert.Contains("\"NoFiles\"", json);
        var back = JsonSerializer.Deserialize<SchemaPackageValidationResult>(json, JsonSerializerOptions.Web)!;
        Assert.Equal(r.Errors, back.Errors);
    }

    [Fact]
    public void Null_Entries_Do_Not_Throw()
    {
        var files = Valid(); files.Add(null!); files.Add(new SchemaPackageFile(null!, "x"));
        var r = Validator().Validate(files);
        Assert.Contains(r.Errors, e => e.Code == SchemaPackageValidationErrorCode.InvalidPath);
    }

    private static string RepoFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, relative))) dir = dir.Parent;
        return dir is null ? throw new FileNotFoundException(relative) : Path.Combine(dir.FullName, relative);
    }

    [Fact]
    public void Limits_Are_Defined_Under_The_Configuration_Section()
    {
        Assert.Equal("Processing:SchemaPackage:Limits", SchemaPackageValidationOptions.SectionName);
        using var doc = JsonDocument.Parse(File.ReadAllText(RepoFile("src/BoldIdp.Api/appsettings.json")));
        var limits = doc.RootElement.GetProperty("Processing").GetProperty("SchemaPackage").GetProperty("Limits");
        var o = limits.Deserialize<SchemaPackageValidationOptions>(JsonSerializerOptions.Web)!;
        Assert.Equal(new SchemaPackageValidationOptions().MaxFileCount, o.MaxFileCount);
        Assert.True(o.MaxJsonDepth > 0 && o.RegexTimeoutMilliseconds > 0);
    }

    [Theory]
    [InlineData("src/BoldIdp.Application/SchemaPackages/SchemaPackageValidator.cs")]
    [InlineData("src/BoldIdp.Domain/SchemaPackages/SchemaPackageValidation.cs")]
    public void Validator_Source_Uses_No_Io_Network_Reflection_Or_Process_Apis(string file)
    {
        var text = File.ReadAllText(RepoFile(file));
        foreach (var banned in new[] { "System.IO", "System.Net", "HttpClient", "System.Reflection", "Assembly.", "Process.", "Activator", "File.", "Directory." })
            Assert.DoesNotContain(banned, text);
    }
}

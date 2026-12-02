using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace BoldIdp.IntegrationTests;

public sealed class SchemaPackagesWriteApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Base = "/api/v1/schema-packages";
    private const string AdminBase = "/api/v1/admin";
    private readonly WebApplicationFactory<Program> _factory;

    public SchemaPackagesWriteApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body = null, string? permissions = null, string? ifMatch = null, HttpContent? content = null)
    {
        var req = new HttpRequestMessage(method, url);
        if (permissions is not null) req.Headers.Add("X-User-Permissions", permissions);
        if (ifMatch is not null) req.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        if (content is not null) req.Content = content;
        else if (body is not null) req.Content = JsonContent.Create(body);
        return _factory.CreateClient().SendAsync(req);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage res) => JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;

    private async Task<string> SystemPackageIdAsync()
    {
        var catalog = await JsonAsync(await SendAsync(HttpMethod.Get, Base));
        return catalog.GetProperty("items").EnumerateArray().First(i => i.GetProperty("source").GetString() == "System").GetProperty("id").GetString()!;
    }

    // Several tests use Invoice fields (InvoiceNumber), so they pick that package explicitly instead of relying on catalog order.
    private async Task<(string Id, JsonElement Detail)> NewInvoiceCopyAsync(string name)
    {
        var catalog = await JsonAsync(await SendAsync(HttpMethod.Get, Base));
        var invoiceId = catalog.GetProperty("items").EnumerateArray()
            .First(i => i.GetProperty("source").GetString() == "System" && i.GetProperty("documentType").GetString() == "Invoice")
            .GetProperty("id").GetString()!;
        var copy = await DuplicateAsync(invoiceId, name);
        return (IdOf(copy), copy);
    }

    private async Task<JsonElement> DuplicateAsync(string id, string name)
    {
        var res = await SendAsync(HttpMethod.Post, $"{Base}/{id}/duplicate", new { schemaName = name });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return await JsonAsync(res);
    }

    private static string IdOf(JsonElement detail) => detail.GetProperty("summary").GetProperty("id").GetString()!;
    private static string VersionOf(JsonElement detail) => detail.GetProperty("summary").GetProperty("packageVersion").GetString()!;

    private async Task<(string Id, JsonElement Detail)> NewCopyAsync(string name)
    {
        var copy = await DuplicateAsync(await SystemPackageIdAsync(), name);
        return (IdOf(copy), copy);
    }

    // ---- Duplicate / lifecycle -----------------------------------------------------------------------------

    [Fact]
    public async Task Duplicate_Creates_Disabled_TenantDefined_Copy_That_Is_Editable()
    {
        var copy = await DuplicateAsync(await SystemPackageIdAsync(), "Dup Schema A");
        var summary = copy.GetProperty("summary");
        Assert.Equal("TenantDefined", summary.GetProperty("source").GetString());
        Assert.Equal("Disabled", summary.GetProperty("status").GetString());
        Assert.True(summary.GetProperty("canEdit").GetBoolean());
        Assert.Equal("1.0.0", summary.GetProperty("packageVersion").GetString());
        Assert.All(copy.GetProperty("tests").EnumerateArray(), t => Assert.Equal("Dup Schema A", t.GetProperty("expectedSchema").GetString()));
    }

    [Fact]
    public async Task Duplicate_With_Existing_Name_Conflicts_And_Unknown_Package_Is_404()
    {
        var id = await SystemPackageIdAsync();
        await DuplicateAsync(id, "Dup Schema B");
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, $"{Base}/{id}/duplicate", new { schemaName = "Dup Schema B" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, $"{Base}/nope/duplicate", new { })).StatusCode);
    }

    [Fact]
    public async Task Duplicate_Without_Name_Generates_Sequential_Server_Names_And_Preserves_DocumentType()
    {
        var (id, source) = await NewCopyAsync("Seq Base Schema");
        var baseName = "Seq Base Schema";
        var names = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            var res = await SendAsync(HttpMethod.Post, $"{Base}/{id}/duplicate", new { });
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            var d = await JsonAsync(res);
            Assert.Equal(source.GetProperty("summary").GetProperty("documentType").GetString(), d.GetProperty("summary").GetProperty("documentType").GetString());
            names.Add(d.GetProperty("summary").GetProperty("schemaName").GetString()!);
        }
        Assert.Equal(new[] { $"{baseName} Copy", $"{baseName} Copy (2)", $"{baseName} Copy (3)" }, names);
    }

    [Fact]
    public async Task Concurrent_Duplicates_Never_Share_A_Name()
    {
        var id = await SystemPackageIdAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => SendAsync(HttpMethod.Post, $"{Base}/{id}/duplicate", new { })));
        Assert.All(results, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        var names = new List<string>();
        foreach (var r in results) names.Add((await JsonAsync(r)).GetProperty("summary").GetProperty("schemaName").GetString()!);
        Assert.Equal(8, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    private async Task<string> SystemPackageIdForAsync(string documentType)
    {
        var catalog = await JsonAsync(await SendAsync(HttpMethod.Get, Base));
        return catalog.GetProperty("items").EnumerateArray()
            .First(i => i.GetProperty("source").GetString() == "System" && i.GetProperty("documentType").GetString() == documentType).GetProperty("id").GetString()!;
    }

    [Theory]
    [InlineData("Bank Statement", 3)]
    [InlineData("Invoice", 3)]
    [InlineData("ID Card", 2)]
    public async Task System_Packages_Ship_Default_Rules(string documentType, int count)
    {
        var id = await SystemPackageIdForAsync(documentType);
        var rules = await JsonAsync(await SendAsync(HttpMethod.Get, $"{Base}/{id}/schema/rules"));
        Assert.Equal(count, rules.GetArrayLength());
        Assert.All(rules.EnumerateArray(), r => Assert.Equal("Error", r.GetProperty("severity").GetString()));
    }

    [Fact]
    public async Task Rules_Are_Saved_Validated_Duplicated_Exported_And_Imported_And_Executed()
    {
        var sourceId = await SystemPackageIdForAsync("Invoice");
        var copy = await DuplicateAsync(sourceId, "Rules Source Invoice");
        var id = IdOf(copy);
        Assert.Equal(3, copy.GetProperty("schema").GetProperty("rules").GetArrayLength());

        // invalid: duplicate id, empty message, unknown field
        var bad = await SendAsync(HttpMethod.Put, $"{Base}/{id}/schema/rules", new object[]
        {
            new { id = "a", type = "RequiredField", severity = "Error", expression = "invoiceNumber != null", message = "x" },
            new { id = "A", type = "RequiredField", severity = "Error", expression = "invoiceNumber != null", message = "x" },
            new { id = "b", type = "RequiredField", severity = "Error", expression = "nope != null", message = "x" }
        }, ifMatch: "\"" + VersionOf(copy) + "\"");
        Assert.Equal((HttpStatusCode)422, bad.StatusCode);
        var text = await bad.Content.ReadAsStringAsync();
        Assert.Contains("Duplicate rule id", text);
        Assert.Contains("unknown field", text);

        var empty = await SendAsync(HttpMethod.Put, $"{Base}/{id}/schema/rules", new object[]
        {
            new { id = "c", type = "RequiredField", severity = "Error", expression = "invoiceNumber != null", message = "" }
        }, ifMatch: "\"" + VersionOf(copy) + "\"");
        Assert.Equal((HttpStatusCode)422, empty.StatusCode);

        var badType = await SendAsync(HttpMethod.Put, $"{Base}/{id}/schema/rules", new object[]
        {
            new { id = "c", type = "Bogus", severity = "Error", expression = "invoiceNumber != null", message = "m" }
        }, ifMatch: "\"" + VersionOf(copy) + "\"");
        Assert.True((int)badType.StatusCode is >= 400 and < 500, badType.StatusCode.ToString());

        var ok = await SendAsync(HttpMethod.Put, $"{Base}/{id}/schema/rules", new object[]
        {
            new { id = "req", type = "RequiredField", severity = "Error", expression = "invoiceNumber != null", message = "Invoice Number is required." },
            new { id = "warn", type = "NumericValidation", severity = "Warning", expression = "totalAmount >= 100", message = "Small invoice." }
        }, ifMatch: "\"" + VersionOf(copy) + "\"");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var saved = await JsonAsync(ok);
        Assert.Equal(2, saved.GetProperty("schema").GetProperty("rules").GetArrayLength());

        var run = await JsonAsync(await SendAsync(HttpMethod.Post, $"{Base}/{id}/validate/rules", new { values = new Dictionary<string, string> { ["totalAmount"] = "50" } }));
        Assert.False(run.GetProperty("isValid").GetBoolean());
        Assert.Equal("Invoice Number is required.", run.GetProperty("errors")[0].GetString());
        Assert.Equal("Small invoice.", run.GetProperty("warnings")[0].GetString());

        var good = await JsonAsync(await SendAsync(HttpMethod.Post, $"{Base}/{id}/validate/rules", new { values = new Dictionary<string, string> { ["invoiceNumber"] = "INV-1", ["totalAmount"] = "500" } }));
        Assert.True(good.GetProperty("isValid").GetBoolean());
        Assert.Empty(good.GetProperty("warnings").EnumerateArray());

        // duplicate keeps rules
        var dup = await DuplicateAsync(id, "Rules Dup Invoice");
        Assert.Equal(saved.GetProperty("schema").GetProperty("rules").GetRawText(), dup.GetProperty("schema").GetProperty("rules").GetRawText());

        // export / import keeps rules
        var bytes = await DownloadAsync(id);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Delete, $"{Base}/{id}")).StatusCode);
        var import = await SendAsync(HttpMethod.Post, $"{Base}/import", content: Upload(bytes));
        Assert.Equal(HttpStatusCode.Created, import.StatusCode);
        var imported = (await JsonAsync(import)).GetProperty("package");
        Assert.Equal(saved.GetProperty("schema").GetProperty("rules").GetRawText(), imported.GetProperty("schema").GetProperty("rules").GetRawText());
    }

    [Fact]
    public async Task Classifier_Is_Created_Returned_Saved_Duplicated_Exported_And_Imported_Without_Loss()
    {
        var blank = await SendAsync(HttpMethod.Post, Base, new { packageName = "Classifier Blank", documentCategory = "Invoice", businessArea = "Finance" });
        Assert.Equal(HttpStatusCode.Created, blank.StatusCode);
        var blankDetail = await JsonAsync(blank);
        var cls = blankDetail.GetProperty("classifier");
        foreach (var name in new[] { "keywords", "regexPatterns", "examplePhrases", "threshold", "confidenceRules", "llmEscalation" })
            Assert.True(cls.TryGetProperty(name, out _), name);
        Assert.Equal(0.5, cls.GetProperty("threshold").GetDouble());

        var (id, copy) = await NewCopyAsync("Classifier Full");
        var save = await SendAsync(HttpMethod.Put, $"{Base}/{id}/classifier", new
        {
            keywords = new[] { new { term = "invoice", weight = 0.8 }, new { term = "bill to", weight = 0.8 } },
            regexPatterns = new[] { @"INV-\d+" },
            examplePhrases = new[] { "Invoice date" },
            threshold = 0.65,
            confidenceRules = new[] { new { name = "boost", weight = 0.2 } },
            llmEscalation = new { enabled = true, threshold = 0.4, provider = "azure-openai" }
        }, ifMatch: "\"" + VersionOf(copy) + "\"");
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        var saved = await JsonAsync(save);
        Assert.NotEqual(VersionOf(copy), VersionOf(saved));   // classifier change bumps the package version
        var expected = saved.GetProperty("classifier").GetRawText();

        var reloaded = await JsonAsync(await SendAsync(HttpMethod.Get, $"{Base}/{id}"));
        Assert.Equal(expected, reloaded.GetProperty("classifier").GetRawText());

        // stale version is refused
        var stale = await SendAsync(HttpMethod.Put, $"{Base}/{id}/classifier", new { keywords = new[] { new { term = "x" } } }, ifMatch: "\"" + VersionOf(copy) + "\"");
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);

        var dup = await DuplicateAsync(id, "Classifier Full Dup");
        Assert.Equal(expected, dup.GetProperty("classifier").GetRawText());

        var bytes = await DownloadAsync(id);
        using (var zip = new ZipArchive(new MemoryStream(bytes)))
            Assert.Contains("classifier.json", zip.Entries.Select(e => e.FullName));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Delete, $"{Base}/{id}")).StatusCode);
        var import = await SendAsync(HttpMethod.Post, $"{Base}/import", content: Upload(bytes));
        Assert.Equal(HttpStatusCode.Created, import.StatusCode);
        Assert.Equal(expected, (await JsonAsync(import)).GetProperty("package").GetProperty("classifier").GetRawText());
    }

    [Theory]
    [InlineData("""{"keywords":[{"term":" "}],"threshold":0.5}""")]
    [InlineData("""{"keywords":[{"term":"a"},{"term":"A"}],"threshold":0.5}""")]
    [InlineData("""{"keywords":[{"term":"a"}],"regexPatterns":["("],"threshold":0.5}""")]
    [InlineData("""{"keywords":[{"term":"a"}],"threshold":2}""")]
    [InlineData("""{"keywords":[null],"threshold":0.5}""")]
    [InlineData("""{"keywords":[{"term":"a"}],"threshold":0.5,"llmEscalation":{"enabled":true,"threshold":0.5,"provider":null}}""")]
    public async Task Invalid_Classifier_Returns_422_Not_500(string json)
    {
        var (id, copy) = await NewCopyAsync("Classifier Bad " + Guid.NewGuid().ToString("N")[..8]);
        var res = await SendAsync(HttpMethod.Put, $"{Base}/{id}/classifier", content: new StringContent(json, Encoding.UTF8, "application/json"), ifMatch: "\"" + VersionOf(copy) + "\"");
        Assert.Equal((HttpStatusCode)422, res.StatusCode);
        Assert.Equal(VersionOf(copy), VersionOf(await JsonAsync(await SendAsync(HttpMethod.Get, $"{Base}/{id}"))));
    }

    [Fact]
    public async Task Duplicate_Template_Returns_Defaults()
    {
        var id = await SystemPackageIdAsync();
        var template = await SendAsync(HttpMethod.Get, $"{Base}/{id}/duplicate/template");
        Assert.Equal(HttpStatusCode.OK, template.StatusCode);
        var body = await JsonAsync(template);
        Assert.Equal(id, body.GetProperty("sourcePackageId").GetString());
        Assert.Contains(" Copy", body.GetProperty("defaultNewName").GetString());
        Assert.True(body.GetProperty("artifactCopyOptions").GetProperty("copyTests").GetBoolean());
    }

    [Fact]
    public async Task Duplicate_Advanced_Copies_Selected_Artifacts_And_Sets_Provenance_Metadata()
    {
        var sourceId = await SystemPackageIdAsync();
        var response = await SendAsync(HttpMethod.Post, $"{Base}/{sourceId}/duplicate/advanced", new
        {
            newPackageName = "Dup Schema Advanced A",
            newPackageDescription = "advanced copy",
            newPackageCategory = "Invoice",
            newPackageBusinessArea = "Finance",
            newPackageTags = new[] { "advanced", "invoice" },
            copySchema = true,
            copyClassifier = false,
            copyMapping = false,
            copyValidation = false,
            copyDocumentation = false,
            copyTests = false,
            copyTestAssetFiles = false,
            resetVersion = true,
            resetMetadata = true
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var copy = await JsonAsync(response);
        Assert.Equal(sourceId, copy.GetProperty("summary").GetProperty("sourcePackageId").GetString());
        Assert.NotEqual(JsonValueKind.Null, copy.GetProperty("summary").GetProperty("duplicationDate").ValueKind);
        Assert.Equal("1.0.0", copy.GetProperty("summary").GetProperty("packageVersion").GetString());
        Assert.Empty(copy.GetProperty("tests").EnumerateArray());
        Assert.Empty(copy.GetProperty("mappings").EnumerateArray());
        Assert.Empty(copy.GetProperty("validationRules").EnumerateArray());
        Assert.Equal("", copy.GetProperty("documentation").GetProperty("businessDescription").GetString());
    }

    [Fact]
    public async Task Duplicate_Advanced_Validates_Request()
    {
        var sourceId = await SystemPackageIdAsync();
        var response = await SendAsync(HttpMethod.Post, $"{Base}/{sourceId}/duplicate/advanced", new
        {
            newPackageName = "??",
            newPackageDescription = new string('x', 600),
            newPackageCategory = "",
            newPackageBusinessArea = "",
            newPackageTags = Enumerable.Range(1, 25).Select(i => $"tag-{i}").ToArray()
        });

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        var content = await response.Content.ReadAsStringAsync();
        Assert.Contains("Package name", content);
        Assert.Contains("Description is limited", content);
        Assert.Contains("Document category is required", content);
    }

    [Fact]
    public async Task Create_Blank_Package_Creates_TenantDefined_With_Metadata_And_Starter_Content()
    {
        var body = new
        {
            packageName = "Blank Schema A",
            description = "A new blank schema package",
            documentCategory = "Invoice",
            businessArea = "Finance",
            tags = new[] { "blank", "finance" }
        };

        var created = await SendAsync(HttpMethod.Post, Base, body);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var package = await JsonAsync(created);

        Assert.Equal("Blank Schema A", package.GetProperty("summary").GetProperty("schemaName").GetString());
        Assert.Equal("TenantDefined", package.GetProperty("summary").GetProperty("source").GetString());
        // Schema.md: a new schema is always created inactive.
        Assert.Equal("Disabled", package.GetProperty("summary").GetProperty("status").GetString());
        Assert.Equal("A new blank schema package", package.GetProperty("summary").GetProperty("description").GetString());
        Assert.Equal("Finance", package.GetProperty("summary").GetProperty("businessArea").GetString());
        Assert.Equal("Invoice", package.GetProperty("summary").GetProperty("category").GetString());
        Assert.Single(package.GetProperty("schema").GetProperty("fields").EnumerateArray());
    }

    [Fact]
    public async Task Document_Classifier_Can_Be_Deactivated_And_Activated_Again()
    {
        // The Document Classifier is the fallback for unknown documents. It matches on no keyword, so the keyword check must not block it.
        var catalog = await JsonAsync(await SendAsync(HttpMethod.Get, Base));
        var id = catalog.GetProperty("items").EnumerateArray()
            .First(i => i.GetProperty("schemaName").GetString() == "Document Classifier").GetProperty("id").GetString()!;
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"{Base}/{id}/disable")).StatusCode);
            var enabled = await SendAsync(HttpMethod.Post, $"{Base}/{id}/enable");
            Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
            Assert.Equal("Enabled", (await JsonAsync(enabled)).GetProperty("summary").GetProperty("status").GetString());
        }
        finally
        {
            await SendAsync(HttpMethod.Post, $"{Base}/{id}/enable");
        }
    }

    [Fact]
    public async Task A_Classifier_Without_Keywords_Is_Still_Rejected_For_Other_Document_Types()
    {
        var type = $"Contract {Guid.NewGuid():N}";
        var created = await JsonAsync(await SendAsync(HttpMethod.Post, Base, new { packageName = $"Contract {Guid.NewGuid():N}"[..40], description = "", documentCategory = type, businessArea = "Legal", tags = Array.Empty<string>() }));
        var id = IdOf(created);
        var detail = await SendAsync(HttpMethod.Get, $"{Base}/{id}");
        var etag = detail.Headers.ETag!.Tag;
        var emptyClassifier = new { keywords = Array.Empty<object>(), regexPatterns = Array.Empty<string>(), examplePhrases = Array.Empty<string>(), confidenceThreshold = 0.5, confidenceRules = Array.Empty<object>(), llmEscalation = new { enabled = false, threshold = 0.0 } };
        // Only the fallback is exempt: any other schema still cannot be left with nothing to match on.
        var rejected = await SendAsync(HttpMethod.Put, $"{Base}/{id}/classifier", emptyClassifier, ifMatch: etag);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Contains("at least one keyword", await rejected.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Duplicate_Keeps_The_Requested_Name_And_Description()
    {
        var systemId = await SystemPackageIdAsync();
        var name = $"Dup Named {Guid.NewGuid():N}"[..30];
        var response = await SendAsync(HttpMethod.Post, $"{Base}/{systemId}/duplicate", new { schemaName = name, description = "Copied for the UK team" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var copy = await JsonAsync(response);
        var stored = await JsonAsync(await SendAsync(HttpMethod.Get, $"{Base}/{IdOf(copy)}"));
        Assert.Equal(name, stored.GetProperty("summary").GetProperty("schemaName").GetString());
        Assert.Equal("Copied for the UK team", stored.GetProperty("summary").GetProperty("description").GetString());
        Assert.Equal("Disabled", stored.GetProperty("summary").GetProperty("status").GetString());
    }

    [Fact]
    public async Task Create_Blank_Package_Is_Always_Inactive_And_Can_Be_Activated()
    {
        // Schema.md: a new schema is created Inactive, even for a document type no other schema handles.
        var type = $"Contract {Guid.NewGuid():N}";
        var created = await SendAsync(HttpMethod.Post, Base, new { packageName = $"Contract {Guid.NewGuid():N}"[..40], description = "", documentCategory = type, businessArea = "Legal", tags = Array.Empty<string>() });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var package = await JsonAsync(created);
        var id = IdOf(package);
        Assert.Equal("Disabled", package.GetProperty("summary").GetProperty("status").GetString());

        var enabled = await SendAsync(HttpMethod.Post, $"{Base}/{id}/enable");
        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
        Assert.Equal("Enabled", (await JsonAsync(enabled)).GetProperty("summary").GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"{Base}/{id}/disable")).StatusCode);
        Assert.Equal("Disabled", (await JsonAsync(await SendAsync(HttpMethod.Get, $"{Base}/{id}"))).GetProperty("summary").GetProperty("status").GetString());
    }

    [Fact]
    public async Task Enable_Deactivates_The_Package_That_Handled_The_Same_Type()
    {
        var systemId = await SystemPackageIdAsync();
        var copyId = IdOf(await DuplicateAsync(systemId, "Dup Schema E"));
        try
        {
            var ok = await SendAsync(HttpMethod.Post, $"{Base}/{copyId}/enable");
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            Assert.Equal("Enabled", (await JsonAsync(ok)).GetProperty("summary").GetProperty("status").GetString());
            var system = await JsonAsync(await SendAsync(HttpMethod.Get, $"{Base}/{systemId}"));
            Assert.Equal("Disabled", system.GetProperty("summary").GetProperty("status").GetString());

            // Re-activating the prebuilt package works and switches the copy off again.
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"{Base}/{systemId}/enable")).StatusCode);
            var copy = await JsonAsync(await SendAsync(HttpMethod.Get, $"{Base}/{copyId}"));
            Assert.Equal("Disabled", copy.GetProperty("summary").GetProperty("status").GetString());
        }
        finally
        {
            await SendAsync(HttpMethod.Post, $"{Base}/{systemId}/enable");
        }
    }

    [Fact]
    public async Task Mutations_Require_Manage_Permission()
    {
        var id = await SystemPackageIdAsync();
        var urls = new[]
        {
            (HttpMethod.Post, $"{Base}/{id}/duplicate"), (HttpMethod.Post, $"{Base}/{id}/duplicate/advanced"), (HttpMethod.Post, $"{Base}/{id}/enable"), (HttpMethod.Post, $"{Base}/{id}/disable"),
            (HttpMethod.Post, $"{Base}"),
            (HttpMethod.Post, $"{Base}/{id}/restore"), (HttpMethod.Delete, $"{Base}/{id}"), (HttpMethod.Put, $"{Base}/{id}"),
            (HttpMethod.Put, $"{Base}/{id}/schema"), (HttpMethod.Post, $"{Base}/{id}/schema/fields"),
            (HttpMethod.Patch, $"{Base}/{id}/schema/fields/InvoiceNumber"), (HttpMethod.Delete, $"{Base}/{id}/schema/fields/InvoiceNumber"),
            (HttpMethod.Put, $"{Base}/{id}/classifier"), (HttpMethod.Post, $"{Base}/{id}/classifier/keywords"),
            (HttpMethod.Patch, $"{Base}/{id}/classifier/keywords/invoice"), (HttpMethod.Delete, $"{Base}/{id}/classifier/keywords/invoice"),
            (HttpMethod.Post, $"{Base}/{id}/classifier/patterns"), (HttpMethod.Delete, $"{Base}/{id}/classifier/patterns/0"),
            (HttpMethod.Post, $"{Base}/{id}/classifier/rules"), (HttpMethod.Patch, $"{Base}/{id}/classifier/rules/amountBoost"),
            (HttpMethod.Delete, $"{Base}/{id}/classifier/rules/amountBoost"), (HttpMethod.Patch, $"{Base}/{id}/classifier/llm"),
            (HttpMethod.Put, $"{Base}/{id}/mapping"), (HttpMethod.Post, $"{Base}/{id}/mapping/entries"), (HttpMethod.Delete, $"{Base}/{id}/mapping/entries/SAP:0"),
            (HttpMethod.Patch, $"{Base}/{id}/mapping/entries/SAP:0"), (HttpMethod.Post, $"{Base}/{id}/mapping/destinations"),
            (HttpMethod.Put, $"{Base}/{id}/validation"), (HttpMethod.Post, $"{Base}/{id}/validation/rules"),
            (HttpMethod.Patch, $"{Base}/{id}/validation/rules/rule1"), (HttpMethod.Delete, $"{Base}/{id}/validation/rules/rule1"),
            (HttpMethod.Put, $"{Base}/{id}/test-assets"), (HttpMethod.Put, $"{Base}/{id}/readme"),
            (HttpMethod.Put, $"{Base}/{id}/documentation"), (HttpMethod.Patch, $"{Base}/{id}/documentation/sections/business-description"),
            (HttpMethod.Post, $"{Base}/import"), (HttpMethod.Post, $"{Base}/import/validate"),
            (HttpMethod.Post, $"{Base}/import/configure"), (HttpMethod.Post, $"{Base}/import/analyze"), (HttpMethod.Post, $"{Base}/import/conflicts")
        };
        foreach (var (method, url) in urls)
        {
            var res = await SendAsync(method, url, new { }, permissions: "Schema.Read", ifMatch: "\"1.0.0\"");
            Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"{method} {url} returned {res.StatusCode}");
        }
    }

    // ---- Artifact saves ------------------------------------------------------------------------------------

    [Fact]
    public async Task Readme_Save_Changes_Only_The_Readme_And_Bumps_Only_The_Package_Version()
    {
        var (id, copy) = await NewCopyAsync("Artifact Readme");
        var save = await SendAsync(HttpMethod.Put, $"{Base}/{id}/readme", new { markdown = "## Business Description\n\nEdited text\n" }, ifMatch: "\"1.0.0\"");
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        var saved = await JsonAsync(save);

        Assert.Equal("1.0.1", VersionOf(saved));
        Assert.Equal(copy.GetProperty("summary").GetProperty("schemaVersion").GetString(), saved.GetProperty("summary").GetProperty("schemaVersion").GetString());
        Assert.Equal("Edited text", saved.GetProperty("documentation").GetProperty("businessDescription").GetString());
        Assert.Equal(copy.GetProperty("schema").GetRawText(), saved.GetProperty("schema").GetRawText());
        Assert.Equal(copy.GetProperty("classifier").GetRawText(), saved.GetProperty("classifier").GetRawText());
        Assert.Equal("\"1.0.1\"", save.Headers.ETag?.Tag);
    }

    [Fact]
    public async Task Documentation_Endpoints_Support_Get_Save_Section_Update_And_Preview()
    {
        var (id, _) = await NewCopyAsync("Artifact Documentation Ops");

        var getReadme = await SendAsync(HttpMethod.Get, $"{Base}/{id}/readme");
        Assert.Equal(HttpStatusCode.OK, getReadme.StatusCode);
        Assert.Contains("Business Description", (await JsonAsync(getReadme)).GetProperty("markdown").GetString());

        var getDocumentation = await SendAsync(HttpMethod.Get, $"{Base}/{id}/documentation");
        Assert.Equal(HttpStatusCode.OK, getDocumentation.StatusCode);

        var saveDocumentation = await SendAsync(HttpMethod.Put, $"{Base}/{id}/documentation", new
        {
            businessDescription = "Overview",
            schemaDescription = "Schema details",
            fieldNotes = "Field notes",
            versionNotes = "Version notes",
            erpNotes = "ERP notes",
            migrationNotes = "Migration notes",
            knownIssues = "Known issues"
        }, ifMatch: "\"1.0.0\"");
        Assert.Equal(HttpStatusCode.OK, saveDocumentation.StatusCode);

        var patchSection = await SendAsync(HttpMethod.Patch, $"{Base}/{id}/documentation/sections/business-description",
            new { content = "Business description update", lastModifiedBy = "integration-test" }, ifMatch: "\"1.0.1\"");
        Assert.Equal(HttpStatusCode.OK, patchSection.StatusCode);

        var section = await SendAsync(HttpMethod.Get, $"{Base}/{id}/documentation/sections/business-description");
        Assert.Equal(HttpStatusCode.OK, section.StatusCode);
        var sectionBody = await JsonAsync(section);
        Assert.Equal("business-description", sectionBody.GetProperty("section").GetString());
        Assert.Equal("Business description update", sectionBody.GetProperty("content").GetString());
        Assert.Equal("integration-test", sectionBody.GetProperty("lastModifiedBy").GetString());

        var preview = await SendAsync(HttpMethod.Post, $"{Base}/{id}/documentation/preview", new
        {
            sections = new Dictionary<string, string> { ["business-description"] = "Preview value" }
        });
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.Contains("<article><pre>", (await JsonAsync(preview)).GetProperty("html").GetString());
    }

    [Fact]
    public async Task Documentation_Section_Validation_Rejects_Unknown_Section_And_Length_Limits()
    {
        var (id, _) = await NewCopyAsync("Artifact Documentation Validation");

        var unknown = await SendAsync(HttpMethod.Patch, $"{Base}/{id}/documentation/sections/unknown", new { content = "x" }, ifMatch: "\"1.0.0\"");
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);

        var tooLong = new string('x', 2001);
        var lengthFailure = await SendAsync(HttpMethod.Patch, $"{Base}/{id}/documentation/sections/business-description",
            new { content = tooLong }, ifMatch: "\"1.0.0\"");
        Assert.Equal((HttpStatusCode)422, lengthFailure.StatusCode);
        Assert.Contains("limited to", await lengthFailure.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Schema_Save_Bumps_Schema_Minor_Version_And_Leaves_Other_Artifacts_Alone()
    {
        var (id, copy) = await NewCopyAsync("Artifact Schema");
        var schema = copy.GetProperty("schema");
        var fields = schema.GetProperty("fields").EnumerateArray().Select(f => JsonSerializer.Deserialize<Dictionary<string, object?>>(f.GetRawText())!).ToList();
        fields[0]["required"] = !fields[0]["required"]!.ToString()!.Equals("True", StringComparison.OrdinalIgnoreCase);
        var body = new { schemaName = schema.GetProperty("schemaName").GetString(), documentType = schema.GetProperty("documentType").GetString(), fields };

        var save = await SendAsync(HttpMethod.Put, $"{Base}/{id}/schema", body, ifMatch: "\"1.0.0\"");
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        var saved = await JsonAsync(save);
        Assert.Equal("1.0.1", VersionOf(saved));
        Assert.Equal("1.1", saved.GetProperty("summary").GetProperty("schemaVersion").GetString());
        Assert.Equal(copy.GetProperty("classifier").GetRawText(), saved.GetProperty("classifier").GetRawText());
    }

    [Fact]
    public async Task Classifier_Mapping_And_TestAssets_Saves_Work_Independently()
    {
        var (id, copy) = await NewCopyAsync("Artifact Others");

        var c = await SendAsync(HttpMethod.Put, $"{Base}/{id}/classifier", copy.GetProperty("classifier"), ifMatch: "\"1.0.0\"");
        Assert.Equal(HttpStatusCode.OK, c.StatusCode);
        Assert.Equal("1.0.0", VersionOf(await JsonAsync(c)));   // identical content: no change, no bump

        var m = await SendAsync(HttpMethod.Put, $"{Base}/{id}/mapping", Array.Empty<object>(), ifMatch: "\"1.0.0\"");
        Assert.Equal(HttpStatusCode.OK, m.StatusCode);
        var mapped = await JsonAsync(m);
        if (copy.GetProperty("mappings").GetArrayLength() > 0) Assert.Equal("1.0.1", VersionOf(mapped));
        Assert.Equal(0, mapped.GetProperty("mappings").GetArrayLength());

        var t = await SendAsync(HttpMethod.Put, $"{Base}/{id}/test-assets", Array.Empty<object>(), ifMatch: $"\"{VersionOf(mapped)}\"");
        Assert.Equal(HttpStatusCode.OK, t.StatusCode);
        Assert.Equal(0, (await JsonAsync(t)).GetProperty("tests").GetArrayLength());
    }

    [Fact]
    public async Task Package_Wide_Save_Still_Works_Alongside_Artifact_Saves()
    {
        var (id, copy) = await NewCopyAsync("Artifact Whole");
        var body = new
        {
            schema = copy.GetProperty("schema"), classifier = copy.GetProperty("classifier"),
            documentation = new { businessDescription = "Whole", schemaDescription = "", fieldNotes = "", versionNotes = "", erpNotes = "", migrationNotes = "", knownIssues = "" },
            mappings = copy.GetProperty("mappings"), tests = copy.GetProperty("tests")
        };
        var save = await SendAsync(HttpMethod.Put, $"{Base}/{id}", body, ifMatch: "\"1.0.0\"");
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        var saved = await JsonAsync(save);
        Assert.Equal("1.0.1", VersionOf(saved));
        Assert.Equal("Whole", saved.GetProperty("documentation").GetProperty("businessDescription").GetString());
    }

    [Fact]
    public async Task Save_Requires_IfMatch_And_Rejects_A_Stale_Version()
    {
        var (id, _) = await NewCopyAsync("Artifact Concurrency");
        var markdown = new { markdown = "## Business Description\n\nOne\n" };

        var missing = await SendAsync(HttpMethod.Put, $"{Base}/{id}/readme", markdown);
        Assert.Equal((HttpStatusCode)428, missing.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, $"{Base}/{id}/readme", markdown, ifMatch: "\"1.0.0\"")).StatusCode);

        var stale = await SendAsync(HttpMethod.Put, $"{Base}/{id}/readme", new { markdown = "## Business Description\n\nTwo\n" }, ifMatch: "\"1.0.0\"");
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Contains("1.0.1", await stale.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Invalid_Artifact_Is_Rejected_With_Reasons_And_Changes_Nothing()
    {
        var (id, copy) = await NewCopyAsync("Artifact Invalid");
        var bad = new[] { new { destination = "SAP", entries = new[] { new { schemaField = "NoSuchField", targetField = "X", transform = "none", placeholder = false } } } };
        var res = await SendAsync(HttpMethod.Put, $"{Base}/{id}/mapping", bad, ifMatch: "\"1.0.0\"");
        Assert.Equal((HttpStatusCode)422, res.StatusCode);
        Assert.Contains("NoSuchField", await res.Content.ReadAsStringAsync());

        var after = await JsonAsync(await SendAsync(HttpMethod.Get, $"{Base}/{id}"));
        Assert.Equal("1.0.0", VersionOf(after));
        Assert.Equal(copy.GetProperty("mappings").GetRawText(), after.GetProperty("mappings").GetRawText());
    }

    [Fact]
    public async Task Mapping_Endpoints_Support_Get_Add_Update_Remove_And_AddDestination()
    {
        var (id, copy) = await NewInvoiceCopyAsync("Artifact Mapping Ops");

        var get = await SendAsync(HttpMethod.Get, $"{Base}/{id}/mapping");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal(copy.GetProperty("mappings").GetRawText(), (await JsonAsync(get)).GetRawText());

        var addDestinationBody = new
        {
            destination = "Custom",
            entries = new[]
            {
                new { schemaField = "InvoiceNumber", targetField = "customField1", transform = "none", placeholder = false, description = "new", condition = "Amount > 0", defaultValue = "NA", required = true }
            }
        };

        var addDestination = await SendAsync(HttpMethod.Post, $"{Base}/{id}/mapping/destinations", addDestinationBody, ifMatch: "\"1.0.0\"");
        Assert.Equal(HttpStatusCode.OK, addDestination.StatusCode);
        var afterDestination = await JsonAsync(addDestination);
        Assert.Contains(afterDestination.GetProperty("mappings").EnumerateArray(), m => m.GetProperty("destination").GetString() == "Custom");

        var addEntryBody = new
        {
            destination = "Custom",
            entry = new { schemaField = "InvoiceDate", targetField = "customField2", transform = "dateISO", placeholder = false, description = "date", condition = "true", defaultValue = "", required = false }
        };

        var addEntry = await SendAsync(HttpMethod.Post, $"{Base}/{id}/mapping/entries", addEntryBody, ifMatch: "\"1.0.1\"");
        Assert.Equal(HttpStatusCode.OK, addEntry.StatusCode);
        var updateBody = new { destination = "Custom", targetField = "customField2Updated", transform = "uppercase", required = true };

        var update = await SendAsync(HttpMethod.Patch, $"{Base}/{id}/mapping/entries/Custom:1", updateBody, ifMatch: "\"1.0.2\"");
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var updated = await JsonAsync(update);
        var custom = updated.GetProperty("mappings").EnumerateArray().First(m => m.GetProperty("destination").GetString() == "Custom");
        Assert.Equal("customField2Updated", custom.GetProperty("entries")[1].GetProperty("targetField").GetString());

        var remove = await SendAsync(HttpMethod.Delete, $"{Base}/{id}/mapping/entries/Custom:1", ifMatch: "\"1.0.3\"");
        Assert.Equal(HttpStatusCode.OK, remove.StatusCode);
        var removed = await JsonAsync(remove);
        var customAfter = removed.GetProperty("mappings").EnumerateArray().First(m => m.GetProperty("destination").GetString() == "Custom");
        Assert.Single(customAfter.GetProperty("entries").EnumerateArray());
    }

    [Fact]
    public async Task Mapping_Entry_Validation_Rejects_Invalid_Target_And_Invalid_EntryId()
    {
        var (id, _) = await NewCopyAsync("Artifact Mapping Validation");
        var invalidTarget = new
        {
            destination = "SAP",
            entry = new { schemaField = "InvoiceNumber", targetField = "invalid target", transform = "none", placeholder = false }
        };

        var rejected = await SendAsync(HttpMethod.Post, $"{Base}/{id}/mapping/entries", invalidTarget, ifMatch: "\"1.0.0\"");
        Assert.Equal((HttpStatusCode)422, rejected.StatusCode);
        Assert.Contains("not valid", await rejected.Content.ReadAsStringAsync());

        var badEntryId = await SendAsync(HttpMethod.Delete, $"{Base}/{id}/mapping/entries/BadEntryId", ifMatch: "\"1.0.0\"");
        Assert.Equal(HttpStatusCode.BadRequest, badEntryId.StatusCode);
    }

    [Fact]
    public async Task Schema_Field_Endpoints_Support_Get_Add_Update_Remove()
    {
        var (id, copy) = await NewCopyAsync("Artifact Schema Field Ops");
        var getSchema = await SendAsync(HttpMethod.Get, $"{Base}/{id}/schema");
        Assert.Equal(HttpStatusCode.OK, getSchema.StatusCode);
        Assert.Equal(copy.GetProperty("schema").GetRawText(), (await JsonAsync(getSchema)).GetRawText());

        var addFieldBody = new
        {
            field = new
            {
                name = "PurchaseOrderNumber",
                dataType = "string",
                required = false,
                hints = Array.Empty<string>(),
                pattern = "^PO-",
                allowedValues = (string[]?)null,
                displayOrder = 999
            }
        };

        var addField = await SendAsync(HttpMethod.Post, $"{Base}/{id}/schema/fields", addFieldBody, ifMatch: "\"1.0.0\"");
        Assert.Equal(HttpStatusCode.OK, addField.StatusCode);

        var updateField = await SendAsync(HttpMethod.Patch, $"{Base}/{id}/schema/fields/PurchaseOrderNumber", new { required = true, displayOrder = 1000 }, ifMatch: "\"1.0.1\"");
        Assert.Equal(HttpStatusCode.OK, updateField.StatusCode);

        var removeField = await SendAsync(HttpMethod.Delete, $"{Base}/{id}/schema/fields/PurchaseOrderNumber", ifMatch: "\"1.0.2\"");
        Assert.Equal(HttpStatusCode.OK, removeField.StatusCode);
        Assert.DoesNotContain((await JsonAsync(removeField)).GetProperty("schema").GetProperty("fields").EnumerateArray(), f => f.GetProperty("name").GetString() == "PurchaseOrderNumber");
    }

    [Fact]
    public async Task TestAssets_Endpoints_Support_File_Case_Run_And_Results()
    {
        var (id, _) = await NewInvoiceCopyAsync("Artifact Test Assets Ops");

        // Mock sample: the copied package already has a test case that points at placeholder-sample.pdf, and the server requires
        // every test case's sample to be uploaded, so that file goes in first. Versions bump by one patch per save.
        var placeholder = await SendAsync(HttpMethod.Post, $"{Base}/{id}/test-assets/files", new
        {
            fileName = "placeholder-sample.pdf",
            contentBase64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("placeholder"))
        }, ifMatch: "\"1.0.0\"");
        Assert.Equal(HttpStatusCode.OK, placeholder.StatusCode);

        var upload = await SendAsync(HttpMethod.Post, $"{Base}/{id}/test-assets/files", new
        {
            fileName = "invoice-001.pdf",
            contentBase64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("sample"))
        }, ifMatch: "\"1.0.1\"");
        Assert.Equal(HttpStatusCode.OK, upload.StatusCode);

        var files = await SendAsync(HttpMethod.Get, $"{Base}/{id}/test-assets/files");
        Assert.Equal(HttpStatusCode.OK, files.StatusCode);
        Assert.Contains((await JsonAsync(files)).EnumerateArray(), x => x.GetProperty("fileName").GetString() == "invoice-001.pdf");

        var addCase = await SendAsync(HttpMethod.Post, $"{Base}/{id}/test-assets/cases", new
        {
            sampleFile = "invoice-001.pdf",
            id = "invoice-001",
            name = "Invoice 001",
            expectedFields = new[] { "InvoiceNumber" },
            expectedClassification = "Invoice",
            expectedConfidence = 0.91,
            tags = new[] { "smoke" },
            enabled = true,
            expectedJson = "{\"invoiceNumber\":\"INV-001\"}"
        }, ifMatch: "\"1.0.2\"");
        Assert.Equal(HttpStatusCode.OK, addCase.StatusCode);

        var tests = await SendAsync(HttpMethod.Get, $"{Base}/{id}/test-assets");
        Assert.Equal(HttpStatusCode.OK, tests.StatusCode);
        Assert.Contains((await JsonAsync(tests)).EnumerateArray(), x => x.GetProperty("id").GetString() == "invoice-001");

        var run = await SendAsync(HttpMethod.Post, $"{Base}/{id}/test-assets/run", new { testCaseIds = new[] { "invoice-001" }, parallel = false });
        Assert.Equal(HttpStatusCode.OK, run.StatusCode);
        Assert.Single((await JsonAsync(run)).GetProperty("results").EnumerateArray());

        var results = await SendAsync(HttpMethod.Get, $"{Base}/{id}/test-assets/results");
        Assert.Equal(HttpStatusCode.OK, results.StatusCode);
        Assert.Single((await JsonAsync(results)).GetProperty("results").EnumerateArray());

        var download = await SendAsync(HttpMethod.Get, $"{Base}/{id}/test-assets/files/invoice-001.pdf");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("sample", System.Text.Encoding.UTF8.GetString(await download.Content.ReadAsByteArrayAsync()));
    }

    [Fact]
    public async Task TestAssets_FileUpload_Rejects_Invalid_Base64()
    {
        var (id, _) = await NewCopyAsync("Artifact Test Asset Validation");

        var badUpload = await SendAsync(HttpMethod.Post, $"{Base}/{id}/test-assets/files", new
        {
            fileName = "invoice-001.pdf",
            contentBase64 = "%%%"
        }, ifMatch: "\"1.0.0\"");

        Assert.Equal((HttpStatusCode)422, badUpload.StatusCode);
        Assert.Contains("base64", await badUpload.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Classifier_Endpoints_Support_Get_Keyword_Pattern_Rule_And_Llm_Updates()
    {
        var (id, copy) = await NewCopyAsync("Artifact Classifier Ops");
        var getClassifier = await SendAsync(HttpMethod.Get, $"{Base}/{id}/classifier");
        Assert.Equal(HttpStatusCode.OK, getClassifier.StatusCode);
        Assert.Equal(copy.GetProperty("classifier").GetRawText(), (await JsonAsync(getClassifier)).GetRawText());

        var addKeyword = await SendAsync(HttpMethod.Post, $"{Base}/{id}/classifier/keywords", new { keyword = new { term = "invoice", weight = 0.6 } }, ifMatch: "\"1.0.0\"");
        Assert.Equal(HttpStatusCode.OK, addKeyword.StatusCode);

        var addPattern = await SendAsync(HttpMethod.Post, $"{Base}/{id}/classifier/patterns", new { pattern = "INV-[0-9]+" }, ifMatch: "\"1.0.1\"");
        Assert.Equal(HttpStatusCode.OK, addPattern.StatusCode);

        var addRule = await SendAsync(HttpMethod.Post, $"{Base}/{id}/classifier/rules", new { rule = new { name = "amountBoost", weight = 0.2 } }, ifMatch: "\"1.0.2\"");
        Assert.Equal(HttpStatusCode.OK, addRule.StatusCode);

        var patchRule = await SendAsync(HttpMethod.Patch, $"{Base}/{id}/classifier/rules/amountBoost", new { weight = 0.3 }, ifMatch: "\"1.0.3\"");
        Assert.Equal(HttpStatusCode.OK, patchRule.StatusCode);

        var patchLlm = await SendAsync(HttpMethod.Patch, $"{Base}/{id}/classifier/llm", new { enabled = true, threshold = 0.8, provider = "azure-openai" }, ifMatch: "\"1.0.4\"");
        Assert.Equal(HttpStatusCode.OK, patchLlm.StatusCode);

        var removeRule = await SendAsync(HttpMethod.Delete, $"{Base}/{id}/classifier/rules/amountBoost", ifMatch: "\"1.0.5\"");
        Assert.Equal(HttpStatusCode.OK, removeRule.StatusCode);
    }

    [Fact]
    public async Task Validation_Endpoints_Support_Get_Add_Update_Remove_And_Validate()
    {
        var (id, _) = await NewInvoiceCopyAsync("Artifact Validation Ops");
        var initialGet = await SendAsync(HttpMethod.Get, $"{Base}/{id}/validation");
        Assert.Equal(HttpStatusCode.OK, initialGet.StatusCode);
        Assert.Empty((await JsonAsync(initialGet)).EnumerateArray());

        var addRuleBody = new
        {
            rule = new
            {
                id = "invoice-required",
                name = "Invoice Number Required",
                description = "invoice number must be provided",
                fieldName = "InvoiceNumber",
                ruleType = "required",
                parameters = new { },
                errorMessage = "Invoice number is required",
                enabled = true,
                severity = "error"
            }
        };

        var addRule = await SendAsync(HttpMethod.Post, $"{Base}/{id}/validation/rules", addRuleBody, ifMatch: "\"1.0.0\"");
        Assert.Equal(HttpStatusCode.OK, addRule.StatusCode);
        var added = await JsonAsync(addRule);
        Assert.Single(added.GetProperty("validationRules").EnumerateArray());

        var updateRuleBody = new { name = "Invoice Number Required Updated", severity = "warning", enabled = false };
        var updateRule = await SendAsync(HttpMethod.Patch, $"{Base}/{id}/validation/rules/invoice-required", updateRuleBody, ifMatch: "\"1.0.1\"");
        Assert.Equal(HttpStatusCode.OK, updateRule.StatusCode);
        var updated = await JsonAsync(updateRule);
        var rule = updated.GetProperty("validationRules")[0];
        Assert.Equal("Invoice Number Required Updated", rule.GetProperty("name").GetString());
        Assert.Equal("warning", rule.GetProperty("severity").GetString());

        var validation = await SendAsync(HttpMethod.Post, $"{Base}/{id}/validate");
        Assert.Equal(HttpStatusCode.OK, validation.StatusCode);
        Assert.True((await JsonAsync(validation)).GetProperty("isValid").GetBoolean());

        var removeRule = await SendAsync(HttpMethod.Delete, $"{Base}/{id}/validation/rules/invoice-required", ifMatch: "\"1.0.2\"");
        Assert.Equal(HttpStatusCode.OK, removeRule.StatusCode);
        Assert.Empty((await JsonAsync(removeRule)).GetProperty("validationRules").EnumerateArray());
    }

    [Fact]
    public async Task Validation_Rules_Reject_Unknown_Field()
    {
        var (id, _) = await NewCopyAsync("Artifact Validation Invalid");
        var badRuleBody = new
        {
            rule = new
            {
                id = "bad-rule",
                name = "Bad Rule",
                fieldName = "DoesNotExist",
                ruleType = "required",
                parameters = new { },
                enabled = true,
                severity = "error"
            }
        };

        var rejected = await SendAsync(HttpMethod.Post, $"{Base}/{id}/validation/rules", badRuleBody, ifMatch: "\"1.0.0\"");
        Assert.Equal((HttpStatusCode)422, rejected.StatusCode);
        Assert.Contains("unknown field", await rejected.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task System_Packages_Can_Be_Edited_But_Never_Deleted()
    {
        var id = await SystemPackageIdAsync();
        var before = await JsonAsync(await SendAsync(HttpMethod.Get, $"{Base}/{id}"));
        Assert.True(before.GetProperty("summary").GetProperty("canEdit").GetBoolean());

        var res = await SendAsync(HttpMethod.Put, $"{Base}/{id}/readme", new { markdown = "## Business Description\n\nEdited system readme" }, ifMatch: $"\"{VersionOf(before)}\"");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.NotEqual(VersionOf(before), VersionOf(await JsonAsync(res)));

        var delete = await SendAsync(HttpMethod.Delete, $"{Base}/{id}");
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
        Assert.Contains("cannot be deleted", await delete.Content.ReadAsStringAsync());
    }

    // ---- Soft delete ----------------------------------------------------------------------------------------

    [Fact]
    public async Task Delete_Archives_With_Audit_Hides_From_Catalog_And_Can_Be_Restored()
    {
        var (id, _) = await NewCopyAsync("Archive Me");

        var del = await SendAsync(HttpMethod.Delete, $"{Base}/{id}?reason=obsolete");
        Assert.Equal(HttpStatusCode.OK, del.StatusCode);
        var archived = await JsonAsync(del);
        Assert.Equal("Archived", archived.GetProperty("summary").GetProperty("status").GetString());
        Assert.Equal("obsolete", archived.GetProperty("archive").GetProperty("reason").GetString());
        Assert.False(string.IsNullOrWhiteSpace(archived.GetProperty("archive").GetProperty("archivedBy").GetString()));
        var actions = archived.GetProperty("summary").GetProperty("allowedActions").EnumerateArray().Select(a => a.GetString()).ToList();
        Assert.Contains("Restore", actions);
        Assert.DoesNotContain("Edit", actions);
        Assert.False(archived.GetProperty("summary").GetProperty("canEdit").GetBoolean());

        var visible = await JsonAsync(await SendAsync(HttpMethod.Get, Base));
        Assert.DoesNotContain(visible.GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetString() == id);
        var all = await JsonAsync(await SendAsync(HttpMethod.Get, $"{Base}?includeArchived=true"));
        Assert.Contains(all.GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetString() == id);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"{Base}/{id}")).StatusCode);

        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Put, $"{Base}/{id}/readme", new { markdown = "x" }, ifMatch: "\"1.0.0\"")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, $"{Base}/{id}/enable")).StatusCode);

        var restore = await SendAsync(HttpMethod.Post, $"{Base}/{id}/restore");
        Assert.Equal(HttpStatusCode.OK, restore.StatusCode);
        var restored = await JsonAsync(restore);
        Assert.Equal("Disabled", restored.GetProperty("summary").GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, restored.GetProperty("archive").ValueKind);
    }

    [Fact]
    public async Task Enabled_Package_Is_Deactivated_And_Archived_On_Delete()
    {
        var systemId = await SystemPackageIdAsync();
        var copyId = IdOf(await DuplicateAsync(systemId, "Archive Enabled"));
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"{Base}/{copyId}/enable")).StatusCode);
            var res = await SendAsync(HttpMethod.Delete, $"{Base}/{copyId}?reason=cleanup");
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Equal("Archived", (await JsonAsync(res)).GetProperty("summary").GetProperty("status").GetString());

            // Restored packages come back inactive.
            var restored = await JsonAsync(await SendAsync(HttpMethod.Post, $"{Base}/{copyId}/restore"));
            Assert.Equal("Disabled", restored.GetProperty("summary").GetProperty("status").GetString());
        }
        finally
        {
            await SendAsync(HttpMethod.Post, $"{Base}/{systemId}/enable");
        }
    }

    // ---- Export / import -------------------------------------------------------------------------------------

    private async Task<byte[]> DownloadAsync(string id)
    {
        var res = await SendAsync(HttpMethod.Get, $"{Base}/{id}/export/download");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("application/zip", res.Content.Headers.ContentType?.MediaType);
        return await res.Content.ReadAsByteArrayAsync();
    }

    private static MultipartFormDataContent Upload(byte[] zip)
    {
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(zip);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/zip");
        content.Add(file, "file", "package.zip");
        return content;
    }

    [Fact]
    public async Task Export_Describes_The_Download_And_Returns_A_Real_Package_Archive()
    {
        var (id, _) = await NewCopyAsync("Export Me");
        var info = await JsonAsync(await SendAsync(HttpMethod.Get, $"{Base}/{id}/export"));
        var bytes = await DownloadAsync(id);
        Assert.Equal(bytes.LongLength, info.GetProperty("contentLength").GetInt64());
        Assert.EndsWith(".zip", info.GetProperty("fileName").GetString());
        Assert.Contains(id, info.GetProperty("downloadUrl").GetString());

        using var zip = new ZipArchive(new MemoryStream(bytes));
        var names = zip.Entries.Select(e => e.FullName).ToList();
        foreach (var required in new[] { "package.json", "schema.json", "classifier.json", "README.md" }) Assert.Contains(required, names);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"{Base}/nope/export")).StatusCode);
    }

    [Fact]
    public async Task Exported_Package_Validates_And_Imports_As_An_Imported_Package_With_A_New_Id()
    {
        var (id, copy) = await NewCopyAsync("Round Trip Source");
        var bytes = await DownloadAsync(id);

        // The name is taken by the source, so validation reports the conflict and the name the import will use.
        var validation = await JsonAsync(await SendAsync(HttpMethod.Post, $"{Base}/import/validate", content: Upload(bytes)));
        Assert.True(validation.GetProperty("isValid").GetBoolean());
        Assert.Contains("already exists", validation.GetProperty("conflicts")[0].GetString());
        Assert.Equal(copy.GetProperty("summary").GetProperty("fieldCount").GetInt32(), validation.GetProperty("package").GetProperty("fieldCount").GetInt32());
        var newName = validation.GetProperty("package").GetProperty("schemaName").GetString();
        Assert.EndsWith("Copy", newName);

        var import = await SendAsync(HttpMethod.Post, $"{Base}/import", content: Upload(bytes));
        Assert.Equal(HttpStatusCode.Created, import.StatusCode);
        var imported = (await JsonAsync(import)).GetProperty("package");
        Assert.NotEqual(id, IdOf(imported));
        Assert.Equal(newName, imported.GetProperty("summary").GetProperty("schemaName").GetString());
        Assert.Equal("Imported", imported.GetProperty("summary").GetProperty("source").GetString());
        // The prebuilt package for the type is active, so the import arrives inactive.
        Assert.Equal("Disabled", imported.GetProperty("summary").GetProperty("status").GetString());
        Assert.True(imported.GetProperty("summary").GetProperty("canEdit").GetBoolean());
        Assert.Equal(copy.GetProperty("schema").GetProperty("fields").GetRawText(), imported.GetProperty("schema").GetProperty("fields").GetRawText());
    }

    [Fact]
    public async Task Exported_Prebuilt_Package_Imports_As_A_New_Imported_Package()
    {
        var systemId = await SystemPackageIdAsync();
        var bytes = await DownloadAsync(systemId);   // exports claim source System

        var validation = await JsonAsync(await SendAsync(HttpMethod.Post, $"{Base}/import/validate", content: Upload(bytes)));
        Assert.True(validation.GetProperty("isValid").GetBoolean());

        var res = await SendAsync(HttpMethod.Post, $"{Base}/import", content: Upload(bytes));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var imported = (await JsonAsync(res)).GetProperty("package");
        Assert.NotEqual(systemId, IdOf(imported));
        Assert.Equal("Imported", imported.GetProperty("summary").GetProperty("source").GetString());

        // The prebuilt package is untouched.
        var system = await JsonAsync(await SendAsync(HttpMethod.Get, $"{Base}/{systemId}"));
        Assert.Equal("System", system.GetProperty("summary").GetProperty("source").GetString());
    }

    [Fact]
    public async Task Import_Rejects_Bad_Uploads()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, $"{Base}/import/validate", content: Upload(Encoding.UTF8.GetBytes("not a zip")))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, $"{Base}/import", content: new MultipartFormDataContent())).StatusCode);

        // A traversal path is rejected by the validator, not written anywhere.
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            using var w = new StreamWriter(zip.CreateEntry("../evil.json").Open());
            w.Write("{}");
        }
        var validation = await JsonAsync(await SendAsync(HttpMethod.Post, $"{Base}/import/validate", content: Upload(stream.ToArray())));
        Assert.False(validation.GetProperty("isValid").GetBoolean());
    }

    [Fact]
    public async Task Export_Configure_And_Validate_Return_Expected_Artifact_Details()
    {
        var (id, _) = await NewCopyAsync("Configured Export Source");
        var body = new
        {
            includeSchema = true,
            includeClassifier = true,
            includeMapping = false,
            includeValidation = true,
            includeDocumentation = false,
            includeTests = false,
            includeMetadata = true,
            format = 0,
            compressionLevel = 1
        };

        var configured = await JsonAsync(await SendAsync(HttpMethod.Post, $"{Base}/{id}/export/configure", body));
        Assert.True(configured.GetProperty("estimatedSize").GetInt64() > 0);
        Assert.Contains("mapping", configured.GetProperty("excludedArtifacts").EnumerateArray().Select(x => x.GetString()));
        Assert.Contains("documentation", configured.GetProperty("excludedArtifacts").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(JsonValueKind.String, configured.GetProperty("exportId").ValueKind);

        var validation = await JsonAsync(await SendAsync(HttpMethod.Post, $"{Base}/{id}/export/validate", new { exportConfiguration = body }));
        Assert.True(validation.GetProperty("isValid").GetBoolean());
        Assert.Empty(validation.GetProperty("validationErrors").EnumerateArray());
    }

    [Fact]
    public async Task Export_Download_Respects_Configuration_From_ExportId()
    {
        var (id, _) = await NewCopyAsync("Selective Export Source");
        var configuration = new
        {
            includeSchema = true,
            includeClassifier = false,
            includeMapping = false,
            includeValidation = false,
            includeDocumentation = false,
            includeTests = false,
            includeMetadata = true,
            format = 0,
            compressionLevel = 2
        };

        var configured = await JsonAsync(await SendAsync(HttpMethod.Post, $"{Base}/{id}/export/configure", configuration));
        var exportId = configured.GetProperty("exportId").GetString();

        var bytes = await (await SendAsync(HttpMethod.Get, $"{Base}/{id}/export/download?exportId={Uri.EscapeDataString(exportId!)}")).Content.ReadAsByteArrayAsync();
        using var zip = new ZipArchive(new MemoryStream(bytes));
        var names = zip.Entries.Select(e => e.FullName).ToList();
        Assert.Contains("package.json", names);
        Assert.Contains("schema.json", names);
        Assert.DoesNotContain("classifier.json", names);
        Assert.DoesNotContain("README.md", names);
    }

    [Fact]
    public async Task Export_Validate_Rejects_Unsupported_Format()
    {
        var (id, _) = await NewCopyAsync("Invalid Export Format");
        var res = await SendAsync(HttpMethod.Post, $"{Base}/{id}/export/validate", new
        {
            exportConfiguration = new
            {
                includeSchema = true,
                includeClassifier = true,
                includeMapping = true,
                includeValidation = true,
                includeDocumentation = true,
                includeTests = true,
                includeMetadata = true,
                format = 2,
                compressionLevel = 2
            }
        });

        var body = await JsonAsync(res);
        Assert.False(body.GetProperty("isValid").GetBoolean());
        Assert.Contains("Only ZIP export format is currently supported.", body.GetProperty("validationErrors").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public async Task Import_Configure_Returns_Selected_Artifacts_And_Import_Id()
    {
        var (id, _) = await NewCopyAsync("Import Configure Source");
        using var zip = new ZipArchive(new MemoryStream(await DownloadAsync(id)));
        var files = zip.Entries.Select(e => { using var r = new StreamReader(e.Open()); return new { path = e.FullName, content = r.ReadToEnd() }; }).ToList();

        var response = await JsonAsync(await SendAsync(HttpMethod.Post, $"{Base}/import/configure", new
        {
            configuration = new
            {
                importSchema = true,
                importClassifier = true,
                importMapping = false,
                importValidation = false,
                importDocumentation = true,
                importTests = false,
                importMetadata = true,
                overwriteExisting = false,
                validateOnly = true,
                conflictResolution = 0
            },
            files
        }));

        Assert.Equal(JsonValueKind.String, response.GetProperty("importId").ValueKind);
        Assert.Contains("schema", response.GetProperty("selectedArtifacts").EnumerateArray().Select(x => x.GetString()));
        Assert.DoesNotContain("mapping", response.GetProperty("selectedArtifacts").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public async Task Import_Analyze_Returns_Package_Metadata_And_Available_Artifacts()
    {
        var (id, _) = await NewCopyAsync("Import Analyze Source");
        using var zip = new ZipArchive(new MemoryStream(await DownloadAsync(id)));
        var files = zip.Entries.Select(e => { using var r = new StreamReader(e.Open()); return new { path = e.FullName, content = r.ReadToEnd() }; }).ToList();

        var response = await JsonAsync(await SendAsync(HttpMethod.Post, $"{Base}/import/analyze", new { files, fileName = "package.zip" }));
        Assert.Equal("Import Analyze Source", response.GetProperty("packageName").GetString());
        Assert.Contains("metadata", response.GetProperty("availableArtifacts").EnumerateArray().Select(x => x.GetString()));
        Assert.Empty(response.GetProperty("errors").EnumerateArray());
    }

    [Fact]
    public async Task Import_Conflicts_Returns_Detected_Name_Conflict()
    {
        var (id, _) = await NewCopyAsync("Import Conflict Source");
        using var zip = new ZipArchive(new MemoryStream(await DownloadAsync(id)));
        var files = zip.Entries.Select(e => { using var r = new StreamReader(e.Open()); return new { path = e.FullName, content = r.ReadToEnd() }; }).ToList();

        var response = await JsonAsync(await SendAsync(HttpMethod.Post, $"{Base}/import/conflicts", new
        {
            files,
            request = new { conflictType = 1, resolution = 2, newPackageId = "import-conflict-source-copy" }
        }));

        Assert.True(response.GetProperty("hasConflicts").GetBoolean());
        Assert.Contains("Package name already exists.", response.GetProperty("conflicts").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public async Task Admin_Packages_Endpoints_Return_Data_For_Manage_Users()
    {
        var list = await SendAsync(HttpMethod.Get, $"{AdminBase}/packages");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var listBody = await JsonAsync(list);
        Assert.True(listBody.GetProperty("totalCount").GetInt32() > 0);

        var packageSummary = listBody.GetProperty("items")[0];
        Assert.Equal(JsonValueKind.String, packageSummary.GetProperty("owner").ValueKind);

        var packageId = packageSummary.GetProperty("id").GetString();
        var detail = await SendAsync(HttpMethod.Get, $"{AdminBase}/packages/{packageId}");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"{AdminBase}/system/stats")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"{AdminBase}/system/health")).StatusCode);
    }

    [Fact]
    public async Task Admin_Bulk_Operations_And_Purge_Work_For_Archived_Package()
    {
        var (id, _) = await NewCopyAsync("Admin Bulk Source");

        var disable = await JsonAsync(await SendAsync(HttpMethod.Post, $"{AdminBase}/packages/bulk-disable", new { packageIds = new[] { id } }));
        Assert.Equal(1, disable.GetProperty("successCount").GetInt32());

        var archive = await JsonAsync(await SendAsync(HttpMethod.Post, $"{AdminBase}/packages/bulk-archive", new { packageIds = new[] { id }, reason = "cleanup" }));
        Assert.Equal(1, archive.GetProperty("successCount").GetInt32());

        var archived = await JsonAsync(await SendAsync(HttpMethod.Get, $"{AdminBase}/packages/archived"));
        Assert.Contains(id, archived.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetString()));

        var purge = await SendAsync(HttpMethod.Delete, $"{AdminBase}/packages/{id}/purge");
        Assert.Equal(HttpStatusCode.NoContent, purge.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"{Base}/{id}")).StatusCode);
    }

    [Fact]
    public async Task Admin_Bulk_Operations_Support_Filter_Targeting()
    {
        var (id, _) = await NewCopyAsync("Admin Filter Source");

        var disable = await JsonAsync(await SendAsync(HttpMethod.Post, $"{AdminBase}/packages/bulk-disable", new
        {
            packageIds = Array.Empty<string>(),
            allMatchingFilter = true,
            filter = new { searchTerm = "Admin Filter Source", source = "TenantDefined", status = "Disabled" }
        }));

        Assert.Equal(1, disable.GetProperty("successCount").GetInt32());
        Assert.DoesNotContain(disable.GetProperty("failures").EnumerateArray(), x => x.GetProperty("packageId").GetString() == id);
    }

    [Fact]
    public async Task Admin_Ownership_Transfer_Updates_Owner_And_User_Package_Filter()
    {
        var (id, _) = await NewCopyAsync("Admin Owner Source");
        var transfer = await SendAsync(HttpMethod.Post, $"{AdminBase}/packages/{id}/ownership", new { newOwner = "ops-user" });
        Assert.Equal(HttpStatusCode.OK, transfer.StatusCode);

        var transferred = await JsonAsync(transfer);
        Assert.Equal("ops-user", transferred.GetProperty("summary").GetProperty("owner").GetString());

        var users = await JsonAsync(await SendAsync(HttpMethod.Get, $"{AdminBase}/users/ops-user/packages"));
        Assert.Contains(id, users.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task Admin_Maintenance_Updates_System_Stats_LastMaintenance()
    {
        var beforeStats = await JsonAsync(await SendAsync(HttpMethod.Get, $"{AdminBase}/system/stats"));
        var before = beforeStats.GetProperty("lastMaintenance").ValueKind;

        var maintenance = await JsonAsync(await SendAsync(HttpMethod.Post, $"{AdminBase}/system/maintenance", new { operations = new[] { 0, 3 } }));
        Assert.Equal(2, maintenance.GetProperty("completedOperations").EnumerateArray().Count());

        var afterStats = await JsonAsync(await SendAsync(HttpMethod.Get, $"{AdminBase}/system/stats"));
        Assert.Equal(JsonValueKind.String, afterStats.GetProperty("lastMaintenance").ValueKind);
        if (before == JsonValueKind.String)
            Assert.NotEqual(beforeStats.GetProperty("lastMaintenance").GetString(), afterStats.GetProperty("lastMaintenance").GetString());
    }

    [Fact]
    public async Task Admin_Endpoints_Require_Manage_Permission()
    {
        var checks = new (HttpMethod Method, string Url, object? Body)[]
        {
            (HttpMethod.Get, $"{AdminBase}/packages", null),
            (HttpMethod.Get, $"{AdminBase}/packages/unknown", null),
            (HttpMethod.Post, $"{AdminBase}/packages/bulk-enable", new { packageIds = new[] { "x" } }),
            (HttpMethod.Post, $"{AdminBase}/packages/bulk-disable", new { packageIds = new[] { "x" } }),
            (HttpMethod.Post, $"{AdminBase}/packages/bulk-archive", new { packageIds = new[] { "x" } }),
            (HttpMethod.Post, $"{AdminBase}/packages/bulk-restore", new { packageIds = new[] { "x" } }),
            (HttpMethod.Get, $"{AdminBase}/packages/archived", null),
            (HttpMethod.Delete, $"{AdminBase}/packages/unknown/purge", null),
            (HttpMethod.Get, $"{AdminBase}/system/stats", null),
            (HttpMethod.Get, $"{AdminBase}/system/health", null),
            (HttpMethod.Post, $"{AdminBase}/system/maintenance", new { operations = new[] { 0 } }),
            (HttpMethod.Get, $"{AdminBase}/users/user/packages", null),
            (HttpMethod.Post, $"{AdminBase}/packages/unknown/ownership", new { newOwner = "x" })
        };

        foreach (var check in checks)
        {
            var response = await SendAsync(check.Method, check.Url, check.Body, permissions: "Schema.Read");
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Fact]
    public async Task Import_Accepts_A_Json_File_Set_Too()
    {
        var (id, _) = await NewCopyAsync("Json Import Source");
        using var zip = new ZipArchive(new MemoryStream(await DownloadAsync(id)));
        var files = zip.Entries.Select(e => { using var r = new StreamReader(e.Open()); return new { path = e.FullName, content = r.ReadToEnd() }; }).ToList();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Delete, $"{Base}/{id}")).StatusCode);

        var res = await SendAsync(HttpMethod.Post, $"{Base}/import", new { files });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
    }
}

using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>S-005R artifact contract: every package, however it was made, returns every artifact, never null, and keeps it through save/duplicate/export/import.</summary>
public sealed class SchemaPackageArtifactContractTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Base = "/api/v1/schema-packages";
    private static readonly string[] Artifacts = ["schema", "classifier", "documentation", "mappings", "tests", "testAssetFiles", "validationRules"];
    private readonly WebApplicationFactory<Program> _factory;

    public SchemaPackageArtifactContractTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage r) => JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;

    private async Task<string> SystemIdAsync(HttpClient c)
    {
        var cat = await JsonAsync(await c.GetAsync(Base));
        return cat.GetProperty("items").EnumerateArray().First(i => i.GetProperty("source").GetString() == "System" && i.GetProperty("documentType").GetString() == "Invoice").GetProperty("id").GetString()!;
    }

    private static void AssertComplete(JsonElement detail)
    {
        foreach (var name in Artifacts)
        {
            Assert.True(detail.TryGetProperty(name, out var value), $"missing {name}");
            Assert.NotEqual(JsonValueKind.Null, value.ValueKind);
        }
        var c = detail.GetProperty("classifier");
        foreach (var name in new[] { "keywords", "regexPatterns", "examplePhrases", "threshold", "confidenceRules", "llmEscalation" })
            Assert.NotEqual(JsonValueKind.Null, c.GetProperty(name).ValueKind);
        Assert.Equal(JsonValueKind.Object, detail.GetProperty("documentation").ValueKind);
        Assert.Equal(JsonValueKind.Array, detail.GetProperty("schema").GetProperty("rules").ValueKind);
    }

    private static HttpRequestMessage Put(string url, object body, string version)
    {
        var req = new HttpRequestMessage(HttpMethod.Put, url) { Content = JsonContent.Create(body) };
        req.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        return req;
    }

    [Fact]
    public async Task System_Blank_And_Duplicate_Packages_Return_Every_Artifact_Non_Null()
    {
        var c = _factory.CreateClient();
        var sysId = await SystemIdAsync(c);
        AssertComplete(await JsonAsync(await c.GetAsync($"{Base}/{sysId}")));

        var blank = await c.PostAsJsonAsync(Base, new { packageName = "Contract Blank", documentCategory = "Invoice", businessArea = "Finance" });
        Assert.Equal(HttpStatusCode.Created, blank.StatusCode);
        var blankDetail = await JsonAsync(blank);
        AssertComplete(blankDetail);
        Assert.Equal(0.5, blankDetail.GetProperty("classifier").GetProperty("threshold").GetDouble());

        var dup = await c.PostAsJsonAsync($"{Base}/{sysId}/duplicate", new { schemaName = "Contract Dup" });
        var dupDetail = await JsonAsync(dup);
        AssertComplete(dupDetail);
        var sys = await JsonAsync(await c.GetAsync($"{Base}/{sysId}"));
        foreach (var name in new[] { "classifier", "mappings", "validationRules", "documentation" })
            Assert.Equal(sys.GetProperty(name).GetRawText(), dupDetail.GetProperty(name).GetRawText());
    }

    [Fact]
    public async Task Each_Artifact_Save_Persists_And_Reloads_With_All_Others_Intact()
    {
        var c = _factory.CreateClient();
        var d = await JsonAsync(await c.PostAsJsonAsync($"{Base}/{await SystemIdAsync(c)}/duplicate", new { schemaName = "Contract Save" }));
        var id = d.GetProperty("summary").GetProperty("id").GetString()!;
        var version = d.GetProperty("summary").GetProperty("packageVersion").GetString()!;

        var cls = new
        {
            keywords = new[] { new { term = "contract", weight = 0.9 } },
            regexPatterns = new[] { @"CT-\d+" },
            examplePhrases = new[] { "contract phrase" },
            threshold = 0.6,
            confidenceRules = Array.Empty<object>(),
            llmEscalation = new { enabled = false, threshold = 0.0, provider = (string?)null }
        };
        var res = await c.SendAsync(Put($"{Base}/{id}/classifier", cls, version));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var saved = await JsonAsync(res);
        version = saved.GetProperty("summary").GetProperty("packageVersion").GetString()!;
        Assert.NotEqual("1.0.0", version);

        res = await c.SendAsync(Put($"{Base}/{id}/readme", new { markdown = "## Business Description\n\nContract text\n" }, version));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        version = (await JsonAsync(res)).GetProperty("summary").GetProperty("packageVersion").GetString()!;

        res = await c.SendAsync(Put($"{Base}/{id}/validation", Array.Empty<object>(), version));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var reloaded = await JsonAsync(await c.GetAsync($"{Base}/{id}"));
        AssertComplete(reloaded);
        Assert.Equal("contract", reloaded.GetProperty("classifier").GetProperty("keywords")[0].GetProperty("term").GetString());
        Assert.Equal(@"CT-\d+", reloaded.GetProperty("classifier").GetProperty("regexPatterns")[0].GetString());
        Assert.Contains("Contract text", reloaded.GetProperty("documentation").GetProperty("businessDescription").GetString());
        Assert.True(reloaded.GetProperty("mappings").GetArrayLength() > 0);
        Assert.True(reloaded.GetProperty("tests").GetArrayLength() > 0);
        Assert.Equal(reloaded.GetProperty("mappings").GetRawText(), await (await c.GetAsync($"{Base}/{id}/mapping")).Content.ReadAsStringAsync());
        Assert.Equal(reloaded.GetProperty("tests").GetRawText(), await (await c.GetAsync($"{Base}/{id}/test-assets")).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Export_Carries_Every_Artifact_And_Import_Restores_Them_And_Tolerates_A_Missing_Validation_File()
    {
        var c = _factory.CreateClient();
        var d = await JsonAsync(await c.PostAsJsonAsync($"{Base}/{await SystemIdAsync(c)}/duplicate", new { schemaName = "Contract Export" }));
        var id = d.GetProperty("summary").GetProperty("id").GetString()!;
        var bytes = await c.GetByteArrayAsync($"{Base}/{id}/export/download");
        using var zin = new ZipArchive(new MemoryStream(bytes));
        var names = Names(zin);
        foreach (var required in new[] { "package.json", "schema.json", "classifier.json", "validation.json", "README.md", "test-assets.json" })
            Assert.Contains(required, names);
        Assert.Contains(names, n => n.StartsWith("mappings/"));
        Assert.Contains(names, n => n.StartsWith("tests/"));
        Assert.Equal(HttpStatusCode.OK, (await c.DeleteAsync($"{Base}/{id}")).StatusCode);

        var restored = await ImportAsync(c, bytes, drop: "validation.json");
        Assert.Equal(HttpStatusCode.Created, restored.StatusCode);
        var pkg = (await JsonAsync(restored)).GetProperty("package");
        AssertComplete(pkg);
        Assert.Equal(d.GetProperty("classifier").GetRawText(), pkg.GetProperty("classifier").GetRawText());
        Assert.Equal(d.GetProperty("mappings").GetRawText(), pkg.GetProperty("mappings").GetRawText());
        Assert.Equal(d.GetProperty("tests").GetRawText(), pkg.GetProperty("tests").GetRawText());
        Assert.Equal(d.GetProperty("documentation").GetProperty("businessDescription").GetString(), pkg.GetProperty("documentation").GetProperty("businessDescription").GetString());
    }

    [Theory]
    [InlineData("schema")]
    [InlineData("classifier")]
    [InlineData("mapping")]
    [InlineData("test-assets")]
    [InlineData("validation")]
    public async Task Null_Artifact_Body_Is_Rejected_As_A_Client_Error_And_Changes_Nothing(string route)
    {
        var c = _factory.CreateClient();
        var d = await JsonAsync(await c.PostAsJsonAsync($"{Base}/{await SystemIdAsync(c)}/duplicate", new { schemaName = "Contract Null " + route }));
        var id = d.GetProperty("summary").GetProperty("id").GetString()!;
        var req = new HttpRequestMessage(HttpMethod.Put, $"{Base}/{id}/{route}") { Content = new StringContent("null", Encoding.UTF8, "application/json") };
        req.Headers.TryAddWithoutValidation("If-Match", "\"1.0.0\"");
        var res = await c.SendAsync(req);
        Assert.True((int)res.StatusCode is >= 400 and < 500, res.StatusCode.ToString());
        var after = await JsonAsync(await c.GetAsync($"{Base}/{id}"));
        AssertComplete(after);
        Assert.Equal("1.0.0", after.GetProperty("summary").GetProperty("packageVersion").GetString());
    }

    private static List<string> Names(ZipArchive z) => z.Entries.Select(e => e.FullName).ToList();

    private static async Task<HttpResponseMessage> ImportAsync(HttpClient c, byte[] zipBytes, string? drop)
    {
        using var src = new ZipArchive(new MemoryStream(zipBytes));
        using var ms = new MemoryStream();
        using (var dst = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var e in src.Entries.Where(e => e.FullName != drop))
            {
                using var w = dst.CreateEntry(e.FullName).Open();
                using var r = e.Open();
                r.CopyTo(w);
            }
        var form = new MultipartFormDataContent { { new ByteArrayContent(ms.ToArray()), "file", "package.zip" } };
        return await c.PostAsync($"{Base}/import", form);
    }

    // ---- Field metadata (display names and types) --------------------------------------------------------------

    private static Dictionary<string, JsonElement> FieldsOf(JsonElement detail) =>
        detail.GetProperty("schema").GetProperty("fields").EnumerateArray().ToDictionary(f => f.GetProperty("name").GetString()!);

    [Fact]
    public async Task System_Package_Fields_Carry_Display_Names_And_Inferred_Types_And_Duplicate_Keeps_Them()
    {
        var c = _factory.CreateClient();
        var cat = await JsonAsync(await c.GetAsync(Base));
        var bankId = cat.GetProperty("items").EnumerateArray().First(i => i.GetProperty("source").GetString() == "System" && i.GetProperty("documentType").GetString() == "Bank Statement").GetProperty("id").GetString()!;
        var bank = await JsonAsync(await c.GetAsync($"{Base}/{bankId}"));
        var f = FieldsOf(bank);
        Assert.All(f.Values, x => Assert.False(string.IsNullOrWhiteSpace(x.GetProperty("displayName").GetString())));
        Assert.Equal("Opening Balance", f["OpeningBalance"].GetProperty("displayName").GetString());
        Assert.Equal("number", f["OpeningBalance"].GetProperty("dataType").GetString());
        Assert.Equal("date", f["StatementStartDate"].GetProperty("dataType").GetString());
        // Transaction values live only as columns of the Transactions table (FR-7D.1), not as top-level fields.
        Assert.False(f.ContainsKey("TransactionDate"));
        var columns = f["Transactions"].GetProperty("children").EnumerateArray().ToDictionary(x => x.GetProperty("name").GetString()!);
        Assert.Equal("date", columns["Date"].GetProperty("dataType").GetString());
        Assert.Equal("number", columns["Amount"].GetProperty("dataType").GetString());

        var copy = await JsonAsync(await c.PostAsJsonAsync($"{Base}/{bankId}/duplicate", new { schemaName = "Metadata Copy" }));
        Assert.Equal(bank.GetProperty("schema").GetProperty("fields").GetRawText(), copy.GetProperty("schema").GetProperty("fields").GetRawText());
    }

    [Fact]
    public async Task Saved_Custom_Display_Name_Survives_Reload_Export_And_Import_And_Too_Long_Name_Is_Rejected()
    {
        var c = _factory.CreateClient();
        var d = await JsonAsync(await c.PostAsJsonAsync($"{Base}/{await SystemIdAsync(c)}/duplicate", new { schemaName = "Metadata Custom" }));
        var id = d.GetProperty("summary").GetProperty("id").GetString()!;

        var patch = new HttpRequestMessage(HttpMethod.Patch, $"{Base}/{id}/schema/fields/TotalAmount") { Content = JsonContent.Create(new { displayName = "Grand Total" }) };
        patch.Headers.TryAddWithoutValidation("If-Match", "\"1.0.0\"");
        var saved = await c.SendAsync(patch);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal("Grand Total", FieldsOf(await JsonAsync(saved))["TotalAmount"].GetProperty("displayName").GetString());

        var tooLong = new HttpRequestMessage(HttpMethod.Patch, $"{Base}/{id}/schema/fields/TotalAmount") { Content = JsonContent.Create(new { displayName = new string('x', 101) }) };
        tooLong.Headers.TryAddWithoutValidation("If-Match", "\"1.0.1\"");
        Assert.Equal((HttpStatusCode)422, (await c.SendAsync(tooLong)).StatusCode);

        var bytes = await c.GetByteArrayAsync($"{Base}/{id}/export/download");
        Assert.Equal(HttpStatusCode.OK, (await c.DeleteAsync($"{Base}/{id}")).StatusCode);
        var imported = (await JsonAsync(await ImportAsync(c, bytes, drop: null))).GetProperty("package");
        Assert.Equal("Grand Total", FieldsOf(imported)["TotalAmount"].GetProperty("displayName").GetString());
    }

    [Fact]
    public async Task Import_Of_An_Old_Schema_With_Blank_Labels_And_Types_Fills_Them_And_Keeps_Explicit_Values()
    {
        var c = _factory.CreateClient();
        var d = await JsonAsync(await c.PostAsJsonAsync($"{Base}/{await SystemIdAsync(c)}/duplicate", new { schemaName = "Metadata Legacy" }));
        var id = d.GetProperty("summary").GetProperty("id").GetString()!;
        var bytes = await c.GetByteArrayAsync($"{Base}/{id}/export/download");
        Assert.Equal(HttpStatusCode.OK, (await c.DeleteAsync($"{Base}/{id}")).StatusCode);

        // Rewrite schema.json the way an older package stored it: no displayName, blank or missing dataType, one explicit string.
        using var src = new ZipArchive(new MemoryStream(bytes));
        using var ms = new MemoryStream();
        using (var dst = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var e in src.Entries)
            {
                using var w = dst.CreateEntry(e.FullName).Open();
                if (e.FullName != "schema.json") { using var r = e.Open(); r.CopyTo(w); continue; }
                var legacy = new
                {
                    schemaName = "Metadata Legacy",
                    documentType = "Invoice",
                    fields = new object[]
                    {
                        new { name = "InvoiceDate", displayName = "", dataType = "", required = true, displayOrder = 1 },
                        new { name = "TaxAmount", required = false, displayOrder = 2 },
                        new { name = "VendorName", dataType = "string", displayName = "Supplier", required = true, displayOrder = 3 },
                        new { name = "InvoiceTotal", dataType = "string", required = false, displayOrder = 4 },
                        // referenced by the copied mappings and tests, so they must stay in the schema
                        new { name = "InvoiceNumber", displayName = "", dataType = "", required = true, displayOrder = 5 },
                        new { name = "TotalAmount", required = true, displayOrder = 6 }
                    }
                };
                JsonSerializer.Serialize(w, legacy);
            }
        var form = new MultipartFormDataContent { { new ByteArrayContent(ms.ToArray()), "file", "package.zip" } };
        var res = await c.PostAsync($"{Base}/import", form);
        Assert.True(res.StatusCode == HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        var f = FieldsOf((await JsonAsync(res)).GetProperty("package"));

        Assert.Equal(("Invoice Date", "date"), (f["InvoiceDate"].GetProperty("displayName").GetString(), f["InvoiceDate"].GetProperty("dataType").GetString()));
        Assert.Equal(("Tax Amount", "number"), (f["TaxAmount"].GetProperty("displayName").GetString(), f["TaxAmount"].GetProperty("dataType").GetString()));
        Assert.Equal(("Supplier", "string"), (f["VendorName"].GetProperty("displayName").GetString(), f["VendorName"].GetProperty("dataType").GetString()));
        Assert.Equal("string", f["InvoiceTotal"].GetProperty("dataType").GetString());   // explicit string is not overwritten
        Assert.Equal("number", f["TotalAmount"].GetProperty("dataType").GetString());
    }
}

using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>
/// Save -> load -> export -> delete -> import for the classifier, validation and export mapping the client sends,
/// through the existing APIs. Hybrid classification: classification fields are added next to the legacy keyword and regex signals.
/// </summary>
public sealed class ClientContractRoundTripTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Base = "/api/v1/schema-packages";
    private readonly WebApplicationFactory<Program> _factory;

    public ClientContractRoundTripTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage res) => JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;

    private static HttpRequestMessage Put(string url, object body, string version)
    {
        var req = new HttpRequestMessage(HttpMethod.Put, url) { Content = JsonContent.Create(body) };
        req.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        return req;
    }

    private static string VersionOf(JsonElement detail) => detail.GetProperty("summary").GetProperty("packageVersion").GetString()!;

    private static object Designer() => new
    {
        classifier = new
        {
            minimumMatchScore = 70,
            autoAssignSchema = true,
            classificationFields = new[] { new { fieldName = "InvoiceNumber", enabled = true, weight = "High" }, new { fieldName = "VendorName", enabled = false, weight = "Low" } }
        },
        exportMapping = new
        {
            destinationType = "CustomApi",
            apiConfiguration = new { endpointUrl = "https://example.com/api/invoices", httpMethod = "PUT" },
            mappings = new[]
            {
                new { schemaFieldName = "InvoiceNumber", apiFieldName = "invoice_no", transform = "Uppercase", required = true, defaultValue = "" },
                new { schemaFieldName = "InvoiceDate", apiFieldName = "invoice_date", transform = "DateISO", required = false, defaultValue = "1970-01-01" }
            }
        }
    };

    private static object Validation() => new
    {
        rules = new[]
        {
            new { fieldName = "InvoiceNumber", required = true, validationType = "Regex", rule = "^INV-[0-9]+$", minimumConfidence = (int?)90 },
            new { fieldName = "InvoiceDate", required = false, validationType = "Date", rule = "", minimumConfidence = (int?)null }
        },
        reviewSettings = new { requireManualReview = true, highlightFailedFields = true, blockExportOnValidationFailure = true }
    };

    private static async Task AssertContractAsync(HttpClient c, string id)
    {
        var designer = await JsonAsync(await c.GetAsync($"{Base}/{id}/designer"));

        var classifier = designer.GetProperty("classifier");
        Assert.Equal(70, classifier.GetProperty("minimumMatchScore").GetInt32());
        Assert.True(classifier.GetProperty("autoAssignSchema").GetBoolean());
        var fields = classifier.GetProperty("classificationFields").EnumerateArray().ToList();
        Assert.Equal(["InvoiceNumber", "VendorName"], fields.Select(f => f.GetProperty("fieldName").GetString()));
        Assert.Equal(["High", "Low"], fields.Select(f => f.GetProperty("weight").GetString()));
        Assert.Equal([true, false], fields.Select(f => f.GetProperty("enabled").GetBoolean()));

        var export = designer.GetProperty("exportMapping");
        Assert.Equal("CustomApi", export.GetProperty("destinationType").GetString());
        Assert.Equal("https://example.com/api/invoices", export.GetProperty("apiConfiguration").GetProperty("endpointUrl").GetString());
        Assert.Equal("PUT", export.GetProperty("apiConfiguration").GetProperty("httpMethod").GetString());
        var maps = export.GetProperty("mappings").EnumerateArray().ToList();
        Assert.Equal(["invoice_no", "invoice_date"], maps.Select(m => m.GetProperty("apiFieldName").GetString()));
        Assert.Equal(["Uppercase", "DateISO"], maps.Select(m => m.GetProperty("transform").GetString()));
        Assert.Equal([true, false], maps.Select(m => m.GetProperty("required").GetBoolean()));
        Assert.Equal("1970-01-01", maps[1].GetProperty("defaultValue").GetString());

        var client = await JsonAsync(await c.GetAsync($"{Base}/{id}/validation/client"));
        var rules = client.GetProperty("rules").EnumerateArray().ToList();
        Assert.Equal(["InvoiceNumber", "InvoiceDate"], rules.Select(r => r.GetProperty("fieldName").GetString()).OrderByDescending(x => x == "InvoiceNumber"));
        var inv = rules.Single(r => r.GetProperty("fieldName").GetString() == "InvoiceNumber");
        Assert.Equal(("Regex", "^INV-[0-9]+$", true, 90), (inv.GetProperty("validationType").GetString(), inv.GetProperty("rule").GetString(), inv.GetProperty("required").GetBoolean(), inv.GetProperty("minimumConfidence").GetInt32()));
        Assert.Equal("Date", rules.Single(r => r.GetProperty("fieldName").GetString() == "InvoiceDate").GetProperty("validationType").GetString());
        var review = client.GetProperty("reviewSettings");
        Assert.True(review.GetProperty("requireManualReview").GetBoolean());
        Assert.True(review.GetProperty("highlightFailedFields").GetBoolean());
        Assert.True(review.GetProperty("blockExportOnValidationFailure").GetBoolean());
    }

    [Fact]
    public async Task Classifier_validation_and_export_mapping_survive_save_load_export_and_import()
    {
        var c = _factory.CreateClient();
        var catalog = await JsonAsync(await c.GetAsync(Base));
        var invoice = catalog.GetProperty("items").EnumerateArray()
            .First(i => i.GetProperty("source").GetString() == "System" && i.GetProperty("documentType").GetString() == "Invoice").GetProperty("id").GetString()!;
        var created = await JsonAsync(await c.PostAsJsonAsync($"{Base}/{invoice}/duplicate", new { schemaName = "Client Contract Roundtrip" }));
        var id = created.GetProperty("summary").GetProperty("id").GetString()!;

        // Legacy classifier signals present before the client saves its settings: hybrid classification must keep them.
        var before = (await JsonAsync(await c.GetAsync($"{Base}/{id}/classifier")));
        var legacyKeywords = before.GetProperty("keywords").GetRawText();
        var legacyRegex = before.GetProperty("regexPatterns").GetRawText();

        var saved = await c.SendAsync(Put($"{Base}/{id}/designer", Designer(), VersionOf(created)));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        saved = await c.SendAsync(Put($"{Base}/{id}/validation/client", Validation(), VersionOf(await JsonAsync(saved))));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        // Load
        await AssertContractAsync(c, id);
        var after = await JsonAsync(await c.GetAsync($"{Base}/{id}/classifier"));
        Assert.Equal(legacyKeywords, after.GetProperty("keywords").GetRawText());
        Assert.Equal(legacyRegex, after.GetProperty("regexPatterns").GetRawText());

        // Export -> delete -> import
        var bytes = await c.GetByteArrayAsync($"{Base}/{id}/export/download");
        using (var zip = new ZipArchive(new MemoryStream(bytes)))
        {
            Assert.Contains(zip.Entries, e => e.FullName == "classifier.json");
            Assert.Contains(zip.Entries, e => e.FullName == "validation.json");
        }

        Assert.Equal(HttpStatusCode.OK, (await c.DeleteAsync($"{Base}/{id}")).StatusCode);
        var form = new MultipartFormDataContent { { new ByteArrayContent(bytes), "file", "package.zip" } };
        var imported = await c.PostAsync($"{Base}/import", form);
        Assert.Equal(HttpStatusCode.Created, imported.StatusCode);

        var importedId = (await JsonAsync(imported)).GetProperty("package").GetProperty("summary").GetProperty("id").GetString()!;
        await AssertContractAsync(c, importedId);
        var reimported = await JsonAsync(await c.GetAsync($"{Base}/{importedId}/classifier"));
        Assert.Equal(legacyKeywords, reimported.GetProperty("keywords").GetRawText());
        Assert.Equal(legacyRegex, reimported.GetProperty("regexPatterns").GetRawText());
    }

    [Fact]
    public async Task Classifier_field_that_is_not_in_the_schema_is_rejected_with_422()
    {
        var c = _factory.CreateClient();
        var catalog = await JsonAsync(await c.GetAsync(Base));
        var invoice = catalog.GetProperty("items").EnumerateArray()
            .First(i => i.GetProperty("source").GetString() == "System" && i.GetProperty("documentType").GetString() == "Invoice").GetProperty("id").GetString()!;
        var created = await JsonAsync(await c.PostAsJsonAsync($"{Base}/{invoice}/duplicate", new { schemaName = "Client Contract Bad Field" }));
        var id = created.GetProperty("summary").GetProperty("id").GetString()!;

        var res = await c.SendAsync(Put($"{Base}/{id}/designer", new
        {
            classifier = new { minimumMatchScore = 70, autoAssignSchema = true, classificationFields = new[] { new { fieldName = "NotAField", enabled = true, weight = "High" } } }
        }, VersionOf(created)));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Contains("NotAField", await res.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public async Task Minimum_match_score_outside_0_to_100_is_rejected(int score)
    {
        var c = _factory.CreateClient();
        var catalog = await JsonAsync(await c.GetAsync(Base));
        var invoice = catalog.GetProperty("items").EnumerateArray()
            .First(i => i.GetProperty("source").GetString() == "System" && i.GetProperty("documentType").GetString() == "Invoice").GetProperty("id").GetString()!;
        var created = await JsonAsync(await c.PostAsJsonAsync($"{Base}/{invoice}/duplicate", new { schemaName = "Client Contract Score " + score }));
        var id = created.GetProperty("summary").GetProperty("id").GetString()!;

        var res = await c.SendAsync(Put($"{Base}/{id}/designer", new { classifier = new { minimumMatchScore = score, autoAssignSchema = true, classificationFields = Array.Empty<object>() } }, VersionOf(created)));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
    }
}

using System.Data.Common;
using System.Text.Json;
using BoldIdp.Application.Contracts.Integrations;
using BoldIdp.Hosting;
using Microsoft.Data.SqlClient;
using Npgsql;
using Xunit;
using static BoldIdp.HostingTests.Steps;

namespace BoldIdp.HostingTests;

/// <summary>What only a real database can show (SV-HOSTING AC-1, AC-14). Skipped when none is given.</summary>
public sealed class RealDatabaseTests
{
    [DatabaseFact]
    public async Task Everything_is_still_there_after_the_app_restarts()
    {
        BoldIdpOptions? used = null;
        await using var first = await TestApp.StartAsync(change: o => used = o);
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());
        var documentId = await UploadAsync(first, admin);
        await ApproveAsync(first, admin, await ReviewOfAsync(first, admin, documentId));
        var destination = await first.Idp.Destinations.CreateAsync(admin, NewDestination("Accounting"));
        var data = (await first.Idp.Documents.ExportDataAsync(admin, documentId, "json")).Content;
        var status = (await first.Idp.Documents.GetStatusAsync(admin, documentId)).DocumentStatus;
        await first.Host.StopAsync();

        await using var second = await TestApp.StartAsync(change: o =>
        {
            o.DatabaseProvider = used!.DatabaseProvider;
            o.ConnectionString = used.ConnectionString;
            o.StorageRootPath = used.StorageRootPath;
            o.SecretEncryptionKey = used.SecretEncryptionKey;
        });

        Assert.Equal(status, (await second.Idp.Documents.GetStatusAsync(admin, documentId)).DocumentStatus);
        Assert.Equal(data, (await second.Idp.Documents.ExportDataAsync(admin, documentId, "json")).Content);
        Assert.Equal(destination.Id, Assert.Single(await second.Idp.Destinations.ListAsync(admin)).Id);
    }

    [DatabaseFact]
    public async Task An_approved_invoice_arrives_in_a_table_of_the_destination_database()
    {
        BoldIdpOptions? used = null;
        await using var app = await TestApp.StartAsync(change: o => used = o);
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());
        // Bold IDP's own test database is also the destination: it exists already and is deleted afterwards.
        await using DbConnection database = TestDatabase.Provider == "PostgreSql"
            ? new NpgsqlConnection(used!.ConnectionString) : new SqlConnection(used!.ConnectionString);
        var documentId = await UploadAsync(app, admin);
        await app.Idp.Destinations.CreateAsync(admin, NewDestination("Warehouse", Configuration(used.ConnectionString!)) with { DestinationType = "SqlDatabase", AuthMethod = "EnvironmentVariable" });

        await ApproveAsync(app, admin, await ReviewOfAsync(app, admin, documentId));

        string last = "no export";
        try
        {
            await WaitForAsync(async () =>
            {
                var export = (await app.Idp.Exports.ListAsync(admin)).Items.SingleOrDefault();
                if (export is not null) last = JsonSerializer.Serialize(export);
                return last.Contains("\"Exported\"", StringComparison.Ordinal) ? last : null;
            });
        }
        catch (TimeoutException)
        {
            Assert.Fail($"Not delivered: {last}");
        }

        await database.OpenAsync();
        await using var command = database.CreateCommand();
        command.CommandText = TestDatabase.Provider == "PostgreSql" ? "SELECT * FROM public.\"IdpInvoices\"" : "SELECT * FROM dbo.IdpInvoices";
        await using var row = await command.ExecuteReaderAsync();
        Assert.True(await row.ReadAsync());
        var values = Enumerable.Range(0, row.FieldCount).Select(i => Convert.ToString(row.GetValue(i), System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Assert.Contains("INV-2041", values);
        Assert.False(await row.ReadAsync());

        // What a person sees when setting up the destination.
        var request = new AdHocDestinationRequest { DestinationType = "SqlDatabase", ConfigurationJson = Configuration(used.ConnectionString!), SchemaName = "Invoice Processing" };
        Assert.Equal("Success", (await app.Idp.Destinations.TestUnsavedAsync(admin, request)).Result);
        Assert.Equal("Success", (await app.Idp.Destinations.SendSampleAsync(admin, request)).Result);
        Assert.Contains(await app.Idp.Destinations.ListTablesAsync(admin, request), x => x is { Name: "IdpInvoices", Managed: true });
        Assert.Equal(row.FieldCount, (await app.Idp.Destinations.DiscoverColumnsAsync(admin, request)).Count);
        Assert.True((await app.Idp.Destinations.InspectTablesAsync(admin, request)).Main is { Exists: true, Managed: true });
    }

    private static string Configuration(string connectionString)
    {
        if (TestDatabase.Provider == "PostgreSql")
        {
            var pg = new NpgsqlConnectionStringBuilder(connectionString);
            return JsonSerializer.Serialize(new { dbType = "PostgreSQL", authMode = "sql", server = $"{pg.Host}:{pg.Port}", database = pg.Database, user = pg.Username, secret = pg.Password, schema = "public", table = "IdpInvoices" });
        }

        var sql = new SqlConnectionStringBuilder(connectionString);
        return JsonSerializer.Serialize(new { dbType = "SQL Server", authMode = "windows", trustServerCertificate = "true", server = sql.DataSource, database = sql.InitialCatalog, user = "", secret = "", schema = "dbo", table = "IdpInvoices" });
    }
}

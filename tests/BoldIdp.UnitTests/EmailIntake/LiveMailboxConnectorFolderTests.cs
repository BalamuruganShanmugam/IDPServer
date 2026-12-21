using System.Net;
using System.Text;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Domain.EmailIntake;
using BoldIdp.Infrastructure.EmailIntake;
using Xunit;

namespace BoldIdp.UnitTests.EmailIntake;

public sealed class LiveMailboxConnectorFolderTests
{
    private static readonly MailboxCredential Credential = new("user@contoso.com", "token");

    [Fact]
    public async Task Graph_lists_folders_from_every_page()
    {
        var handler = new FakeHandler((method, url, _) =>
        {
            if (url.Contains("page=2")) return Json("""{"value":[{"id":"3","displayName":"Archive","childFolderCount":0}]}""");
            if (url.Contains("/childFolders")) return Json("""{"value":[]}""");
            return Json("""{"value":[{"id":"1","displayName":"Inbox","childFolderCount":1},{"id":"2","displayName":"Invoices","childFolderCount":0}],"@odata.nextLink":"https://graph.microsoft.com/v1.0/users/m/mailFolders?page=2"}""");
        });
        var folders = await new GraphMailboxConnector(new Factory(handler)).ListFoldersAsync(Credential, "m");

        Assert.Equal(new[] { "Inbox", "Archive", "Invoices" }, folders);
    }

    [Fact]
    public async Task Graph_creates_a_missing_folder_before_moving()
    {
        var handler = new FakeHandler((method, url, _) =>
        {
            if (method == HttpMethod.Post && url.EndsWith("/mailFolders")) return Json("""{"id":"new1"}""");
            if (method == HttpMethod.Post) return Json("{}");
            return Json("""{"value":[{"id":"1","displayName":"Inbox","childFolderCount":0}]}""");
        });

        await new GraphMailboxConnector(new Factory(handler)).ApplyAfterImportAsync(Credential, "m", "Inbox", "msg1", AfterImportAction.Move, "Processed");

        Assert.Contains(handler.Calls, c => c.Method == HttpMethod.Post && c.Url.EndsWith("/mailFolders") && c.Body.Contains("Processed"));
        Assert.Contains(handler.Calls, c => c.Url.EndsWith("/messages/msg1/move") && c.Body.Contains("new1"));
    }

    [Fact]
    public async Task Gmail_creates_a_missing_label_before_moving()
    {
        var created = false;
        var handler = new FakeHandler((method, url, _) =>
        {
            if (method == HttpMethod.Post && url.EndsWith("/labels")) { created = true; return Json("""{"id":"Label_9"}"""); }
            if (method == HttpMethod.Post) return Json("{}");
            return Json(created
                ? """{"labels":[{"id":"Label_9","name":"Failed","type":"user"}]}"""
                : """{"labels":[{"id":"INBOX","name":"INBOX","type":"system"}]}""");
        });

        await new GmailMailboxConnector(new Factory(handler)).MoveAsync(Credential, "m", "Inbox", "msg1", "Failed");

        Assert.Contains(handler.Calls, c => c.Method == HttpMethod.Post && c.Url.EndsWith("/labels"));
        Assert.Contains(handler.Calls, c => c.Url.EndsWith("/modify") && c.Body.Contains("Label_9"));
    }

    [Fact]
    public async Task Gmail_lists_inbox_and_user_labels()
    {
        var handler = new FakeHandler((_, _, _) => Json("""{"labels":[{"id":"INBOX","name":"INBOX","type":"system"},{"id":"Label_1","name":"Invoices","type":"user"},{"id":"SENT","name":"SENT","type":"system"},{"id":"UNREAD","name":"UNREAD","type":"system"}]}"""));

        var folders = await new GmailMailboxConnector(new Factory(handler)).ListFoldersAsync(Credential, "m");

        Assert.Equal("Inbox", folders[0]);
        Assert.Contains("Invoices", folders);
        Assert.Contains("SENT", folders);
        Assert.DoesNotContain("UNREAD", folders);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class FakeHandler(Func<HttpMethod, string, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, string Body)> Calls { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            var url = request.RequestUri!.ToString();
            Calls.Add((request.Method, url, body));
            return respond(request.Method, url, body);
        }
    }
}

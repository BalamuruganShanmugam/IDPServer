using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using BoldIdp.Domain;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>The uploader of a document is the signed-in user, whatever the request says.</summary>
public sealed class UploadUserApiTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    [Theory]
    [InlineData(null)]
    [InlineData("4d2c9b6a-7c40-4e6f-98c2-1fd3f8fba102")]
    [InlineData("not-a-user-id")]
    public async Task An_Upload_Records_The_Signed_In_User_And_Ignores_A_User_Id_In_The_Form(string? sentUserId)
    {
        const string signedIn = "aaaaaaaa-1111-2222-3333-bbbbbbbbbbbb";
        using var content = new MultipartFormDataContent();
        var file = new StreamContent(new MemoryStream("Invoice Number: INV-9"u8.ToArray()));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        content.Add(file, "Document", $"upload-user-{Guid.NewGuid():N}.pdf");
        content.Add(new StringContent("bold-idp-web"), "SourceSystem");
        if (sentUserId is not null) content.Add(new StringContent(sentUserId), "UserId");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/documents/upload") { Content = content };
        request.Headers.Add("X-User-Id", signedIn);

        var response = await factory.CreateClient().SendAsync(request);

        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        var id = JsonDocument.Parse(body).RootElement.GetProperty("documentId").GetGuid();
        var stored = await factory.Services.GetRequiredService<IDocumentRepository>().GetByIdAsync(id);
        Assert.Equal(signedIn, stored!.CreatedBy);
        Assert.Equal(signedIn, stored.AuditTrail.First(a => a.Action == HistoryEventTypes.DocumentUploaded).Actor);
    }
}

using System.Text.Json;
using BoldIdp.Application.Integrations;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class SavedSecretsTests
{
    [Theory]
    [InlineData("""{"clientSecret":"X1"}""", "clientSecret")]
    [InlineData("""{"api_key":"X1"}""", "api_key")]
    [InlineData("""{"connectionString":"Server=s;Password=X1"}""", "connectionString")]
    [InlineData("""{"password":12345}""", "password")]
    [InlineData("""{"serviceAccount":"-----BEGIN """ + """PRIVATE KEY-----X1"}""", "serviceAccount")]
    [InlineData("""{"accounts":[{"token":"X1"}]}""", "accounts.0.token")]
    [InlineData("""{"headers":{"X-Any":"X1"}}""", "headers.X-Any")]
    public void Hides_Every_Kind_Of_Secret_And_Restores_It_When_Blank(string stored, string path)
    {
        var (hidden, saved) = SavedSecrets.Hide(stored);
        Assert.Equal(path, Assert.Single(saved));
        Assert.DoesNotContain("X1", hidden);
        Assert.DoesNotContain("12345", hidden);
        Assert.Equal(Normal(stored), Normal(SavedSecrets.Keep(hidden, stored).ConfigurationJson));
    }

    [Theory]
    [InlineData("""{"tokenUrl":"https://a","clientId":"c","secretVariableName":"MAIL_SECRET","accessKeyId":"A"}""")]
    [InlineData("""{"secret":"env:ERP_KEY"}""")]
    [InlineData("""{"columnMap":{"Token":"TokenColumn"},"schemaMappings":"{\"Invoice\":{\"password\":\"p\"}}"}""")]
    [InlineData("""{"secret":"","passphrase":""}""")]
    public void Leaves_Names_References_And_Mappings_Alone(string stored)
    {
        var (shown, saved) = SavedSecrets.Hide(stored);
        Assert.Empty(saved);
        Assert.Equal(stored, shown);
    }

    [Theory]
    [InlineData("not json: password=X1")]
    [InlineData("\"X1\"")]
    [InlineData("")]
    public void Unreadable_Configuration_Is_Not_Returned(string stored) => Assert.Equal("{}", SavedSecrets.Hide(stored).ConfigurationJson);

    [Fact]
    public void A_Missing_Secret_Is_Kept_But_A_Removed_Header_Stays_Removed()
    {
        const string stored = """{"url":"a","retries":"1","secret":"X1","headers":"{\"A\":\"1\",\"B\":\"2\"}"}""";
        var kept = JsonDocument.Parse(SavedSecrets.Keep("""{"url":"a","retries":"2","headers":"{\"A\":\"\"}"}""", stored).ConfigurationJson).RootElement;
        Assert.Equal("X1", kept.GetProperty("secret").GetString());
        Assert.Equal("""{"A":"1"}""", kept.GetProperty("headers").GetString());
    }

    [Theory]
    [InlineData("""{"secret":"new"}""")]
    [InlineData("""{"secret":"env:NEW"}""")]
    public void An_Entered_Secret_Wins(string incoming) => Assert.Equal(incoming, SavedSecrets.Keep(incoming, """{"secret":"old","passphrase":"p"}""").ConfigurationJson);

    [Fact]
    public void Both_Ssh_Key_Methods_Share_The_Saved_Key() =>
        Assert.Contains("K1", SavedSecrets.Keep("""{"authType":"SSH Key + Passphrase","secret":"","passphrase":"p"}""", """{"authType":"SSH Key","secret":"K1"}""").ConfigurationJson);

    [Theory]
    [InlineData("""{"host":"a","secret":"X1"}""", """{"host":"a","port":"22","secret":""}""", false)] // the default port written out
    [InlineData("""{"host":"a","secret":"X1"}""", """{"host":"a","port":"23","secret":""}""", true)]
    [InlineData("""{"host":"a","secret":"X1"}""", """{"host":"a","HOST":"b","secret":""}""", true)]
    [InlineData("""{"url":"https://a","headers":{"K":"X1"}}""", """{"url":"https://b","headers":{"K":""}}""", true)]
    [InlineData("""{"url":"https://a/?sig=X1"}""", """{"url":"https://b/?sig=***"}""", true)]
    [InlineData("""{"auth":{"tokenUrl":"https://a","clientSecret":"X1"}}""", """{"auth":{"tokenUrl":"https://b","clientSecret":""}}""", true)]
    [InlineData("""{"server":"a","authMode":"windows","secret":"X1"}""", """{"server":"b","authMode":"windows","secret":""}""", false)] // no secret is used: dropped
    [InlineData("""{"host":"a","secret":""}""", """{"host":"b","secret":""}""", false)]
    public void A_Changed_Address_Needs_The_Secret_Again(string stored, string incoming, bool asks)
    {
        var (kept, error) = SavedSecrets.Keep(incoming, stored);
        Assert.Equal(asks ? SavedSecrets.EnterAgain : null, error);
        if (!incoming.Contains("port\":\"22")) Assert.DoesNotContain("X1", kept);
        else Assert.Contains("X1", kept);
    }

    [Theory]
    [InlineData("""{"host":"a","secret":"env:K"}""", """{"host":"b","secret":"env:K"}""", true)]
    [InlineData("""{"host":"a","secret":"env:K"}""", """{"host":"b","authType":"Password","password":"ENV:K"}""", true)] // moved to another setting
    [InlineData("""{"host":"a","secret":"env:K"}""", """{"host":"b","secret":"env:OTHER"}""", false)]
    [InlineData("""{"host":"a","secret":"env:K"}""", """{"host":"b","secret":""}""", false)] // nothing to send
    [InlineData("""{"host":"a","secret":"env:K","format":"JSON"}""", """{"host":"a","secret":"env:K","format":"XML"}""", false)]
    [InlineData("""{"server":"a","secret":"env:K"}""", """{"server":"b","authMode":"windows","secret":"env:K"}""", false)] // no secret is used
    public void A_Saved_Reference_At_A_Changed_Address_Must_Be_Chosen_Again(string stored, string incoming, bool asks)
    {
        Assert.Equal(asks ? SavedSecrets.EnterAgain : null, SavedSecrets.Keep(incoming, stored).Error);
        Assert.Null(SavedSecrets.Keep(incoming, stored, enteredAgain: true).Error);
    }

    private static string Normal(string json) => System.Text.Json.Nodes.JsonNode.Parse(json)!.ToJsonString();
}

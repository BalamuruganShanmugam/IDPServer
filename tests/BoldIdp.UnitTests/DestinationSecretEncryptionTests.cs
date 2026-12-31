using BoldIdp.Application.Integrations;
using BoldIdp.Infrastructure.Integrations;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>Secrets of a destination are encrypted before they are written to the database; everything else stays readable.</summary>
public sealed class DestinationSecretEncryptionTests
{
    private static readonly AesGcmSecretProtector Protector = new(new byte[32]);

    private static string Encrypt(string json) => SavedSecrets.Encrypt(json, Protector.Protect);

    private static string Decrypt(string json) => SavedSecrets.Decrypt(json, Protector.Unprotect);

    [Theory]
    [InlineData("""{"server":"db","user":"sa","secret":"TOP"}""")]
    [InlineData("""{"host":"h","secret":"-----BEGIN PRIVATE KEY-----TOP","passphrase":"TOP"}""")]
    [InlineData("""{"url":"https://user:TOP@erp.company.com/in"}""")]
    [InlineData("""{"url":"https://erp.company.com/in?sig=TOP"}""")]
    [InlineData("""{"headers":{"X-Any":"TOP","X-Env":"env:NAME"}}""")]
    [InlineData("""{"headers":"{\u0022X-Any\u0022:\u0022TOP\u0022}"}""")]
    [InlineData("""{"basicUser":"u","basicPass":"TOP","nested":[{"clientSecret":"TOP"}]}""")]
    [InlineData("""{"secret":"TOP" this is not json""")]
    public void Every_secret_is_encrypted_and_comes_back_unchanged(string json)
    {
        var stored = Encrypt(json);

        Assert.DoesNotContain("TOP", stored);
        Assert.Equal(json, Decrypt(stored));
        Assert.Equal(stored, Encrypt(stored));
    }

    [Theory]
    [InlineData("""{ "host": "h", "secret": "env:SFTP_PASSWORD" }""")]
    [InlineData("""{"columnMap":{"password":"column_1"}}""")]
    [InlineData("""{"secret":"","items":["enc:v1:text"]}""")]
    [InlineData("")]
    public void Without_a_typed_secret_nothing_changes(string json)
    {
        Assert.Equal(json, Encrypt(json));
        Assert.Equal(json, Decrypt(json));
    }

    [Fact]
    public void A_numeric_password_stays_a_number() => Assert.Equal("""{"password":1234}""", Decrypt(Encrypt("""{"password":1234}""")));

    [Fact]
    public async Task With_another_key_the_secret_is_kept_and_never_used()
    {
        var stored = Encrypt("""{"host":"h","secret":"TOP"}""");
        var other = new AesGcmSecretProtector(Enumerable.Repeat((byte)7, 32).ToArray());

        var read = SavedSecrets.Decrypt(stored, other.Unprotect);
        Assert.Equal(stored, read);
        Assert.Equal(stored, SavedSecrets.Encrypt(read, other.Protect));
        Assert.Contains("TOP", Decrypt(read));

        var secret = System.Text.Json.Nodes.JsonNode.Parse(read)!["secret"]!.GetValue<string>();
        var resolver = new SecretResolver(new BoldIdp.Infrastructure.Repositories.InMemoryEnvironmentVariableRepository(), other);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => resolver.ResolveSecretAsync(Guid.NewGuid(), secret));
        Assert.Equal(SavedSecrets.Unreadable, error.Message);
    }
}

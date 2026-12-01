using BoldIdp.Application.Identity;
using BoldIdp.Domain.Identity;
using BoldIdp.Infrastructure.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using static BoldIdp.UnitTests.Identity.IdentityTestSupport;

namespace BoldIdp.UnitTests.Identity;

public sealed class IdentityInfrastructureTests
{
    private static Pbkdf2PasswordHasher Hasher() => new(Options.Create(new IdentitySettings { PasswordIterations = 1_000 }));

    [Fact]
    public void Password_Hash_Verifies_The_Same_Password_Only()
    {
        var hasher = Hasher();
        var hash = hasher.Hash("abc12345");
        Assert.True(hasher.Verify("abc12345", hash));
        Assert.False(hasher.Verify("abc12346", hash));
    }

    [Fact]
    public void Password_Hash_Uses_Prefix_Iterations_And_Random_Salt()
    {
        var hasher = Hasher();
        var first = hasher.Hash("abc12345");
        Assert.StartsWith("pbkdf2-sha256.1000.", first);
        Assert.NotEqual(first, hasher.Hash("abc12345"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("x")]
    [InlineData("pbkdf2-sha256.abc.x.y")]
    [InlineData("pbkdf2-sha256.1000.!!!.###")]
    public void Password_Verify_Returns_False_For_Malformed_Hash(string hash) =>
        Assert.False(Hasher().Verify("abc12345", hash));

    [Fact]
    public void Token_Is_43_Base64Url_Characters()
    {
        var token = new SecureTokenService().Create().Token;
        Assert.Equal(43, token.Length);
        Assert.DoesNotContain("+", token);
        Assert.DoesNotContain("/", token);
        Assert.DoesNotContain("=", token);
    }

    [Fact]
    public void Token_Hash_Is_Lowercase_Sha256_Hex()
    {
        var tokens = new SecureTokenService();
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", tokens.Hash("abc"));
        var created = tokens.Create();
        Assert.Equal(tokens.Hash(created.Token), created.Hash);
    }

    [Fact]
    public async Task User_Repository_Finds_By_Id_Email_And_Token()
    {
        var repository = new InMemoryTenantUserRepository();
        var user = Invited();
        await repository.SaveAsync(user);

        Assert.Same(user, await repository.GetAsync(Tenant, user.Id));
        Assert.Same(user, await repository.FindByEmailAsync(Tenant, "marco@contoso.example"));
        Assert.Same(user, await repository.FindByInvitationTokenHashAsync("hash-1"));
    }

    [Fact]
    public async Task User_Repository_Hides_Deleted_Users()
    {
        var repository = new InMemoryTenantUserRepository();
        var user = Invited();
        user.MarkDeleted(Now);
        await repository.SaveAsync(user);

        Assert.Null(await repository.GetAsync(Tenant, user.Id));
        Assert.Null(await repository.FindByEmailAsync(Tenant, "marco@contoso.example"));
        Assert.Null(await repository.FindByInvitationTokenHashAsync("hash-1"));
        Assert.Empty(await repository.ListAsync(Tenant));
    }

    [Fact]
    public async Task User_Repository_Isolates_Tenants()
    {
        var repository = new InMemoryTenantUserRepository();
        var user = Invited();
        await repository.SaveAsync(user);
        Assert.Null(await repository.GetAsync(Guid.NewGuid(), user.Id));
    }

    [Fact]
    public async Task Session_Store_Revokes_One_And_All()
    {
        var store = new InMemoryAuthSessionStore();
        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();
        var a1 = new AuthSession(Guid.NewGuid(), Tenant, userA, "a1", Now, Now.AddHours(8), false);
        var a2 = new AuthSession(Guid.NewGuid(), Tenant, userA, "a2", Now, Now.AddHours(8), false);
        var b1 = new AuthSession(Guid.NewGuid(), Tenant, userB, "b1", Now, Now.AddHours(8), false);
        await store.SaveAsync(a1);
        await store.SaveAsync(a2);
        await store.SaveAsync(b1);

        await store.RevokeAsync(a1.Id);
        Assert.True((await store.FindByTokenHashAsync("a1"))!.Revoked);
        Assert.False((await store.FindByTokenHashAsync("a2"))!.Revoked);

        await store.RevokeAllForUserAsync(userA);
        Assert.True((await store.FindByTokenHashAsync("a2"))!.Revoked);
        Assert.False((await store.FindByTokenHashAsync("b1"))!.Revoked);
    }

    [Fact]
    public async Task Mutation_Gate_Serializes_Callers()
    {
        var gate = new UserMutationGate();
        var first = await gate.EnterAsync();
        var second = gate.EnterAsync();
        await Task.Delay(50);
        Assert.False(second.IsCompleted);

        first.Dispose();
        var completed = await Task.WhenAny(second, Task.Delay(1000));
        Assert.Same(second, completed);
        (await second).Dispose();
    }

    [Fact]
    public async Task Logging_Sender_Stores_Email_In_Outbox()
    {
        var outbox = new InMemoryInvitationOutbox();
        var sender = new LoggingInvitationEmailSender(outbox, NullLogger<LoggingInvitationEmailSender>.Instance);
        var email = InvitationEmailComposer.Compose("marco@contoso.example", "Marco", "Asha", "https://idp.example/accept-invitation?token=t", Now.AddDays(14));
        await sender.SendAsync(email);
        Assert.Same(email, outbox.LatestFor("MARCO@contoso.example"));
    }

    [Theory]
    [InlineData("", "http://localhost:5173")]
    [InlineData("https://idp.example/ ", "https://idp.example")]
    [InlineData("https://idp.example/", "https://idp.example")]
    public void Invitation_Base_Url_Defaults_And_Trims(string configured, string expected) =>
        Assert.Equal(expected, new IdentitySettings { InvitationBaseUrl = configured }.EffectiveInvitationBaseUrl);
}

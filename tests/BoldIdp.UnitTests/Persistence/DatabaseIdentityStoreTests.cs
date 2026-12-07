using BoldIdp.Application;
using BoldIdp.Application.Identity;
using BoldIdp.Domain.Identity;
using BoldIdp.Infrastructure;
using BoldIdp.Infrastructure.Identity;
using BoldIdp.Infrastructure.Persistence;
using BoldIdp.Infrastructure.Repositories.Database;
using BoldIdp.UnitTests.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests.Persistence;

/// <summary>Which identity stores are registered for each database provider. No database needed.</summary>
public sealed class IdentityStoreRegistrationTests
{
    [Theory]
    [InlineData("PostgreSql", "Host=localhost;Database=x", typeof(DatabaseTenantUserRepository), typeof(DatabaseAuthSessionStore), typeof(DatabaseAdminAuditEventRepository))]
    [InlineData("SqlServer", "Server=localhost;Database=x", typeof(DatabaseTenantUserRepository), typeof(DatabaseAuthSessionStore), typeof(DatabaseAdminAuditEventRepository))]
    [InlineData("InMemory", "", typeof(InMemoryTenantUserRepository), typeof(InMemoryAuthSessionStore), typeof(InMemoryAdminAuditEventRepository))]
    public void Identity_Stores_Follow_The_Database_Provider(string provider, string connection, Type users, Type sessions, Type audit)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:Provider"] = provider,
            ["Database:ConnectionString"] = connection
        }).Build();
        var services = new ServiceCollection();
        services.AddInfrastructure(configuration);

        Assert.Equal(users, services.Last(d => d.ServiceType == typeof(ITenantUserRepository)).ImplementationType);
        Assert.Equal(sessions, services.Last(d => d.ServiceType == typeof(IAuthSessionStore)).ImplementationType);
        Assert.Equal(audit, services.Last(d => d.ServiceType == typeof(IAdminAuditEventRepository)).ImplementationType);
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public void Identity_Tables_Have_Real_Columns_And_The_Expected_Indexes(string provider)
    {
        using BoldIdpDbContext context = provider == "PostgreSql"
            ? new PostgreSqlBoldIdpDbContextDesignTimeFactory().CreateDbContext([])
            : new SqlServerBoldIdpDbContextDesignTimeFactory().CreateDbContext([]);

        var user = context.Model.FindEntityType(typeof(TenantUser))!;
        Assert.Equal("bold_users", user.GetTableName());
        Assert.Equal("normalized_email", user.FindProperty(nameof(TenantUser.NormalizedEmail))!.GetColumnName());
        Assert.Equal("roles_json", user.FindProperty(nameof(TenantUser.Roles))!.GetColumnName());
        var email = Assert.Single(user.GetIndexes(), i => i.GetDatabaseName() == "ux_bold_users_tenant_email");
        Assert.True(email.IsUnique);
        Assert.NotNull(email.GetFilter());

        var session = context.Model.FindEntityType(typeof(AuthSession))!;
        Assert.Equal("bold_auth_sessions", session.GetTableName());
        Assert.True(Assert.Single(session.GetIndexes(), i => i.GetDatabaseName() == "ux_bold_auth_sessions_token_hash").IsUnique);
        Assert.Contains(session.GetIndexes(), i => i.GetDatabaseName() == "ix_bold_auth_sessions_user_id");

        var audit = context.Model.FindEntityType(typeof(AdminAuditEventRow))!;
        Assert.Equal("bold_admin_audit_events", audit.GetTableName());
        Assert.Contains(audit.GetIndexes(), i => i.GetDatabaseName() == "ix_bold_admin_audit_events_tenant_occurred");
    }
}

/// <summary>
/// The database identity stores against a real PostgreSQL database (same setup as <see cref="DatabaseRepositoryTests"/>).
/// Skipped unless BOLDIDP_TEST_POSTGRES is set.
/// </summary>
public sealed class DatabaseIdentityStoreTests : IAsyncLifetime
{
    private static readonly string? Server = Environment.GetEnvironmentVariable("BOLDIDP_TEST_POSTGRES");
    private readonly string _database = "boldidp_test_" + Guid.NewGuid().ToString("N");
    private ServiceProvider? _services;

    public async Task InitializeAsync()
    {
        if (Server is null) return;
        var options = new DatabaseOptions { Provider = "PostgreSql", ConnectionString = Server + ";Database=" + _database, ApplyMigrationsOnStartup = true };
        var services = new ServiceCollection();
        services.AddSingleton<IOptions<DatabaseOptions>>(Options.Create(options));
        services.AddDbContextFactory<PostgreSqlBoldIdpDbContext>(b => b.UseNpgsql(options.ConnectionString));
        services.AddSingleton<IDbContextFactory<BoldIdpDbContext>, BoldIdpDbContextFactoryForTests>();
        services.AddSingleton<PersistenceSerializer>();
        services.AddSingleton<Microsoft.Extensions.Logging.ILogger<PersistentStateStore>>(NullLogger<PersistentStateStore>.Instance);
        services.AddSingleton<PersistentStateStore>();
        _services = services.BuildServiceProvider();
        await _services.GetRequiredService<PersistentStateStore>().EnsureDatabaseReadyAsync();
    }

    public async Task DisposeAsync()
    {
        if (_services is null) return;
        await using (var db = await _services.GetRequiredService<IDbContextFactory<BoldIdpDbContext>>().CreateDbContextAsync())
        {
            await db.Database.EnsureDeletedAsync();
        }

        await _services.DisposeAsync();
    }

    // A new store instance per call stands in for a restarted server: nothing is kept in process memory.
    private DatabaseTenantUserRepository Users() => new(_services!.GetRequiredService<IDbContextFactory<BoldIdpDbContext>>(), _services!.GetRequiredService<PersistentStateStore>());
    private DatabaseAuthSessionStore Sessions() => new(_services!.GetRequiredService<IDbContextFactory<BoldIdpDbContext>>(), _services!.GetRequiredService<PersistentStateStore>());
    private DatabaseAdminAuditEventRepository Audit() => new(_services!.GetRequiredService<IDbContextFactory<BoldIdpDbContext>>(), _services!.GetRequiredService<PersistentStateStore>());

    [Fact]
    public async Task Every_Property_Of_A_User_Survives_Save_Update_And_A_New_Instance()
    {
        if (_services is null) return; // BOLDIDP_TEST_POSTGRES not set
        var user = IdentityTestSupport.Invited("Marco Ortiz", "Marco@Contoso.example",
            IdentityTestSupport.Role(UserRole.DocumentProcessor, false, "s1", "s2"), IdentityTestSupport.Role(UserRole.TenantAdmin));
        await Users().SaveAsync(user);

        var loaded = (await Users().FindByInvitationTokenHashAsync("hash-1"))!;
        Assert.Equal(user.Id, loaded.Id);
        Assert.Equal(user.NormalizedEmail, loaded.NormalizedEmail);
        Assert.Equal(user.InvitationExpiresOn, loaded.InvitationExpiresOn);
        Assert.Equal(user.Roles.Count, loaded.Roles.Count);
        Assert.True(user.Roles.Zip(loaded.Roles).All(p => p.First.Role == p.Second.Role && p.First.SameScopeAs(p.Second)));

        loaded.AcceptInvitation("pw", IdentityTestSupport.Now.AddHours(1));
        loaded.IssuePasswordReset("reset-1", IdentityTestSupport.Now.AddHours(2), TimeSpan.FromHours(1));
        await Users().SaveAsync(loaded);

        var again = (await Users().FindByPasswordResetTokenHashAsync("reset-1"))!;
        Assert.Equal(UserStatus.Accepted, again.Status);
        Assert.Equal("pw", again.PasswordHash);
        Assert.Null(again.InvitationTokenHash);
        Assert.Null(await Users().FindByInvitationTokenHashAsync("hash-1"));
        Assert.Equal(again.Id, (await Users().FindByEmailAsync(IdentityTestSupport.Tenant, user.NormalizedEmail))!.Id);
        Assert.Single(await Users().ListAsync(IdentityTestSupport.Tenant));
    }

    [Fact]
    public async Task Deleted_Users_Are_Never_Returned_And_Free_Their_Email()
    {
        if (_services is null) return; // BOLDIDP_TEST_POSTGRES not set
        var user = IdentityTestSupport.Active();
        await Users().SaveAsync(user);
        user.MarkDeleted(IdentityTestSupport.Now.AddDays(1));
        await Users().SaveAsync(user);

        Assert.Null(await Users().GetAsync(IdentityTestSupport.Tenant, user.Id));
        Assert.Null(await Users().FindByEmailAsync(IdentityTestSupport.Tenant, user.NormalizedEmail));
        Assert.Empty(await Users().ListAsync(IdentityTestSupport.Tenant));

        await Users().SaveAsync(IdentityTestSupport.Active());
        Assert.Single(await Users().ListAsync(IdentityTestSupport.Tenant));
        Assert.Null(await Users().GetAsync(Guid.NewGuid(), user.Id));
    }

    [Fact]
    public async Task Bootstrap_Admin_Is_Created_Once_Across_Restarts()
    {
        if (_services is null) return; // BOLDIDP_TEST_POSTGRES not set
        var settings = Options.Create(new IdentitySettings { BootstrapAdmin = new BootstrapAdminSettings { Name = "John", Email = "john@bold-idp.local", Password = "demo1234" } });
        var hasher = new Pbkdf2PasswordHasher(Options.Create(new IdentitySettings { PasswordIterations = 1_000 }));
        for (var start = 0; start < 2; start++)
        {
            await new IdentityBootstrapHostedService(Users(), hasher, new DefaultTenantProvider(), new FixedClock(IdentityTestSupport.Now), settings, NullLogger<IdentityBootstrapHostedService>.Instance)
                .StartAsync(CancellationToken.None);
        }

        Assert.Single(await Users().ListAsync(DefaultTenant.Id));
    }

    [Fact]
    public async Task Sessions_Survive_And_Revoke_One_Or_All_For_A_User()
    {
        if (_services is null) return; // BOLDIDP_TEST_POSTGRES not set
        var userId = Guid.NewGuid();
        var now = IdentityTestSupport.Now;
        var a = new AuthSession(Guid.NewGuid(), IdentityTestSupport.Tenant, userId, "tok-a", now, now.AddHours(8), false);
        var b = a with { Id = Guid.NewGuid(), TokenHash = "tok-b" };
        var other = a with { Id = Guid.NewGuid(), UserId = Guid.NewGuid(), TokenHash = "tok-c" };
        foreach (var s in new[] { a, b, other }) await Sessions().SaveAsync(s);

        Assert.Equal(a, await Sessions().FindByTokenHashAsync("tok-a"));
        await Sessions().RevokeAsync(a.Id);
        Assert.True((await Sessions().FindByTokenHashAsync("tok-a"))!.Revoked);
        Assert.False((await Sessions().FindByTokenHashAsync("tok-b"))!.Revoked);

        await Sessions().RevokeAllForUserAsync(userId);
        Assert.True((await Sessions().FindByTokenHashAsync("tok-b"))!.Revoked);
        Assert.False((await Sessions().FindByTokenHashAsync("tok-c"))!.Revoked);
        Assert.Null(await Sessions().FindByTokenHashAsync("missing"));
    }

    [Fact]
    public async Task Audit_Events_Are_Newest_First_Filtered_Paged_And_Tenant_Scoped()
    {
        if (_services is null) return; // BOLDIDP_TEST_POSTGRES not set
        var t = IdentityTestSupport.Now;
        var tenant = IdentityTestSupport.Tenant;
        AdminAuditEvent E(int minute, string category, Guid? tenantId = null) =>
            new(Guid.NewGuid(), tenantId ?? tenant, t.AddMinutes(minute), category, "A" + minute, Guid.NewGuid(), "Actor", "User", "id", "Target", minute % 2 == 0 ? null : "d");
        var events = new[] { E(1, "User"), E(2, "Security"), E(3, "User"), E(3, "User"), E(4, "User", Guid.NewGuid()) };
        foreach (var e in events) await Audit().AddAsync(e);

        var (all, total) = await Audit().ListAsync(tenant, null, 1, 10);
        Assert.Equal(4, total);
        // Same instant: the later write comes first (sequence).
        Assert.Equal(new[] { events[3].Id, events[2].Id, events[1].Id, events[0].Id }, all.Select(e => e.Id));
        Assert.Equal(events[0], all[3]);

        var (users, userTotal) = await Audit().ListAsync(tenant, "User", 2, 2);
        Assert.Equal(3, userTotal);
        Assert.Equal(events[0].Id, Assert.Single(users).Id);
    }
}

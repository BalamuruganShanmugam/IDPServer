using BoldIdp.Application.ApiIntake;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Syncfusion.Pdf.Parsing;

namespace BoldIdp.Infrastructure.ApiIntake;

public sealed class DataProtectionApiSecretProtector : IApiSecretProtector
{
    private const string Purpose = "BoldIdp.ApiIntake.HmacSecret.v1";

    private readonly IDataProtector _protector;

    public DataProtectionApiSecretProtector(IDataProtectionProvider provider) => _protector = provider.CreateProtector(Purpose);

    public string Protect(string secret) => _protector.Protect(secret);

    public string Unprotect(string protectedSecret) => _protector.Unprotect(protectedSecret);
}

/// <summary>FR-16 page count with Syncfusion. Any exception while opening means the PDF is unreadable (corrupt or password-protected).</summary>
public sealed class SyncfusionPageCounter : IPageCounter
{
    public PageCountResult Count(InboundFileKind kind, byte[] content)
    {
        if (kind is InboundFileKind.Jpeg or InboundFileKind.Png)
        {
            return new PageCountResult(PageCountStatus.Ok, 1);
        }

        if (kind != InboundFileKind.Pdf)
        {
            return new PageCountResult(PageCountStatus.Unreadable, 0);
        }

        try
        {
            using var stream = new MemoryStream(content, writable: false);
            using var document = new PdfLoadedDocument(stream);
            var pages = document.Pages.Count;
            return pages > 0 ? new PageCountResult(PageCountStatus.Ok, pages) : new PageCountResult(PageCountStatus.Unreadable, 0);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new PageCountResult(PageCountStatus.Unreadable, 0);
        }
    }
}

public static class ApiIntakeInfrastructureRegistration
{
    /// <summary>In-memory stores, secret protection and page counting. Called for every Database:Provider.</summary>
    public static IServiceCollection AddApiIntakeInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(ApiIntakeOptions.SectionName).Get<ApiIntakeOptions>() ?? new ApiIntakeOptions();
        var protection = services.AddDataProtection().SetApplicationName("BoldIdp.Server");
        if (!string.IsNullOrWhiteSpace(options.DataProtectionKeysPath))
        {
            Directory.CreateDirectory(options.DataProtectionKeysPath);
            protection.PersistKeysToFileSystem(new DirectoryInfo(options.DataProtectionKeysPath));
            if (OperatingSystem.IsWindows())
            {
                protection.ProtectKeysWithDpapi();
            }
        }

        services.AddSingleton<IApiSecretProtector, DataProtectionApiSecretProtector>();
        services.AddSingleton<IPageCounter, SyncfusionPageCounter>();
        services.AddSingleton<IApiSourceRepository, InMemoryApiSourceRepository>();
        services.AddSingleton<IApiRequestLog, InMemoryApiRequestLog>();
        services.AddSingleton<IApiIdempotencyStore, InMemoryApiIdempotencyStore>();
        return services;
    }

    /// <summary>Replaces the in-memory stores with database stores. Called only when database persistence is on.</summary>
    public static IServiceCollection UseApiIntakeDatabase(this IServiceCollection services)
    {
        services.AddSingleton<IApiSourceRepository, BoldIdp.Infrastructure.Repositories.Database.DatabaseApiSourceRepository>();
        services.AddSingleton<IApiRequestLog, BoldIdp.Infrastructure.Repositories.Database.DatabaseApiRequestLog>();
        services.AddSingleton<IApiIdempotencyStore, BoldIdp.Infrastructure.Repositories.Database.DatabaseApiIdempotencyStore>();
        return services;
    }
}

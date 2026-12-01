using System.Reflection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Api.Configuration;

/// <summary>Outcome of the Syncfusion license check at startup (IDP-CF-001).</summary>
public enum SyncfusionLicenseState
{
    /// <summary>A key was registered and Syncfusion accepted it.</summary>
    Valid = 0,

    /// <summary>No key is configured. Extraction still runs, but output carries trial banners.</summary>
    NotConfigured = 1,

    /// <summary>A key was configured but Syncfusion reported it invalid or expired.</summary>
    Invalid = 2,

    /// <summary>The licensing assembly could not be found or called, so the key could not be registered or checked.</summary>
    Unavailable = 3
}

/// <summary>What the startup check found. <see cref="Message"/> is Syncfusion's own text when it gave one.</summary>
public sealed record SyncfusionLicenseStatus(SyncfusionLicenseState State, string Message, IReadOnlyList<string> MissingDependencies)
{
    /// <summary>True only when the license is valid and every required runtime dependency loaded.</summary>
    public bool IsHealthy => State == SyncfusionLicenseState.Valid && MissingDependencies.Count == 0;
}

/// <summary>
/// Registers the Syncfusion license and checks it (IDP-CF-001). The previous version swallowed every failure, so a blank key, a bad key or a missing
/// licensing assembly all looked the same: nothing happened and extraction later returned trial-banner output. Registration is still best effort
/// (the application starts regardless), but the result is now recorded, logged and exposed on the readiness endpoint.
/// </summary>
internal static class SyncfusionLicenseBootstrapper
{
    private const string ProviderTypeName = "Syncfusion.Licensing.SyncfusionLicenseProvider";
    private const string PlatformTypeName = "Syncfusion.Licensing.Platform";

    /// <summary>The last result, read by the health check. Set once at startup by <see cref="Register"/>.</summary>
    public static SyncfusionLicenseStatus Current { get; private set; } = new(SyncfusionLicenseState.NotConfigured, "The Syncfusion license has not been checked yet.", []);

    /// <summary>Registers the key (when given), validates it for the PDF/data-extraction platform, logs the outcome and stores it.</summary>
    public static SyncfusionLicenseStatus Register(string? licenseKey, ILogger logger, IEnumerable<string>? nativeLibraries = null)
    {
        var status = Evaluate(licenseKey, nativeLibraries ?? RequiredNativeLibraries(), logger);
        Current = status;
        Log(status, logger);
        return status;
    }

    internal static SyncfusionLicenseStatus Evaluate(string? licenseKey, IEnumerable<string> nativeLibraries, ILogger logger)
    {
        var missing = nativeLibraries.Where(name => !CanLoad(name)).ToList();
        var providerType = FindProviderType(logger);

        if (providerType is null)
        {
            return new SyncfusionLicenseStatus(SyncfusionLicenseState.Unavailable, "The Syncfusion licensing assembly could not be loaded.", missing);
        }

        if (!string.IsNullOrWhiteSpace(licenseKey))
        {
            try
            {
                providerType.GetMethod("RegisterLicense", BindingFlags.Public | BindingFlags.Static, [typeof(string)])?.Invoke(null, [licenseKey]);
            }
            catch (Exception ex) when (ex is TargetInvocationException or ArgumentException or MethodAccessException)
            {
                logger.LogError(ex, "Registering the Syncfusion license key failed.");
                return new SyncfusionLicenseStatus(SyncfusionLicenseState.Unavailable, $"Registering the license key failed: {ex.InnerException?.Message ?? ex.Message}", missing);
            }
        }

        var (valid, message) = Validate(providerType);
        if (valid)
        {
            return new SyncfusionLicenseStatus(SyncfusionLicenseState.Valid, "The Syncfusion license is valid.", missing);
        }

        var state = string.IsNullOrWhiteSpace(licenseKey) ? SyncfusionLicenseState.NotConfigured : SyncfusionLicenseState.Invalid;
        return new SyncfusionLicenseStatus(state, message, missing);
    }

    private static (bool Valid, string Message) Validate(Type providerType)
    {
        try
        {
            var platformType = providerType.Assembly.GetType(PlatformTypeName);
            var validate = platformType is null ? null : providerType.GetMethod("ValidateLicense", [platformType.MakeArrayType(), typeof(string).MakeByRefType()]);
            if (platformType is null || validate is null || !Enum.IsDefined(platformType, "PDF"))
            {
                return (false, "This Syncfusion version does not offer a license check.");
            }

            var platforms = Array.CreateInstance(platformType, 1);
            platforms.SetValue(Enum.Parse(platformType, "PDF"), 0);
            var args = new object?[] { platforms, null };
            var result = validate.Invoke(null, args) is true;
            return (result, args[1] as string ?? (result ? string.Empty : "The Syncfusion license check failed."));
        }
        catch (Exception ex) when (ex is TargetInvocationException or ArgumentException or MethodAccessException)
        {
            return (false, $"The Syncfusion license check could not run: {ex.InnerException?.Message ?? ex.Message}");
        }
    }

    private static void Log(SyncfusionLicenseStatus status, ILogger logger)
    {
        foreach (var library in status.MissingDependencies)
        {
            logger.LogWarning("Syncfusion runtime dependency {Library} could not be loaded. Extraction or OCR will fall back or fail on this host.", library);
        }

        switch (status.State)
        {
            case SyncfusionLicenseState.Valid:
                logger.LogInformation("Syncfusion license check: {State}.", status.State);
                break;
            case SyncfusionLicenseState.NotConfigured:
                logger.LogWarning("Syncfusion license check: {State}. Set Syncfusion:LicenseKey; without it extracted text carries trial banners. {Detail}", status.State, status.Message);
                break;
            default:
                logger.LogError("Syncfusion license check: {State}. {Detail}", status.State, status.Message);
                break;
        }
    }

    private static Type? FindProviderType(ILogger logger)
    {
        var loaded = AppDomain.CurrentDomain.GetAssemblies()
            .Select(assembly => assembly.GetType(ProviderTypeName, throwOnError: false, ignoreCase: false))
            .FirstOrDefault(type => type is not null);
        if (loaded is not null)
        {
            return loaded;
        }

        foreach (var assemblyName in new[] { "Syncfusion.Licensing", "Syncfusion.SmartDataExtractor.Net.Core", "Syncfusion.Pdf.Net.Core" })
        {
            try
            {
                var type = Assembly.Load(assemblyName).GetType(ProviderTypeName, throwOnError: false, ignoreCase: false);
                if (type is not null)
                {
                    return type;
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException)
            {
                logger.LogDebug(ex, "Assembly {Assembly} was not available while looking for the Syncfusion license provider.", assemblyName);
            }
        }

        return null;
    }

    /// <summary>Native libraries the Syncfusion extraction and OCR need on Linux. Other platforms bundle theirs, so nothing is checked there.</summary>
    internal static IEnumerable<string> RequiredNativeLibraries() =>
        OperatingSystem.IsLinux() ? ["libSkiaSharp", "liblept", "libdl"] : [];

    private static bool CanLoad(string library)
    {
        if (System.Runtime.InteropServices.NativeLibrary.TryLoad(library, typeof(SyncfusionLicenseBootstrapper).Assembly, null, out var handle))
        {
            System.Runtime.InteropServices.NativeLibrary.Free(handle);
            return true;
        }

        return false;
    }
}

/// <summary>Readiness reports Degraded when the Syncfusion license is missing or invalid, or a runtime dependency cannot be loaded (IDP-CF-001).</summary>
public sealed class SyncfusionConfigurationHealthCheck : IHealthCheck
{
    /// <inheritdoc />
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var status = SyncfusionLicenseBootstrapper.Current;
        if (status.IsHealthy)
        {
            return Task.FromResult(HealthCheckResult.Healthy(status.Message));
        }

        var data = new Dictionary<string, object> { ["licenseState"] = status.State.ToString() };
        if (status.MissingDependencies.Count > 0)
        {
            data["missingDependencies"] = string.Join(", ", status.MissingDependencies);
        }

        var description = status.State == SyncfusionLicenseState.Valid
            ? "Syncfusion runtime dependencies are missing: " + string.Join(", ", status.MissingDependencies)
            : $"Syncfusion license {status.State}: {status.Message}";
        return Task.FromResult(HealthCheckResult.Degraded(description, data: data));
    }
}

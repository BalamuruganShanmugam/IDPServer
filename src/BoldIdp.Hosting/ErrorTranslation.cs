using BoldIdp.Application.Ai;
using BoldIdp.Application.ApiIntake;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Application.Exports;
using BoldIdp.Application.FolderIntake;
using BoldIdp.Application.Identity;
using BoldIdp.Application.Integrations;
using BoldIdp.Application.Monitoring;
using BoldIdp.Application.Reviews.Errors;
using BoldIdp.Application.SchemaPackages.Catalog;
using BoldIdp.Application.SftpIntake;
using BoldIdp.Domain;
using BoldIdp.Domain.EmailIntake;
using BoldIdp.Domain.Exports;
using BoldIdp.Domain.FolderIntake;
using BoldIdp.Domain.Identity;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SftpIntake;

namespace BoldIdp.Hosting;

/// <summary>Turns the core's errors into the public ones, by the same rules as the server's status codes.</summary>
internal static class ErrorTranslation
{
    /// <summary>Null for an unexpected error, which goes to the app unchanged.</summary>
    public static BoldIdpException? Translate(Exception error) => error switch
    {
        BoldIdpException => null,
        LoginFailedException e => new BoldIdpSignInRequiredException(e.Message, e),
        OutOfScopeException or ExportNotFoundException or DocumentNotFoundForExportException => new BoldIdpNotFoundException("Not found.", error),
        ExportStateException e => new BoldIdpConflictException(e.Message, e),
        DestinationRequestException { Refusal: DestinationRefusal.NotFound } e => new BoldIdpNotFoundException(e.Message, e),
        DestinationRequestException { Refusal: DestinationRefusal.Conflict } e => new BoldIdpConflictException(e.Message, e),
        DestinationRequestException e => new BoldIdpValidationException(e.Message, KeyFields(e.SftpKey), e),
        SourceRequestException { Refusal: SourceRefusal.NotFound } e => new BoldIdpNotFoundException(e.Message, e),
        SourceRequestException { Refusal: SourceRefusal.Conflict } e => new BoldIdpConflictException(e.Message, e),
        SourceRequestException e => new BoldIdpValidationException(e.Message, (e.Errors ?? [e.Message]).Select(m => new BoldIdpFieldError(e.Field ?? "request", m)).ToArray(), e),
        EmailSourceNotFoundException or SftpSourceNotFoundException or FolderSourceNotFoundException or ApiSourceNotFoundException or UserNotFoundException => new BoldIdpNotFoundException(error.Message, error),
        EmailSourceValidationException e => Wrong(e, e.Errors.Select(f => (f.Field, f.Message))),
        SftpSourceValidationException e => Wrong(e, e.Errors.Select(f => (f.Field, f.Message))),
        FolderSourceValidationException e => Wrong(e, e.Errors.Select(f => (f.Field, f.Message))),
        ApiSourceValidationException e => Wrong(e, e.Errors.Select(f => (f.Field, f.Message))),
        AiSettingsValidationException e => Wrong(e, e.Errors.Select(f => (f.Field, f.Message))),
        UserValidationException e => Wrong(e, e.Errors.Select(f => (f.Field, f.Message))),
        MonitoringRequestException e => Wrong(e, e.Errors.Select(m => ("request", m))),
        OAuthSignInException e => Wrong(e, [("signIn", e.Message)]),
        UserConflictException e => new BoldIdpConflictException(e.Message, e),
        ColumnRenameNotAllowedException e => new BoldIdpForbiddenException(e.Message, e),
        DocumentLifecycleException e => new BoldIdpConflictException(e.Message, e),
        ReviewDomainException { Kind: ReviewFailureKind.LockNotHeld } e => new BoldIdpLockedException(e.Message, e.LockedBy, e.LockedByName,
            e.LockExpiresAt is { } until ? new DateTimeOffset(DateTime.SpecifyKind(until, DateTimeKind.Utc)) : null, e),
        _ => FromStatus(error)
    };

    private static BoldIdpValidationException Wrong(Exception error, IEnumerable<(string Field, string Message)> fields) =>
        new(error.Message, fields.Select(f => new BoldIdpFieldError(f.Field, f.Message)).ToArray(), error);

    private static BoldIdpFieldError[] KeyFields(SftpKeyFinding? key) =>
        key?.HostKey is { } hostKey ? [new("hostKey", hostKey), new("hostKeyStatus", key.HostKeyStatus ?? string.Empty)] : [];

    private static BoldIdpException? FromStatus(Exception error)
    {
        var problem = ReviewProblemMapper.Map(error, string.Empty, null);
        var message = problem.Detail ?? problem.Title ?? "The call failed.";
        return problem.Status switch
        {
            400 or 422 => new BoldIdpValidationException(message, (problem.Errors ?? []).Select(e => new BoldIdpFieldError(e.Field, e.Message)).ToArray(), error),
            401 => new BoldIdpSignInRequiredException(message, error),
            403 => new BoldIdpForbiddenException(message, error),
            404 => new BoldIdpNotFoundException(message, error),
            409 => new BoldIdpConflictException(message, error),
            _ => null
        };
    }
}

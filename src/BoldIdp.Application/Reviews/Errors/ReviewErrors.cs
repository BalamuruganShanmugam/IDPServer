using BoldIdp.Application.Reviews.Contracts;

namespace BoldIdp.Application.Reviews.Errors;

/// <summary>Review not found, or in another tenant (404).</summary>
public sealed class ReviewNotFoundException : BoldIdp.SharedKernel.BoldIdpException
{
    public ReviewNotFoundException(Guid reviewId) : base($"Review '{reviewId}' was not found.") { }
}

/// <summary>Missing or invalid authentication (401).</summary>
public sealed class ReviewUnauthorizedException : BoldIdp.SharedKernel.BoldIdpException
{
    public ReviewUnauthorizedException(string message = "Authentication is required.") : base(message) { }
}

/// <summary>Missing permission or assignment ownership violation (403).</summary>
public sealed class ReviewForbiddenException : BoldIdp.SharedKernel.BoldIdpException
{
    public ReviewForbiddenException(string message = "You do not have permission to perform this operation.") : base(message) { }
}

/// <summary>Submitted rowVersion differs from the stored one (409 state-conflict, §4.1.1).</summary>
public sealed class ReviewConcurrencyException : BoldIdp.SharedKernel.BoldIdpException
{
    public ReviewConcurrencyException() : base("The review was modified by another user. Reload and retry.") { }
}

/// <summary>Malformed request or bad parameters (400).</summary>
public sealed class ReviewRequestValidationException : BoldIdp.SharedKernel.BoldIdpException
{
    public ReviewRequestValidationException(IReadOnlyList<ValidationErrorDto> errors, string message = "The request is invalid.") : base(message) => Errors = errors;

    public IReadOnlyList<ValidationErrorDto> Errors { get; }
}

/// <summary>Business validation failure (422).</summary>
public sealed class ReviewUnprocessableException : BoldIdp.SharedKernel.BoldIdpException
{
    public ReviewUnprocessableException(string message, IReadOnlyList<ValidationErrorDto>? errors = null) : base(message) => Errors = errors ?? Array.Empty<ValidationErrorDto>();

    public IReadOnlyList<ValidationErrorDto> Errors { get; }
}

namespace BoldIdp.Domain.Identity;

public sealed record UserValidationError(string Field, string Message);

/// <summary>Input is invalid. Maps to HTTP 400 with errors[{field,message}].</summary>
public sealed class UserValidationException : Exception
{
    public UserValidationException(IReadOnlyList<UserValidationError> errors)
        : base(errors.Count > 0 ? errors[0].Message : "The request is invalid.")
    {
        Errors = errors;
    }

    public IReadOnlyList<UserValidationError> Errors { get; }
}

/// <summary>A rule blocks the operation (last admin, own account, wrong status). Maps to HTTP 409.</summary>
public sealed class UserConflictException : Exception
{
    public UserConflictException(string message) : base(message)
    {
    }
}

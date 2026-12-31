namespace BoldIdp.Hosting;

/// <summary>The base of all errors that Bold IDP reports to your app.</summary>
public abstract class BoldIdpException : Exception
{
    private protected BoldIdpException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

/// <summary>There is no caller, the login failed, the session has ended, or the caller belongs to the other login way.</summary>
public sealed class BoldIdpSignInRequiredException : BoldIdpException
{
    internal BoldIdpSignInRequiredException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

/// <summary>The caller's roles do not allow this.</summary>
public sealed class BoldIdpForbiddenException : BoldIdpException
{
    internal BoldIdpForbiddenException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

/// <summary>The item does not exist, or it belongs to a schema the caller may not see.</summary>
public sealed class BoldIdpNotFoundException : BoldIdpException
{
    internal BoldIdpNotFoundException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

/// <summary>Someone else changed the item first, or its state does not allow this. Read it again before you retry.</summary>
public sealed class BoldIdpConflictException : BoldIdpException
{
    internal BoldIdpConflictException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

/// <summary>One wrong value.</summary>
/// <param name="Field">The name of the field.</param>
/// <param name="Message">What is wrong with it.</param>
public sealed record BoldIdpFieldError(string Field, string Message);

/// <summary>Something that was sent is missing or wrong.</summary>
public sealed class BoldIdpValidationException : BoldIdpException
{
    internal BoldIdpValidationException(string message, IReadOnlyList<BoldIdpFieldError> errors, Exception? inner = null) : base(message, inner) => Errors = errors;

    /// <summary>The wrong values.</summary>
    public IReadOnlyList<BoldIdpFieldError> Errors { get; }
}

/// <summary>The review is locked by another user, or the caller no longer holds the lock.</summary>
public sealed class BoldIdpLockedException : BoldIdpException
{
    internal BoldIdpLockedException(string message, Guid? lockedBy, string? lockedByName, DateTimeOffset? lockedUntil, Exception? inner = null) : base(message, inner)
    {
        LockedBy = lockedBy;
        LockedByName = lockedByName;
        LockedUntil = lockedUntil;
    }

    /// <summary>The ID of the user who holds the lock, when someone does.</summary>
    public Guid? LockedBy { get; }

    /// <summary>The name of that user. Only known when Bold IDP signs users in; otherwise look up <see cref="LockedBy"/> in your app.</summary>
    public string? LockedByName { get; }

    /// <summary>When the lock ends if it is not kept.</summary>
    public DateTimeOffset? LockedUntil { get; }
}

/// <summary>Too many attempts to sign in, or to open an invitation or password link, from one address. Try again after a minute.</summary>
public sealed class BoldIdpTooManyAttemptsException : BoldIdpException
{
    internal BoldIdpTooManyAttemptsException() : base("Too many sign-in attempts. Try again in a minute.")
    {
    }
}

/// <summary>The method does not belong to the login way chosen in <see cref="BoldIdpOptions.SignIn"/>.</summary>
public sealed class BoldIdpNotAvailableException : BoldIdpException
{
    internal BoldIdpNotAvailableException(string message) : base(message)
    {
    }
}

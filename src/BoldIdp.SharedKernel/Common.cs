namespace BoldIdp.SharedKernel;

public sealed record Error(string Code, string Message)
{
    public static readonly Error None = new("none", string.Empty);

    public static Error Validation(string message) => new("validation_error", message);

    public static Error NotFound(string message) => new("not_found", message);

    public static Error Unexpected(string message) => new("unexpected_error", message);
}

public class Result
{
    protected Result(bool isSuccess, Error error)
    {
        IsSuccess = isSuccess;
        Error = error;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public Error Error { get; }

    public static Result Success() => new(true, Error.None);

    public static Result Failure(Error error) => new(false, error);
}

public class Result<T> : Result
{
    private Result(T? value, bool isSuccess, Error error)
        : base(isSuccess, error)
    {
        Value = value;
    }

    public T? Value { get; }

    public static Result<T> Success(T value) => new(value, true, Error.None);

    public static new Result<T> Failure(Error error) => new(default, false, error);
}

public sealed record PaginationRequest(int PageNumber = 1, int PageSize = 25);

public sealed record PagedResult<T>(IReadOnlyCollection<T> Items, int PageNumber, int PageSize, int TotalCount)
{
    public static PagedResult<T> Empty(int pageNumber = 1, int pageSize = 25) => new(Array.Empty<T>(), pageNumber, pageSize, 0);
}

public static class CorrelationContext
{
    private static readonly AsyncLocal<string?> CurrentCorrelationId = new();

    public static string? Current
    {
        get => CurrentCorrelationId.Value;
        set => CurrentCorrelationId.Value = value;
    }
}

public static class AppConstants
{
    public const string ApiVersion = "v1";
    public const string CorrelationIdHeader = "X-Correlation-Id";
    public const string ResponseStandardizationHeader = "X-Response-Standardized";
    public const string ApplicationName = "BoldIdp.Server";
}

public static class ExtractionEngineNames
{
    public const string SyncfusionSmartDataExtraction = "Syncfusion Smart Data Extraction";
    public const string SyncfusionSmartDataExtractionSource = "SyncfusionSmartExtraction";
    public const string SyncfusionSmartDataExtractionVersion = "34.1.33";
}

public class BoldIdpException : Exception
{
    public BoldIdpException(string message)
        : base(message)
    {
    }

    public BoldIdpException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
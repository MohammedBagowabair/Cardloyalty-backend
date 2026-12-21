namespace CardLoyalty.Domain.Exceptions;

/// <summary>A known, client-safe error. Message is returned in Arabic or English based on Accept-Language.</summary>
public sealed record AppError(int Code, int HttpStatus, string MessageEn, string MessageAr);

/// <summary>Thrown for any expected business-rule failure. Mapped to an ApiResultModel by the exception middleware.</summary>
public sealed class AppException : Exception
{
    public AppError Error { get; }
    public object? Details { get; }

    public AppException(AppError error, object? details = null)
        : base(error.MessageEn)
    {
        Error = error;
        Details = details;
    }

    public int Code => Error.Code;
    public int HttpStatus => Error.HttpStatus;
}

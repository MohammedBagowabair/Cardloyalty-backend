using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using System.Text.Json;
using CardLoyalty.Domain.Exceptions;
using FluentValidation;

namespace CardLoyalty.Api.Infrastructure;

/// <summary>Turns every exception into the ApiResultModel envelope. Never leaks internals.</summary>
public sealed class ExceptionMiddleware
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionMiddleware> _logger;

    public ExceptionMiddleware(RequestDelegate next, ILogger<ExceptionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task Invoke(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // Client went away — nothing to write.
        }
        catch (Exception ex)
        {
            if (context.Response.HasStarted)
            {
                _logger.LogError(ex, "Unhandled exception after the response started");
                throw;
            }
            await WriteAsync(context, ex);
        }
    }

    private async Task WriteAsync(HttpContext context, Exception exception)
    {
        var english = context.Request.Headers.AcceptLanguage.ToString()
            .StartsWith("en", StringComparison.OrdinalIgnoreCase);

        AppError error;
        object? details = null;

        switch (exception)
        {
            case AppException app:
                error = app.Error;
                details = app.Details;
                if (error.HttpStatus >= 500)
                    _logger.LogError(exception, "Application error {Code}", error.Code);
                break;

            case ValidationException validation:
                error = Errors.Validation;
                details = validation.Errors
                    .GroupBy(e => ToCamel(e.PropertyName))
                    .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray());
                break;

            // Two requests raced for the same row: the database refused the loser, nothing was lost.
            case DbUpdateConcurrencyException:
                error = Errors.ConcurrencyConflict;
                break;
            case DbUpdateException db when db.InnerException is SqlException { Number: 2601 or 2627 }:
                error = Errors.DuplicateRecord;
                break;
            case UnauthorizedAccessException:
                error = Errors.Forbidden;
                break;

            default:
                _logger.LogError(exception, "Unhandled exception on {Method} {Path}", context.Request.Method, context.Request.Path);
                error = Errors.Internal;
                break;
        }

        var body = new ApiResultModel<object>(error.Code, english ? error.MessageEn : error.MessageAr, details);
        context.Response.Clear();
        context.Response.StatusCode = error.HttpStatus;
        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response.WriteAsync(JsonSerializer.Serialize(body, Json));
    }

    private static string ToCamel(string name) =>
        string.IsNullOrEmpty(name) ? name : char.ToLowerInvariant(name[0]) + name[1..];
}

public sealed class SecurityHeadersMiddleware
{
    private readonly RequestDelegate _next;

    public SecurityHeadersMiddleware(RequestDelegate next) => _next = next;

    public Task Invoke(HttpContext context)
    {
        var headers = context.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        headers["X-Permitted-Cross-Domain-Policies"] = "none";
        return _next(context);
    }
}

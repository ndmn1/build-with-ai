using Acme.Ticketing.Api.Infrastructure;

namespace Acme.Ticketing.Api.Middleware;

/// <summary>
/// Logs, exactly once, every error response that did not come from an exception (research R10):
/// 400 from the validation filter and model binding, 404 for an unknown route, 405, 415 and 504.
/// Responses produced by <see cref="GlobalExceptionHandler"/> carry its marker and are skipped,
/// because the handler has already logged them. Sits outside the exception handler.
/// </summary>
public sealed partial class ErrorResponseLoggingMiddleware(RequestDelegate next, ILogger<ErrorResponseLoggingMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        await next(context);

        var status = context.Response.StatusCode;
        if (status < StatusCodes.Status400BadRequest || context.Items.ContainsKey(GlobalExceptionHandler.ErrorLoggedKey))
        {
            return;
        }

        if (status >= StatusCodes.Status500InternalServerError)
        {
            LogServerErrorResponse(logger, context.Request.Method, context.Request.Path, status);
        }
        else
        {
            LogClientErrorResponse(logger, context.Request.Method, context.Request.Path, status);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Request {Method} {Path} failed with {StatusCode}")]
    private static partial void LogClientErrorResponse(ILogger logger, string method, string path, int statusCode);

    [LoggerMessage(Level = LogLevel.Error, Message = "Request {Method} {Path} failed with {StatusCode}")]
    private static partial void LogServerErrorResponse(ILogger logger, string method, string path, int statusCode);
}

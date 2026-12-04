using System.Globalization;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Orders;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Acme.Ticketing.Api.Infrastructure;

/// <summary>
/// The one place exceptions become HTTP errors (API-07, research R10). Every response is ProblemDetails;
/// outside Development a 500 never contains the exception message, stack trace or SQL. Each failure is
/// logged exactly once here (Warning for 4xx, Error for 5xx), and <see cref="ErrorLoggedKey"/> tells
/// the error-response logging middleware not to log it again.
/// </summary>
public sealed partial class GlobalExceptionHandler(
    IProblemDetailsService problemDetailsService,
    IHostEnvironment environment,
    ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public const string ErrorLoggedKey = "ErrorLogged";

    public const string UnexpectedErrorTitle = "An unexpected error occurred";

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(exception);

        var problem = ToProblemDetails(exception, environment.IsDevelopment());
        var status = problem.Status ?? StatusCodes.Status500InternalServerError;

        if (exception is PaymentUnavailableException unavailable)
        {
            httpContext.Response.Headers.RetryAfter = unavailable.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        }

        // A declined refund (502) or an unreachable payment provider (503) is an expected outcome, not a fault of the service.
        if (status >= StatusCodes.Status500InternalServerError && exception is not (PaymentUnavailableException or RefundDeclinedException))
        {
            LogServerError(logger, exception, httpContext.Request.Method, httpContext.Request.Path, status);
        }
        else
        {
            LogClientError(logger, httpContext.Request.Method, httpContext.Request.Path, status, exception.GetType().Name, problem.Title);
        }

        httpContext.Items[ErrorLoggedKey] = true;
        httpContext.Response.StatusCode = status;

        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problem,
        });
    }

    private static ProblemDetails ToProblemDetails(Exception exception, bool isDevelopment) => exception switch
    {
        NotEnoughTicketsException notEnough => NotEnoughTickets(notEnough),
        PaymentDeclinedException declined => new ProblemDetails
        {
            Status = StatusCodes.Status402PaymentRequired,
            Type = ProblemTypes.PaymentDeclined,
            Title = "Payment declined",
            Detail = declined.DeclineReason,
            Extensions =
            {
                ["declineReason"] = declined.DeclineReason,
                ["declinedPaymentCount"] = declined.DeclinedPaymentCount,
                ["holdExpiresAt"] = declined.HoldExpiresAt is { } hold ? Timestamp(hold) : null,
            },
        },
        RefundDeclinedException refundDeclined => new ProblemDetails
        {
            Status = StatusCodes.Status502BadGateway,
            Type = ProblemTypes.RefundDeclined,
            Title = "Refund declined",
            Detail = refundDeclined.DeclineReason,
            Extensions = { ["declineReason"] = refundDeclined.DeclineReason },
        },
        PaymentUnavailableException unavailable => new ProblemDetails
        {
            Status = StatusCodes.Status503ServiceUnavailable,
            Type = ProblemTypes.PaymentUnavailable,
            Title = "Payment provider unavailable",
            Detail = unavailable.Message,
        },
        DomainValidationException domain => Validation(new Dictionary<string, string[]>
        {
            [string.IsNullOrEmpty(domain.Field) ? "body" : FieldNames.ToCamelCase(domain.Field)] = [domain.Message],
        }),
        ValidationException validation => Validation(validation.Errors
            .GroupBy(e => FieldNames.ToCamelCase(e.PropertyName))
            .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray())),
        NotFoundException notFound => new ProblemDetails
        {
            Status = StatusCodes.Status404NotFound,
            Title = "Not Found",
            Detail = notFound.Message,
        },
        ConflictException conflict => new ProblemDetails
        {
            Status = StatusCodes.Status409Conflict,
            Title = "Conflict",
            Detail = conflict.Message,
        },
        DomainConflictException domainConflict => new ProblemDetails
        {
            Status = StatusCodes.Status409Conflict,
            Title = "Conflict",
            Detail = domainConflict.Message,
        },
        BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } => new ProblemDetails
        {
            Status = StatusCodes.Status413PayloadTooLarge,
            Title = "Payload Too Large",
            Detail = "The request body is larger than the allowed limit.",
        },
        BadHttpRequestException badRequest => new ProblemDetails
        {
            Status = badRequest.StatusCode,
            Title = "Bad Request",
            Detail = "The request could not be read.",
        },
        _ => new ProblemDetails
        {
            Status = StatusCodes.Status500InternalServerError,
            Title = UnexpectedErrorTitle,
            Detail = isDevelopment ? exception.Message : null,
        },
    };

    /// <summary>
    /// 400 <c>not-enough-tickets</c> (contracts/my-orders-api.md "Place"): every short ticket type in <c>shortages</c> and
    /// as an <c>errors.lines[i].quantity</c> message.
    /// </summary>
    private static ValidationProblemDetails NotEnoughTickets(NotEnoughTicketsException exception)
    {
        var problem = Validation(exception.Shortages.ToDictionary(
            s => Order.Fields.LineQuantity(s.LineIndex),
            s => new[] { NotEnoughTicketsException.ShortageMessage(s) }));
        problem.Type = ProblemTypes.NotEnoughTickets;
        problem.Title = "Not enough tickets";
        problem.Detail = "Not enough tickets are available for this order.";
        problem.Extensions["shortages"] = exception.Shortages
            .Select(s => new ShortageItem(s.TicketTypeId, s.TicketTypeName, s.Requested, s.Available))
            .ToList();
        return problem;
    }

    private static string Timestamp(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);

    private sealed record ShortageItem(
        [property: System.Text.Json.Serialization.JsonPropertyName("ticketTypeId")] Guid TicketTypeId,
        [property: System.Text.Json.Serialization.JsonPropertyName("ticketTypeName")] string TicketTypeName,
        [property: System.Text.Json.Serialization.JsonPropertyName("requested")] int Requested,
        [property: System.Text.Json.Serialization.JsonPropertyName("available")] int Available);

    private static ValidationProblemDetails Validation(IDictionary<string, string[]> errors) =>
        new(errors)
        {
            Status = StatusCodes.Status400BadRequest,
            Detail = "See the errors property for details.",
        };

    [LoggerMessage(Level = LogLevel.Warning, Message = "Request {Method} {Path} failed with {StatusCode} ({ExceptionType}): {Title}")]
    private static partial void LogClientError(ILogger logger, string method, string path, int statusCode, string exceptionType, string? title);

    [LoggerMessage(Level = LogLevel.Error, Message = "Request {Method} {Path} failed with {StatusCode}: unhandled exception")]
    private static partial void LogServerError(ILogger logger, Exception exception, string method, string path, int statusCode);
}

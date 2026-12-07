using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Domain.Notifications;
using Acme.Ticketing.Domain.Orders;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;

namespace Acme.Ticketing.Api.Contracts.Notifications;

/// <summary>
/// Body of <c>POST /api/v1/notification-messages</c> (contracts/notifications-api.md): a test message. <see cref="To"/> is an address kept only for
/// the test, so <see cref="ToString"/> leaves it out.
/// </summary>
public sealed record QueueTestMessageRequest(string? Channel, string? To)
{
    public override string ToString() => $"QueueTestMessageRequest {{ Channel = {Channel}, To = *** }}";
}

public sealed class QueueTestMessageRequestValidator : AbstractValidator<QueueTestMessageRequest>
{
    public QueueTestMessageRequestValidator(ChannelRegistry channels)
    {
        ArgumentNullException.ThrowIfNull(channels);

        RuleFor(r => r.Channel)
            .Must(channel => channels.IsRegistered(channel?.Trim()))
            .WithMessage($"Channel must be one of: {string.Join(", ", channels.Channels)}.");
        RuleFor(r => r.To)
            .Must(to => !string.IsNullOrWhiteSpace(to)).WithMessage("To is required.")
            .Must((r, to) => string.IsNullOrWhiteSpace(to) || IsAddressFor(r.Channel?.Trim(), to.Trim()))
            .WithMessage(r => r.Channel?.Trim() == ChannelRules.Sms
                ? "To must be a phone number in E.164 form: + and 8 to 15 digits."
                : "To must be a valid email address.")
            .When(r => channels.IsRegistered(r.Channel?.Trim()));
        RuleFor(r => r.To).Must(to => !string.IsNullOrWhiteSpace(to)).WithMessage("To is required.")
            .When(r => !channels.IsRegistered(r.Channel?.Trim()));
    }

    private static bool IsAddressFor(string? channel, string to) => channel switch
    {
        ChannelRules.Email => Order.IsValidEmail(to),
        ChannelRules.Sms => ChannelRules.IsE164(to),
        _ => false,
    };
}

/// <summary>Query string of <c>GET /api/v1/notification-messages</c> (contracts/notifications-api.md): filters, offset page and sort.</summary>
public sealed class ListNotificationMessagesRequest
{
    public const string DefaultSort = "-createdAt";

    public static readonly IReadOnlyList<string> SortFields = ["createdAt", "status"];

    public static readonly IReadOnlyList<string> Statuses =
        [NotificationStatus.Queued, NotificationStatus.Retrying, NotificationStatus.Sent, NotificationStatus.Failed, NotificationStatus.Skipped];

    /// <summary>1-based page number.</summary>
    [FromQuery(Name = "page")]
    public int Page { get; set; } = 1;

    /// <summary>Items per page, 1–100.</summary>
    [FromQuery(Name = "pageSize")]
    public int PageSize { get; set; } = PageRequest.DefaultPageSize;

    /// <summary><c>queued</c>, <c>retrying</c>, <c>sent</c>, <c>failed</c> or <c>skipped</c>.</summary>
    [FromQuery(Name = "status")]
    public string? Status { get; set; }

    /// <summary>A channel id such as <c>email</c> or <c>sms</c>.</summary>
    [FromQuery(Name = "channel")]
    public string? Channel { get; set; }

    /// <summary>A message kind such as <c>order-paid</c>, <c>alert-sold-out</c> or <c>test</c>.</summary>
    [FromQuery(Name = "kind")]
    public string? Kind { get; set; }

    /// <summary>Messages created at or after this time (UTC, with <c>Z</c>).</summary>
    [FromQuery(Name = "createdFrom")]
    public DateTimeOffset? CreatedFrom { get; set; }

    /// <summary>Messages created before this time (UTC, with <c>Z</c>); must be after <c>createdFrom</c>.</summary>
    [FromQuery(Name = "createdTo")]
    public DateTimeOffset? CreatedTo { get; set; }

    /// <summary><c>createdAt</c> (default, newest first) or <c>status</c>; prefix with <c>-</c> for descending.</summary>
    [FromQuery(Name = "sort")]
    public string? Sort { get; set; } = DefaultSort;

    public static bool IsValidSort(string? sort)
    {
        if (string.IsNullOrEmpty(sort))
        {
            return true;
        }

        var field = sort.StartsWith('-') ? sort[1..] : sort;
        return SortFields.Contains(field, StringComparer.OrdinalIgnoreCase);
    }
}

public sealed class ListNotificationMessagesRequestValidator : AbstractValidator<ListNotificationMessagesRequest>
{
    public ListNotificationMessagesRequestValidator()
    {
        RuleFor(r => r.Page).GreaterThanOrEqualTo(1).WithMessage("Page must be 1 or more.");
        RuleFor(r => r.PageSize)
            .InclusiveBetween(1, PageRequest.MaxPageSize)
            .WithMessage($"Page size must be between 1 and {PageRequest.MaxPageSize}.");
        RuleFor(r => r.Status)
            .Must(status => string.IsNullOrEmpty(status) || ListNotificationMessagesRequest.Statuses.Contains(status, StringComparer.Ordinal))
            .WithMessage($"Status must be one of: {string.Join(", ", ListNotificationMessagesRequest.Statuses)}.");
        RuleFor(r => r.Channel)
            .Must(channel => string.IsNullOrEmpty(channel) || ChannelRules.IsChannelId(channel))
            .WithMessage("Channel must be a channel identifier such as email or sms.");
        RuleFor(r => r.Kind)
            .Must(kind => string.IsNullOrEmpty(kind) || NotificationKinds.All.Contains(kind, StringComparer.Ordinal))
            .WithMessage($"Kind must be one of: {string.Join(", ", NotificationKinds.All)}.");
        RuleFor(r => r.CreatedTo)
            .Must((request, to) => to is null || request.CreatedFrom is null || request.CreatedFrom < to)
            .WithMessage("createdTo must be after createdFrom.");
        RuleFor(r => r.Sort)
            .Must(ListNotificationMessagesRequest.IsValidSort)
            .WithMessage($"Sort must be one of: {string.Join(", ", ListNotificationMessagesRequest.SortFields)}, optionally prefixed with '-' for descending.");
    }
}

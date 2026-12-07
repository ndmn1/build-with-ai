using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Domain.DomainEvents;
using Acme.Ticketing.Domain.Notifications;
using Acme.Ticketing.Domain.Orders;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;

namespace Acme.Ticketing.Api.Contracts.Notifications;

/// <summary>One requested subscription: an alert kind on a channel, and for <c>event-changed</c> the change kinds (none means all).</summary>
public sealed record AlertSubscriptionItemRequest(string? Kind, string? Channel, IReadOnlyList<string>? ChangeKinds);

/// <summary>
/// Body of <c>PUT /api/v1/alert-preferences/{userId}</c> (contracts/notifications-api.md): creates (version 0 or absent) or fully replaces the
/// user's preference; an omitted address is cleared. <see cref="Email"/> and <see cref="Phone"/> are personal data, so <see cref="ToString"/> leaves them out.
/// </summary>
public sealed record PutAlertPreferenceRequest(
    string? Email,
    string? Phone,
    IReadOnlyList<AlertSubscriptionItemRequest>? Subscriptions,
    long? Version)
{
    public override string ToString() => $"PutAlertPreferenceRequest {{ Email = ***, Phone = ***, Subscriptions = {Subscriptions?.Count ?? 0}, Version = {Version} }}";
}

/// <summary>Rules of data-model.md <c>alert_preferences.*</c> and <c>alert_subscriptions.*</c>; channels must have a registered sender.</summary>
public sealed class PutAlertPreferenceRequestValidator : AbstractValidator<PutAlertPreferenceRequest>
{
    public PutAlertPreferenceRequestValidator(ChannelRegistry channels)
    {
        ArgumentNullException.ThrowIfNull(channels);

        RuleFor(r => r.Email)
            .Must(email => string.IsNullOrWhiteSpace(email) || Order.IsValidEmail(email.Trim()))
            .WithMessage($"Email must be a valid email address of at most {ChannelRules.EmailMaxLength} characters.");
        RuleFor(r => r.Phone)
            .Must(phone => string.IsNullOrWhiteSpace(phone) || ChannelRules.IsE164(phone.Trim()))
            .WithMessage("Phone must be in E.164 form: + and 8 to 15 digits.");
        RuleFor(r => r.Subscriptions).NotNull().WithMessage("Subscriptions are required (an empty list is allowed).");
        RuleFor(r => r.Subscriptions!)
            .Must(subscriptions => subscriptions.Count <= AlertPreference.MaxSubscriptions)
            .WithMessage($"At most {AlertPreference.MaxSubscriptions} subscriptions are allowed.")
            .When(r => r.Subscriptions is not null);
        RuleFor(r => r.Subscriptions!)
            .Must(subscriptions => subscriptions.Where(s => s is not null).Select(s => (s.Kind?.Trim(), s.Channel?.Trim())).Distinct().Count() == subscriptions.Count(s => s is not null))
            .WithMessage("Each kind and channel may appear only once.")
            .When(r => r.Subscriptions is not null);
        RuleForEach(r => r.Subscriptions!).SetValidator(new SubscriptionValidator(channels)).When(r => r.Subscriptions is not null);
        RuleFor(r => r).Custom((request, context) =>
        {
            for (var i = 0; i < (request.Subscriptions?.Count ?? 0); i++)
            {
                var channel = request.Subscriptions![i]?.Channel?.Trim();
                if (channel == ChannelRules.Email && string.IsNullOrWhiteSpace(request.Email))
                {
                    context.AddFailure(AlertPreference.Fields.SubscriptionChannel(i), "A subscription on email needs an email address.");
                }
                else if (channel == ChannelRules.Sms && string.IsNullOrWhiteSpace(request.Phone))
                {
                    context.AddFailure(AlertPreference.Fields.SubscriptionChannel(i), "A subscription on sms needs a phone number.");
                }
            }
        });
        RuleFor(r => r.Version)
            .Must(version => version is null or >= 0)
            .WithMessage("Version must be 0 or more: send the version you last read, or 0 when none exists.");
    }

    private sealed class SubscriptionValidator : AbstractValidator<AlertSubscriptionItemRequest>
    {
        public SubscriptionValidator(ChannelRegistry channels)
        {
            RuleFor(s => s.Kind)
                .Must(kind => AlertKind.IsValid(kind?.Trim()))
                .WithMessage($"Kind must be one of: {string.Join(", ", AlertKind.All)}.");
            RuleFor(s => s.Channel)
                .Must(channel => channels.IsRegistered(channel?.Trim()))
                .WithMessage($"Channel must be one of: {string.Join(", ", channels.Channels)}.");
            RuleFor(s => s.ChangeKinds)
                .Must((s, kinds) => kinds is null || kinds.Count == 0 || s.Kind?.Trim() == AlertKind.EventChanged)
                .WithMessage($"Change kinds are only for {AlertKind.EventChanged}.");
            RuleFor(s => s.ChangeKinds)
                .Must(kinds => kinds is null || kinds.All(k => EventChangeKind.IsValid(k)))
                .WithMessage($"Change kinds must be among: {string.Join(", ", EventChangeKind.All)}.");
        }
    }
}

/// <summary>Query string of <c>GET /api/v1/alert-preferences</c>: an offset page sorted by user id.</summary>
public sealed class ListAlertPreferencesRequest
{
    /// <summary>1-based page number.</summary>
    [FromQuery(Name = "page")]
    public int Page { get; set; } = 1;

    /// <summary>Items per page, 1–100.</summary>
    [FromQuery(Name = "pageSize")]
    public int PageSize { get; set; } = PageRequest.DefaultPageSize;
}

public sealed class ListAlertPreferencesRequestValidator : AbstractValidator<ListAlertPreferencesRequest>
{
    public ListAlertPreferencesRequestValidator()
    {
        RuleFor(r => r.Page).GreaterThanOrEqualTo(1).WithMessage("Page must be 1 or more.");
        RuleFor(r => r.PageSize)
            .InclusiveBetween(1, PageRequest.MaxPageSize)
            .WithMessage($"Page size must be between 1 and {PageRequest.MaxPageSize}.");
    }
}

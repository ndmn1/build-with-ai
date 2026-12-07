using Acme.Ticketing.Domain.Notifications;

namespace Acme.Ticketing.Application.Notifications;

/// <summary>Input for <see cref="IAlertPreferenceService.PutAsync"/>: creates (version 0) or fully replaces (the version last read) a user's preference.</summary>
public sealed record PutAlertPreferenceCommand(
    string UserId,
    string? Email,
    string? Phone,
    IReadOnlyList<AlertSubscriptionRequest> Subscriptions,
    long Version);

/// <summary>Input for <see cref="IAlertPreferenceService.ListAsync"/>: one page sorted by user id.</summary>
public sealed record ListAlertPreferencesQuery(int Page, int PageSize);

/// <summary>One subscription as returned; empty <see cref="ChangeKinds"/> means every change kind.</summary>
public sealed record AlertSubscriptionResponse(string Kind, string Channel, IReadOnlyList<string> ChangeKinds);

/// <summary>An alert preference as the API returns it: <see cref="Email"/> and <see cref="Phone"/> are always masked, the full value is never returned.</summary>
public sealed record AlertPreferenceResponse(
    string UserId,
    string? Email,
    string? Phone,
    IReadOnlyList<AlertSubscriptionResponse> Subscriptions,
    long Version);

/// <summary>The result of a put: the stored preference and whether it was created (201) rather than replaced (200).</summary>
public sealed record AlertPreferencePutResult(AlertPreferenceResponse Preference, bool Created);

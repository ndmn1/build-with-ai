using Acme.Ticketing.Domain.Notifications;
using Riok.Mapperly.Abstractions;

namespace Acme.Ticketing.Application.Notifications;

/// <summary>Entity → response mapping (A03, API-08). The addresses go through <see cref="ContactMask"/>: the API never returns a stored address (FR-1221).</summary>
[Mapper]
public static partial class AlertPreferenceMapper
{
    [MapProperty(nameof(AlertPreference.Email), nameof(AlertPreferenceResponse.Email), Use = nameof(MaskEmail))]
    [MapProperty(nameof(AlertPreference.Phone), nameof(AlertPreferenceResponse.Phone), Use = nameof(MaskPhone))]
    [MapperIgnoreSource(nameof(AlertPreference.TenantId))]
    [MapperIgnoreSource(nameof(AlertPreference.Id))]
    [MapperIgnoreSource(nameof(AlertPreference.CreatedAt))]
    [MapperIgnoreSource(nameof(AlertPreference.CreatedBy))]
    [MapperIgnoreSource(nameof(AlertPreference.UpdatedAt))]
    [MapperIgnoreSource(nameof(AlertPreference.UpdatedBy))]
    public static partial AlertPreferenceResponse ToResponse(this AlertPreference source);

    [MapProperty(nameof(AlertSubscription.ChangeKindList), nameof(AlertSubscriptionResponse.ChangeKinds))]
    [MapperIgnoreSource(nameof(AlertSubscription.ChangeKinds))]
    private static partial AlertSubscriptionResponse ToResponse(AlertSubscription source);

    private static string? MaskEmail(string? email) => ContactMask.Email(email);

    private static string? MaskPhone(string? phone) => ContactMask.Phone(phone);
}

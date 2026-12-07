using Riok.Mapperly.Abstractions;

namespace Acme.Ticketing.Application.Notifications;

/// <summary>Message → response mapping (A03, API-08). The stored address, the dedupe key and the claim never leave the service; only the masked recipient does.</summary>
[Mapper]
public static partial class NotificationMessageMapper
{
    [MapProperty(nameof(NotificationMessage.RecipientMasked), nameof(NotificationMessageResponse.Recipient))]
    [MapperIgnoreSource(nameof(NotificationMessage.TenantId))]
    [MapperIgnoreSource(nameof(NotificationMessage.RecipientKind))]
    [MapperIgnoreSource(nameof(NotificationMessage.RecipientRef))]
    [MapperIgnoreSource(nameof(NotificationMessage.DedupeKey))]
    [MapperIgnoreSource(nameof(NotificationMessage.ToAddress))]
    [MapperIgnoreSource(nameof(NotificationMessage.NextAttemptAt))]
    [MapperIgnoreSource(nameof(NotificationMessage.ExpiresAt))]
    public static partial NotificationMessageResponse ToResponse(this NotificationMessage source);
}

using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Notifications;

namespace Acme.Ticketing.Application.Notifications;

/// <summary>The organizer's notification settings (feature 012 US4, FR-1218).</summary>
public interface INotificationSettingsService
{
    /// <summary>The stored settings, or the defaults with version 0 when none are stored.</summary>
    Task<NotificationSettingsResponse> GetAsync(CancellationToken cancellationToken);

    Task<NotificationSettingsResponse> UpdateAsync(UpdateNotificationSettingsCommand command, CancellationToken cancellationToken);
}

public sealed class NotificationSettingsService(INotificationSettingsRepository settings, IUnitOfWork unitOfWork) : INotificationSettingsService
{
    private const string Resource = "notification settings";

    public async Task<NotificationSettingsResponse> GetAsync(CancellationToken cancellationToken) =>
        (await settings.GetForChangeAsync(cancellationToken))?.ToResponse() ?? NotificationSettingsMapper.Defaults();

    /// <summary>
    /// In one transaction: load the row → create it when none is stored (the version must then be 0; a unique violation of a racing create
    /// is the same 409) or check the version (409) and replace every field → save. The domain checks the field rules (400) and queues
    /// <c>notification-settings.updated</c>, which is written in the same save with the contact value masked (ADR 0004, SEC-07).
    /// </summary>
    public Task<NotificationSettingsResponse> UpdateAsync(UpdateNotificationSettingsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!NotificationOptions.ShippedLanguages.Contains(command.Language?.Trim() ?? string.Empty, StringComparer.Ordinal))
        {
            throw new DomainValidationException(
                NotificationSettings.Fields.Language,
                $"Language must be one of: {string.Join(", ", NotificationOptions.ShippedLanguages)}.");
        }

        return unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                var existing = await settings.GetForChangeAsync(ct);
                if (existing is null)
                {
                    if (command.Version != 0)
                    {
                        throw ConflictException.ConcurrentChange(Resource);
                    }

                    var created = NotificationSettings.Create(
                        command.Enabled, command.Language!, command.SenderName, command.ReplyTo, command.SmsSenderId, command.AttendeeEmail, command.AttendeeSms);
                    settings.Add(created);
                    await unitOfWork.SaveChangesAsync(ct);
                    return created.ToResponse();
                }

                if (existing.Version != command.Version)
                {
                    throw ConflictException.ConcurrentChange(Resource);
                }

                existing.Update(
                    command.Enabled, command.Language!, command.SenderName, command.ReplyTo, command.SmsSenderId, command.AttendeeEmail, command.AttendeeSms);
                settings.Update(existing);
                settings.SetOriginalVersion(existing, command.Version);
                await unitOfWork.SaveChangesAsync(ct);
                return existing.ToResponse();
            },
            cancellationToken);
    }
}

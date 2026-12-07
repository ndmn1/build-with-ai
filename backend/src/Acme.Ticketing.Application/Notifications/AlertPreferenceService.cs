using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Domain.Notifications;

namespace Acme.Ticketing.Application.Notifications;

/// <summary>The organizer's alert preferences, one per user (feature 012 US4, FR-1219).</summary>
public interface IAlertPreferenceService
{
    Task<PagedResult<AlertPreferenceResponse>> ListAsync(ListAlertPreferencesQuery query, CancellationToken cancellationToken);

    Task<AlertPreferenceResponse> GetAsync(string userId, CancellationToken cancellationToken);

    /// <summary>Creates the user's preference, or replaces it entirely (an omitted address is cleared).</summary>
    Task<AlertPreferencePutResult> PutAsync(PutAlertPreferenceCommand command, CancellationToken cancellationToken);

    Task DeleteAsync(string userId, CancellationToken cancellationToken);
}

public sealed class AlertPreferenceService(IAlertPreferenceRepository preferences, IUnitOfWork unitOfWork) : IAlertPreferenceService
{
    private const string Resource = "alert preference";

    public async Task<PagedResult<AlertPreferenceResponse>> ListAsync(ListAlertPreferencesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return (await preferences.ListAsync(new PageRequest(query.Page, query.PageSize), cancellationToken)).Map(p => p.ToResponse());
    }

    public async Task<AlertPreferenceResponse> GetAsync(string userId, CancellationToken cancellationToken) =>
        (await FindAsync(userId, cancellationToken)).ToResponse();

    /// <summary>
    /// In one transaction: load the user's row → create it (the version must be 0; a racing create loses on the unique index with the
    /// same 409) or check the version (409) and replace everything → save. The domain checks the rules (400) and queues the masked
    /// <c>alert-preference.updated</c> record for the same save.
    /// </summary>
    public Task<AlertPreferencePutResult> PutAsync(PutAlertPreferenceCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var userId = command.UserId?.Trim() ?? string.Empty;
        return unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                var existing = await preferences.GetForChangeAsync(userId, ct);
                if (existing is null)
                {
                    if (command.Version != 0)
                    {
                        throw ConflictException.ConcurrentChange(Resource);
                    }

                    var created = AlertPreference.Create(userId, command.Email, command.Phone, command.Subscriptions);
                    preferences.Add(created);
                    await unitOfWork.SaveChangesAsync(ct);
                    return new AlertPreferencePutResult(created.ToResponse(), Created: true);
                }

                if (existing.Version != command.Version)
                {
                    throw ConflictException.ConcurrentChange(Resource);
                }

                existing.Replace(command.Email, command.Phone, command.Subscriptions);
                preferences.Update(existing);
                preferences.SetOriginalVersion(existing, command.Version);
                await unitOfWork.SaveChangesAsync(ct);
                return new AlertPreferencePutResult(existing.ToResponse(), Created: false);
            },
            cancellationToken);
    }

    /// <summary>Queues <c>alert-preference.deleted</c> and removes the row with its subscriptions in one save; 404 when none.</summary>
    public Task DeleteAsync(string userId, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                var existing = await FindAsync(userId, ct);
                existing.Delete();
                preferences.Remove(existing);
                await unitOfWork.SaveChangesAsync(ct);
            },
            cancellationToken);

    private async Task<AlertPreference> FindAsync(string userId, CancellationToken cancellationToken) =>
        await preferences.GetForChangeAsync(userId?.Trim() ?? string.Empty, cancellationToken)
        ?? throw new NotFoundException($"No alert preference exists for user '{Shorten(userId)}'.");

    private static string Shorten(string? userId) =>
        userId is { Length: > 100 } ? userId[..100] : userId ?? string.Empty;
}

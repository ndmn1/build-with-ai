using System.Text.RegularExpressions;
using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Domain.Notifications;
using Acme.Ticketing.Domain.Orders;
using FluentValidation;

namespace Acme.Ticketing.Api.Contracts.Notifications;

/// <summary>Which channels the attendee's confirmation uses. Both flags are required.</summary>
public sealed record AttendeeConfirmationsRequest(bool? Email, bool? Sms);

/// <summary>
/// Body of <c>PUT /api/v1/notification-settings</c> (contracts/notifications-api.md): replaces every field. <see cref="Version"/> is
/// the version last read, or 0 or absent when none is stored yet. Members are nullable so a missing value is a field error.
/// </summary>
public sealed record UpdateNotificationSettingsRequest(
    bool? Enabled,
    string? Language,
    string? SenderName,
    string? ReplyTo,
    string? SmsSenderId,
    AttendeeConfirmationsRequest? AttendeeConfirmations,
    long? Version);

/// <summary>Field rules of data-model.md <c>notification_settings.*</c>; the domain enforces the same rules again (API-04).</summary>
public sealed partial class UpdateNotificationSettingsRequestValidator : AbstractValidator<UpdateNotificationSettingsRequest>
{
    public UpdateNotificationSettingsRequestValidator()
    {
        RuleFor(r => r.Enabled).NotNull().WithMessage("Enabled is required.");
        RuleFor(r => r.Language)
            .Must(language => !string.IsNullOrWhiteSpace(language) && NotificationOptions.ShippedLanguages.Contains(language.Trim(), StringComparer.Ordinal))
            .WithMessage($"Language must be one of: {string.Join(", ", NotificationOptions.ShippedLanguages)}.");
        RuleFor(r => r.SenderName)
            .Must(name => string.IsNullOrWhiteSpace(name) || (name.Trim().Length <= NotificationSettings.SenderNameMaxLength && !ChannelRules.HasControlCharacters(name.Trim())))
            .WithMessage($"Sender name must be at most {NotificationSettings.SenderNameMaxLength} characters without control characters.");
        RuleFor(r => r.ReplyTo)
            .Must(address => string.IsNullOrWhiteSpace(address) || Order.IsValidEmail(address.Trim()))
            .WithMessage($"Reply-to must be a valid email address of at most {NotificationSettings.ReplyToMaxLength} characters.");
        RuleFor(r => r.SmsSenderId)
            .Must(id => string.IsNullOrWhiteSpace(id) || SmsSenderPattern().IsMatch(id.Trim()))
            .WithMessage("SMS sender id must be 3 to 11 letters or digits and start with a letter.");
        RuleFor(r => r.AttendeeConfirmations).NotNull().WithMessage("Attendee confirmations are required.");
        RuleFor(r => r.AttendeeConfirmations!.Email).NotNull().WithMessage("Attendee confirmations by email must be true or false.")
            .When(r => r.AttendeeConfirmations is not null);
        RuleFor(r => r.AttendeeConfirmations!.Sms).NotNull().WithMessage("Attendee confirmations by SMS must be true or false.")
            .When(r => r.AttendeeConfirmations is not null);
        RuleFor(r => r.Version)
            .Must(version => version is null or >= 0)
            .WithMessage("Version must be 0 or more: send the version you last read, or 0 when none is stored.");
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9]{2,10}$", RegexOptions.CultureInvariant)]
    private static partial Regex SmsSenderPattern();
}

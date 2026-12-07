namespace Acme.Ticketing.Application.Abstractions;

/// <summary>
/// What the Application layer may ask about where it runs, without referencing the hosting package. The Api registers it. Used
/// by settings checks that refuse a relaxed option (unencrypted SMTP) outside a developer machine or the test host.
/// </summary>
public interface IRuntimeEnvironment
{
    /// <summary>True in Development and in the Testing environment of the integration tests.</summary>
    bool AllowsLocalCredentials { get; }
}

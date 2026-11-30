using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Logging;

namespace Acme.Ticketing.Api.Security;

/// <summary>
/// JWT bearer authentication from the configured identity provider (SEC-01, research R23). The handler binds
/// <c>Authentication:Schemes:Bearer</c> itself (authority, audiences, issuer, local keys), so switching
/// provider is a settings change; this adds only what settings can't express.
/// </summary>
public static class AuthenticationSetup
{
    public static IServiceCollection AddApiAuthentication(this IServiceCollection services)
    {
        services.AddOptions<IdentityOptions>().BindConfiguration(IdentityOptions.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<IdentityOptions>, IdentityOptionsValidator>();
        services.AddOptions<JwtBearerSettings>().BindConfiguration(JwtBearerSettings.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<JwtBearerSettings>, JwtBearerSettingsValidator>();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .PostConfigure<IOptions<IdentityOptions>>((jwt, identityOptions) => Configure(jwt, identityOptions.Value));

        // Token contents and keys never reach the logs (SEC-05, FR-125).
        IdentityModelEventSource.ShowPII = false;
        IdentityModelEventSource.LogCompleteSecurityArtifact = false;

        return services;
    }

    private static void Configure(JwtBearerOptions jwt, IdentityOptions identity)
    {
        // Claim names stay as issued (sub, name, tenant_id, role).
        jwt.MapInboundClaims = false;

        // The challenge says only error="invalid_token": the reason a token failed stays on the server.
        jwt.IncludeErrorDetails = false;

        var validation = jwt.TokenValidationParameters;
        validation.NameClaimType = identity.Claims.UserId;
        validation.RoleClaimType = identity.Claims.Roles;
        validation.ClockSkew = TimeSpan.FromSeconds(identity.ClockSkewSeconds);
        validation.ValidateIssuer = true;
        validation.ValidateAudience = true;
        validation.ValidateLifetime = true;
        validation.ValidateIssuerSigningKey = true;
        validation.RequireExpirationTime = true;
        validation.RequireSignedTokens = true;

        var userIdClaim = identity.Claims.UserId;
        jwt.Events ??= new JwtBearerEvents();
        jwt.Events.OnTokenValidated = context =>
        {
            // Without a usable identifier the service can't tell who is calling: not authenticated (401).
            var userId = context.Principal?.FindFirst(userIdClaim)?.Value;
            if (string.IsNullOrWhiteSpace(userId) || userId.Length > IdentityOptions.MaxUserIdLength)
            {
                context.Fail("The credential has no usable user identifier.");
            }

            return Task.CompletedTask;
        };
        jwt.Events.OnChallenge = context =>
        {
            // A sent-but-rejected token gets error="invalid_token" and nothing else; no token gets a bare
            // "Bearer" challenge (RFC 6750 §3.1, research R35).
            if (context.AuthenticateFailure is not null)
            {
                context.Error = "invalid_token";
                context.ErrorDescription = null;
                context.ErrorUri = null;
            }

            return Task.CompletedTask;
        };
    }
}

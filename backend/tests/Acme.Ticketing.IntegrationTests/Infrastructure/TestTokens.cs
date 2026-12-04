using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>
/// Issues JWTs for the API under test with a fixed symmetric key, issuer and audience that
/// <see cref="ApiFactory"/> configures (research R24). Variants produce each kind of credential the service
/// must refuse (contracts/security-http.md "Credential").
/// </summary>
public static class TestTokens
{
    public const string Issuer = "acme-ticketing-tests";

    public const string Audience = "acme-ticketing-api";

    public const string OrganizerAdmin = "organizer-admin";

    public const string EventManager = "event-manager";

    public const string DoorStaff = "door-staff";

    public const string AttendeeRole = "attendee";

    private static readonly byte[] KeyBytes = SHA256.HashData(Encoding.UTF8.GetBytes("acme-ticketing integration test signing key"));

    private static readonly byte[] OtherKeyBytes = SHA256.HashData(Encoding.UTF8.GetBytes("a key the service does not trust"));

    private static readonly JsonWebTokenHandler Handler = new();

    public static SymmetricSecurityKey Key { get; } = new(KeyBytes) { KeyId = "acme-ticketing-tests" };

    /// <summary>The key in the form <c>Authentication:Schemes:Bearer:SigningKeys:0:Value</c> expects.</summary>
    public static string KeyBase64 { get; } = Convert.ToBase64String(KeyBytes);

    /// <summary>A valid token for one user of one organizer.</summary>
    public static string For(string userId, Guid tenantId, IEnumerable<string> roles, string? displayName = null) =>
        Create(new TokenSpec { UserId = userId, TenantIds = [tenantId.ToString()], Roles = [.. roles], DisplayName = displayName });

    /// <summary>
    /// A valid token for attendee number <paramref name="n"/> (subject <c>attendee-&lt;n&gt;</c>, role <c>attendee</c>) of
    /// <paramref name="tenantId"/>, so a test can create any number of distinct buyers.
    /// </summary>
    public static string Attendee(int n, Guid tenantId) => For($"attendee-{n}", tenantId, [AttendeeRole], $"Attendee {n}");

    /// <summary>A valid token for door staff member <paramref name="userId"/> of <paramref name="tenantId"/> (organizer A by default).</summary>
    public static string DoorStaffUser(string userId = "door-1", Guid? tenantId = null, string? displayName = "Dana Door") =>
        For(userId, tenantId ?? ApiFactory.DefaultTenantId, [DoorStaff], displayName);

    /// <summary>A valid token for event manager <paramref name="userId"/> of <paramref name="tenantId"/> (organizer A by default).</summary>
    public static string EventManagerUser(string userId = "manager-1", Guid? tenantId = null, string? displayName = "Mia Manager") =>
        For(userId, tenantId ?? ApiFactory.DefaultTenantId, [EventManager], displayName);

    /// <summary>A valid token for the administrator of another organizer (<paramref name="tenantId"/>), for tenant isolation tests.</summary>
    public static string AdminOf(Guid tenantId, string userId = "other-admin", string? displayName = "Other Admin") =>
        For(userId, tenantId, [OrganizerAdmin], displayName);

    /// <summary>A token built from <paramref name="spec"/>, which can break any rule on purpose.</summary>
    public static string Create(TokenSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var claims = new Dictionary<string, object>();
        if (spec.UserId is not null)
        {
            claims["sub"] = spec.UserId;
        }

        if (spec.DisplayName is not null)
        {
            claims["name"] = spec.DisplayName;
        }

        switch (spec.TenantIds.Count)
        {
            case 0:
                break;
            case 1:
                claims["tenant_id"] = spec.TenantIds[0];
                break;
            default:
                claims["tenant_id"] = spec.TenantIds.ToArray();
                break;
        }

        switch (spec.Roles.Count)
        {
            case 0:
                break;
            case 1:
                claims["role"] = spec.Roles[0];
                break;
            default:
                claims["role"] = spec.Roles.ToArray();
                break;
        }

        foreach (var (name, value) in spec.ExtraClaims)
        {
            claims[name] = value;
        }

        var now = DateTime.UtcNow;
        var expires = now + spec.Lifetime;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = spec.Issuer,
            Audience = spec.Audience,
            Claims = claims,
            IssuedAt = expires < now ? expires.AddMinutes(-5) : now,
            NotBefore = expires < now ? expires.AddMinutes(-5) : now.AddSeconds(-5),
            Expires = expires,
            SigningCredentials = new SigningCredentials(
                spec.WrongSignature ? new SymmetricSecurityKey(OtherKeyBytes) { KeyId = Key.KeyId } : Key,
                SecurityAlgorithms.HmacSha256),
        };
        return Handler.CreateToken(descriptor);
    }

    /// <summary>Default values make a valid <c>organizer-admin</c> token for organizer A.</summary>
    public sealed record TokenSpec
    {
        public string? UserId { get; init; } = "test-admin";

        public string? DisplayName { get; init; } = "Test Admin";

        public IReadOnlyList<string> TenantIds { get; init; } = [ApiFactory.DefaultTenantId.ToString()];

        public IReadOnlyList<string> Roles { get; init; } = [OrganizerAdmin];

        public string Issuer { get; init; } = TestTokens.Issuer;

        public string Audience { get; init; } = TestTokens.Audience;

        public TimeSpan Lifetime { get; init; } = TimeSpan.FromHours(1);

        public bool WrongSignature { get; init; }

        public IReadOnlyDictionary<string, object> ExtraClaims { get; init; } = new Dictionary<string, object>();
    }

    /// <summary>A valid token for <c>test-admin</c> ("Test Admin"), <c>organizer-admin</c> of organizer A.</summary>
    public static string DefaultAdmin() => Create(new TokenSpec());

    public static string Expired() => Create(new TokenSpec { Lifetime = TimeSpan.FromMinutes(-10) });

    public static string WronglySigned() => Create(new TokenSpec { WrongSignature = true });

    public static string WrongIssuer() => Create(new TokenSpec { Issuer = "https://someone-else.example" });

    public static string WrongAudience() => Create(new TokenSpec { Audience = "another-api" });

    public static string WithoutSubject() => Create(new TokenSpec { UserId = null });

    public static string WithSubjectOfLength(int length) => Create(new TokenSpec { UserId = new string('u', length) });

    public static string WithoutTenant() => Create(new TokenSpec { TenantIds = [] });

    public static string WithTenants(params string[] tenantIds) => Create(new TokenSpec { TenantIds = tenantIds });

    public static string WithRoles(params string[] roles) => Create(new TokenSpec { Roles = roles });
}

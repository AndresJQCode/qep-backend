using BuildingBlocks.Domain;

namespace Modules.Notifications.Domain;

/// <summary>A push device that cannot exist: a blank or oversized token, or a platform other than Android.</summary>
public sealed class PushDeviceInvalidException(string message) : DomainException("notifications.push_device.invalid", message);

/// <summary>
/// Spec 2026-11-28 §4.5: one installation of the mobile app bound to one membership (never a user: a person can belong to several
/// tenants). An installation belongs to one membership at a time and a token to one installation. Rows are written by raw SQL
/// (<c>INSERT … ON CONFLICT</c> on <c>installation_id</c>) so <see cref="Create"/> only guards the invariants for the callers and the tests.
/// The token is a credential to push to the device: it is never logged, never printed.
/// </summary>
public sealed class PushDevice
{
    public const string AndroidPlatform = "android";

    public const int PlatformMaxLength = 16;

    public const int TokenMaxLength = 4096;

    /// <summary>Spec §4.5: devices kept per membership; past it the one renewed longest ago is dropped.</summary>
    public const int MaxPerMember = 10;

    /// <summary>FCM treats an Android registration inactive for 270 days as expired (https://firebase.google.com/docs/cloud-messaging/manage-tokens).</summary>
    public const int StaleAfterDays = 270;

    private PushDevice()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid MemberId { get; private set; }

    public Guid InstallationId { get; private set; }

    public string Platform { get; private set; } = string.Empty;

    public string Token { get; private set; } = string.Empty;

    /// <summary>Spec 989: the session that registered the installation last, or <c>null</c> when it is not known (a row from before the
    /// link, or a request without a session). A revoked session cuts the pushes; an unknown one does not.</summary>
    public Guid? SessionId { get; private set; }

    public DateTimeOffset RegisteredAt { get; private set; }

    public DateTimeOffset RenewedAt { get; private set; }

    public static bool IsValidPlatform(string? platform) => string.Equals(platform, AndroidPlatform, StringComparison.Ordinal);

    public static PushDevice Create(
        Guid tenantId, Guid memberId, Guid installationId, string platform, string token, DateTimeOffset now, Guid? sessionId = null)
    {
        if (!IsValidPlatform(platform))
        {
            throw new PushDeviceInvalidException("The platform is not supported.");
        }

        if (string.IsNullOrWhiteSpace(token) || token.Length > TokenMaxLength)
        {
            throw new PushDeviceInvalidException("The token is blank or too long.");
        }

        return new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            MemberId = memberId,
            InstallationId = installationId,
            Platform = platform,
            Token = token,
            SessionId = sessionId,
            RegisteredAt = now,
            RenewedAt = now,
        };
    }

    // Never the token.
    public override string ToString() => $"PushDevice {Id} of member {MemberId} ({Platform})";
}

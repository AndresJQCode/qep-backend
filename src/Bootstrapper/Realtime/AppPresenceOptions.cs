using Bootstrapper.Valkey.Presence;
using Microsoft.Extensions.Options;

namespace Bootstrapper.Realtime;

/// <summary>
/// Spec 2026-12-07 §2.4: section <c>AppPresence</c>. How long a connection's activity mark can go without being renewed before it stops
/// counting as active. Connections that are visible, or that never report, are renewed by the presence heartbeat every 30 s; a hidden one
/// is removed at once. So the threshold does not delay the normal case: it only bounds how long a mistake lasts (a lost write, a pod killed
/// by <c>SIGKILL</c>). 60 s is two heartbeats.
/// </summary>
internal sealed class AppPresenceOptions
{
    public const string SectionName = "AppPresence";

    public int InactivityThresholdSeconds { get; set; } = 60;

    public TimeSpan GetInactivityThreshold() => TimeSpan.FromSeconds(InactivityThresholdSeconds);
}

/// <summary>Fails at startup (<c>ValidateOnStart</c>) unless <c>30 &lt; InactivityThresholdSeconds &lt;= 120</c>: above the heartbeat and not above
/// the key's <c>EXPIRE</c>. The message names the key and never a value.</summary>
internal sealed class AppPresenceOptionsValidator : IValidateOptions<AppPresenceOptions>
{
    public ValidateOptionsResult Validate(string? name, AppPresenceOptions options)
    {
        var seconds = options.InactivityThresholdSeconds;
        var floor = ValkeyPresence.HeartbeatInterval.TotalSeconds;
        var ceiling = ValkeyPresence.KeyTtl.TotalSeconds;
        return seconds > floor && seconds <= ceiling
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(
                $"{AppPresenceOptions.SectionName}:InactivityThresholdSeconds must be greater than {floor:0} (the presence heartbeat) "
                + $"and at most {ceiling:0} (the lifetime of the active key).");
    }
}

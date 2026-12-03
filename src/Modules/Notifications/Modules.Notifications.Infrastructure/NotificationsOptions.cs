using Modules.Notifications.Infrastructure.Channels;

namespace Modules.Notifications.Infrastructure;

// Binding fuertemente tipado de la sección "Notifications" de appsettings, en reemplazo
// de las búsquedas ad-hoc configuration["Notifications:..."]. Los consumidores inyectan
// IOptions<NotificationsOptions>; la validación corre al arrancar
// (ver NotificationsOptionsValidator).
public sealed class NotificationsOptions
{
    public const string SectionName = "Notifications";

    public const string LogProvider = "log";

    public const string InfobipProvider = "infobip";

    // "log" (canal de desarrollo por defecto) o "infobip" (ADR 0018).
    public string EmailProvider { get; init; } = LogProvider;

    // Base de los deep-links de invitación: el email lleva "{InvitationUrl}/{token}",
    // que el frontend resuelve contra GET /api/v1/invitations/{token}.
    public string InvitationUrl { get; init; } = "http://localhost:3002/invitations";

    // Base de los links que no son de una invitación (verificación de correo, restablecer la
    // contraseña): el email lleva "{AppBaseUrl}/<ruta del frontend>?token=...".
    public string AppBaseUrl { get; init; } = "http://localhost:3002";

    public InfobipOptions Infobip { get; init; } = new();

    // Spec 2026-11-22: la campana de avisos.
    public InAppOptions InApp { get; init; } = new();

    // Task-notices spec 2026-11-22 (D-4): the escalation of the assigned-task notices.
    public TaskNoticeOptions TaskNotice { get; init; } = new();

    // Spec WMS 2026-11-28 §4.6: the push to the mobile app.
    public PushOptions Push { get; init; } = new();
}

public sealed class PushOptions
{
    public const string OffProvider = "off";

    public const string LogProvider = "log";

    public const string FcmProvider = "fcm";

    // "off" (default: the deployment never depends on Firebase, and no delivery row is written), "log" (development: it logs ids and
    // sends nothing, refused in Production) or "fcm".
    public string Provider { get; init; } = OffProvider;

    public FcmOptions Fcm { get; init; } = new();
}

public sealed class FcmOptions
{
    // The Firebase project that owns the service account.
    public string ProjectId { get; init; } = string.Empty;

    // The service account's JSON key, as text. A secret: user-secrets locally and the deployment's secret in production; never in the repo.
    public string ServiceAccountJson { get; init; } = string.Empty;
}

public sealed class TaskNoticeOptions
{
    public const int DefaultEscalationAfterMinutes = 30;

    public const int MinEscalationAfterMinutes = 1;

    public const int MaxEscalationAfterMinutes = 1440;

    // Minutes a notification can stay unread before WhatsApp (or email) takes over. One global value, not per tenant.
    public int EscalationAfterMinutes { get; init; } = DefaultEscalationAfterMinutes;
}

public sealed class InAppOptions
{
    public const int MinRetentionDays = 1;

    public const int MaxRetentionDays = 365;

    // Días que se conserva un aviso de la campana (spec D-11); pasados, el worker de retención lo borra.
    public int RetentionDays { get; init; } = 90;
}

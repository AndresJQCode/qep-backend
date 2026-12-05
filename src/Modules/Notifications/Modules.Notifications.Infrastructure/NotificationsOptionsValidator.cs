using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Modules.Notifications.Infrastructure;

// Falla rápido al arrancar (ValidateOnStart) para que una sección Notifications mal
// configurada se detecte en el boot y no en el primer email. Las credenciales de Infobip
// sólo se exigen cuando ese proveedor está seleccionado.
internal sealed class NotificationsOptionsValidator(IHostEnvironment environment)
    : IValidateOptions<NotificationsOptions>
{
    private static readonly string[] KnownProviders =
        [NotificationsOptions.LogProvider, NotificationsOptions.InfobipProvider];

    private static readonly string[] KnownPushProviders =
        [PushOptions.OffProvider, PushOptions.LogProvider, PushOptions.FcmProvider];

    // Spec WMS 2026-11-28 §4.6. "off" is valid everywhere (the deployment must not depend on Firebase existing); "fcm" needs both
    // credentials; "log" sends nothing, so in Production it is the same silent trap as the email "log" channel. A message never echoes
    // the service account JSON.
    private void ValidatePush(PushOptions push, List<string> failures)
    {
        var provider = push.Provider ?? string.Empty;
        if (!KnownPushProviders.Contains(provider, StringComparer.OrdinalIgnoreCase))
        {
            failures.Add("Notifications:Push:Provider is not supported (expected 'off', 'log' or 'fcm').");
            return;
        }

        if (environment.IsProduction() && string.Equals(provider, PushOptions.LogProvider, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add(
                $"Notifications:Push:Provider cannot be '{PushOptions.LogProvider}' in Production: the push is marked as sent "
                + "but nothing leaves the system.");
        }

        if (string.Equals(provider, PushOptions.FcmProvider, StringComparison.OrdinalIgnoreCase))
        {
            // Spec 2026-12-04 (push FCM en producción): una variable que falta en Backend-prod llega como #{NOMBRE}# literal, no
            // vacía. En Production cuenta como ausente: el pod no arranca, en vez de arrancar con el push roto.
            if (string.IsNullOrWhiteSpace(push.Fcm.ProjectId))
            {
                failures.Add("Notifications:Push:Fcm:ProjectId is required when Push:Provider is 'fcm'.");
            }
            else if (environment.IsProduction() && IsUnresolvedPipelineToken(push.Fcm.ProjectId))
            {
                failures.Add(
                    "Notifications:Push:Fcm:ProjectId is an unresolved pipeline token in Production: add "
                    + "NOTIFICATIONS_PUSH_FCM_PROJECT_ID to the Backend-prod group.");
            }

            if (string.IsNullOrWhiteSpace(push.Fcm.ServiceAccountJson))
            {
                failures.Add("Notifications:Push:Fcm:ServiceAccountJson is required when Push:Provider is 'fcm'.");
            }
            else if (environment.IsProduction() && IsUnresolvedPipelineToken(push.Fcm.ServiceAccountJson))
            {
                failures.Add(
                    "Notifications:Push:Fcm:ServiceAccountJson is an unresolved pipeline token in Production: add "
                    + "NOTIFICATIONS_PUSH_FCM_SERVICE_ACCOUNT_JSON to the Backend-prod group.");
            }
        }
    }

    /// <summary>Lo que deja el pipeline cuando la variable no existe: <c>#{NOMBRE}#</c> literal (mismo criterio que
    /// <c>SeedOptions.IsUnreplacedPipelineToken</c>, que vive en Bootstrapper y este módulo no ve).</summary>
    private static bool IsUnresolvedPipelineToken(string value)
    {
        var trimmed = value.Trim();
        return trimmed.Length > 4
            && trimmed.StartsWith("#{", StringComparison.Ordinal)
            && trimmed.EndsWith("}#", StringComparison.Ordinal);
    }

    public ValidateOptionsResult Validate(string? name, NotificationsOptions options)
    {
        var failures = new List<string>();

        // No alcanza con UriKind.Absolute: en Linux, "/invitations" es una ruta de archivo
        // absoluta valida y Uri.TryCreate la acepta como file:///invitations. El esquema
        // tiene que ser http o https, o una URL de sistema de archivos pasa la validacion.
        if (string.IsNullOrWhiteSpace(options.InvitationUrl)
            || !Uri.TryCreate(options.InvitationUrl, UriKind.Absolute, out var invitationUrl)
            || (invitationUrl.Scheme != Uri.UriSchemeHttp
                && invitationUrl.Scheme != Uri.UriSchemeHttps))
        {
            failures.Add("Notifications:InvitationUrl must be an absolute URL.");
        }

        if (string.IsNullOrWhiteSpace(options.AppBaseUrl)
            || !Uri.TryCreate(options.AppBaseUrl, UriKind.Absolute, out var appBaseUrl)
            || (appBaseUrl.Scheme != Uri.UriSchemeHttp
                && appBaseUrl.Scheme != Uri.UriSchemeHttps))
        {
            failures.Add("Notifications:AppBaseUrl must be an absolute URL.");
        }

        if (!KnownProviders.Contains(options.EmailProvider, StringComparer.OrdinalIgnoreCase))
        {
            failures.Add(
                $"Notifications:EmailProvider '{options.EmailProvider}' is not supported "
                + "(expected 'log' or 'infobip').");
        }

        // El canal "log" registra el correo y no lo manda. Fuera de producción ese no-op es el
        // que deja levantar la API y correr las pruebas de integración sin aprovisionar Infobip.
        // En producción es una trampa silenciosa: la invitación se marca entregada, el worker no
        // registra ningún error y el destinatario nunca recibe nada — indistinguible de un envío
        // real. Mismo criterio que QuotationsOptionsValidator con Zenvia: se prefiere que el
        // arranque falle a que el negocio pierda altas sin enterarse.
        if (environment.IsProduction()
            && string.Equals(
                options.EmailProvider,
                NotificationsOptions.LogProvider,
                StringComparison.OrdinalIgnoreCase))
        {
            failures.Add(
                $"Notifications:EmailProvider cannot be '{NotificationsOptions.LogProvider}' in "
                + "Production: the invitation is marked as delivered but no email leaves the "
                + "system.");
        }

        if (string.Equals(
            options.EmailProvider,
            NotificationsOptions.InfobipProvider,
            StringComparison.OrdinalIgnoreCase))
        {
            var infobip = options.Infobip;
            if (string.IsNullOrWhiteSpace(infobip.BaseUrl))
            {
                failures.Add("Notifications:Infobip:BaseUrl is required when EmailProvider is 'infobip'.");
            }

            if (string.IsNullOrWhiteSpace(infobip.ApiKey))
            {
                failures.Add("Notifications:Infobip:ApiKey is required when EmailProvider is 'infobip'.");
            }

            if (string.IsNullOrWhiteSpace(infobip.SenderEmail))
            {
                failures.Add("Notifications:Infobip:SenderEmail is required when EmailProvider is 'infobip'.");
            }
        }

        if (options.InApp.RetentionDays is < InAppOptions.MinRetentionDays or > InAppOptions.MaxRetentionDays)
        {
            failures.Add(
                $"Notifications:InApp:RetentionDays must be between {InAppOptions.MinRetentionDays} and {InAppOptions.MaxRetentionDays}.");
        }

        if (options.TaskNotice.EscalationAfterMinutes
            is < TaskNoticeOptions.MinEscalationAfterMinutes or > TaskNoticeOptions.MaxEscalationAfterMinutes)
        {
            failures.Add(
                "Notifications:TaskNotice:EscalationAfterMinutes must be between "
                + $"{TaskNoticeOptions.MinEscalationAfterMinutes} and {TaskNoticeOptions.MaxEscalationAfterMinutes}.");
        }

        ValidatePush(options.Push, failures);

        return failures.Count > 0
            ? ValidateOptionsResult.Fail(failures)
            : ValidateOptionsResult.Success;
    }
}

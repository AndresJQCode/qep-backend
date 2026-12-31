using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Notifications en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class NotificationsRegistration
{
    /// <summary>Casos de uso y validadores de Notifications, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddNotificationsModule(this IServiceCollection services)
    {
        services.AddScoped<
            IQueryHandler<Modules.Notifications.Application.ListInAppNotificationsQuery, Modules.Notifications.Application.InAppNotificationPageDto>,
            Modules.Notifications.Application.ListInAppNotificationsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Notifications.Application.GetUnreadCountQuery, Modules.Notifications.Application.UnreadCountDto>,
            Modules.Notifications.Application.GetUnreadCountHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Notifications.Application.MarkNotificationReadCommand, Modules.Notifications.Application.InAppNotificationReadDto>,
            Modules.Notifications.Application.MarkNotificationReadHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Notifications.Application.MarkAllNotificationsReadCommand, Modules.Notifications.Application.MarkAllReadResultDto>,
            Modules.Notifications.Application.MarkAllNotificationsReadHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Notifications.Application.DeleteReadNotificationsCommand, Modules.Notifications.Application.DeleteReadResultDto>,
            Modules.Notifications.Application.DeleteReadNotificationsHandler>();
        // Task-notices spec D-2: abrir un ticket lee sus avisos de asignación. El validador lo registra el escaneo de abajo.
        services.AddScoped<
            ICommandHandler<Modules.Notifications.Application.MarkResourceNotificationsReadCommand, Modules.Notifications.Application.MarkResourceReadResultDto>,
            Modules.Notifications.Application.MarkResourceNotificationsReadHandler>();
        // Spec 2026-11-28 §4.5: registro de dispositivos push (sólo sesión). El validador lo registra el escaneo de abajo.
        services.AddScoped<
            ICommandHandler<Modules.Notifications.Application.RegisterPushDeviceCommand, bool>,
            Modules.Notifications.Application.RegisterPushDeviceHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Notifications.Application.UnregisterPushDeviceCommand, bool>,
            Modules.Notifications.Application.UnregisterPushDeviceHandler>();
        services.AddValidatorsFromAssemblyContaining<Modules.Notifications.Application.ListInAppNotificationsValidator>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Notifications: conectan el módulo con otros módulos o con el host, que Notifications no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddNotificationsModuleAdapters(this IServiceCollection services)
    {
        // Spec 2026-11-22: la campana de avisos. Los nombres se resuelven al leer, con la regla de Mensajería.
        services.AddScoped<Modules.Notifications.Application.IInAppNotificationNames, InAppNotificationNames>();
        // Spec 2026-11-22 D-1: the task notice worker asks whether the member has QEP open (the app hub's presence).
        services.AddScoped<Modules.Notifications.Application.ITaskNoticePresence, TaskNoticePresence>();
        // Spec WMS 2026-11-28 §4.6: the push re-checks the membership and the wms module right before sending.
        services.AddScoped<Modules.Notifications.Application.IPushRecipientGate, PushRecipientGate>();
        // Spec 989: a device keeps the id of the session that registered it, and the send asks Identity whether it was revoked.
        services.AddScoped<Modules.Notifications.Application.IPushRegistrationSession, Authentication.HttpPushRegistrationSession>();
        services.AddScoped<Modules.Notifications.Application.IPushDeviceSessions, PushDeviceSessions>();
        // Task-notices spec 2026-11-22 §5.4: the escalation reads the ticket (Support), the recipient (Tenancy, HR, Identity) and sends
        // the WhatsApp template (Messaging) only through these narrow ports.
        services.AddScoped<Modules.Notifications.Application.ITaskNoticeState, TaskNoticeState>();
        services.AddScoped<Modules.Notifications.Application.ITaskNoticeRecipients, TaskNoticeRecipients>();
        services.AddScoped<Modules.Notifications.Application.ITaskNoticeWhatsApp, TaskNoticeWhatsAppSender>();
        // HR birthday notices spec 2026-11-26 §5.3: the WhatsApp digest, through the approved HrBirthdayNotice template of Messaging.
        services.AddScoped<Modules.Notifications.Application.IHrBirthdayWhatsApp, HrBirthdayWhatsAppSender>();
        // The digest names employees: the worker re-checks the manager still holds hr.employee.read right before sending.
        services.AddScoped<Modules.Notifications.Application.IHrBirthdayAccess, HrBirthdayAccess>();
        // Spec 2026-12-22 (tarjeta 641): the bell notice of a milestone by date asks who administers billing (projects.billing.manage).
        services.AddScoped<Modules.Notifications.Application.IProjectBillingNoticeRecipients, ProjectBillingNoticeRecipients>();
        // Tarjetas 812 and 815: the bell notices of one person (the responsible, its hours; the lead of a project quotation) ask whether
        // they can still read it (projects.read, with the Projects module on).
        services.AddScoped<Modules.Notifications.Application.IProjectNoticeRecipients, ProjectNoticeRecipients>();
        // Tarjeta 943: el aviso de la orden aprobada pregunta si quien la creó puede leerla (purchases.order.read, con Compras prendido).
        services.AddScoped<Modules.Notifications.Application.IPurchaseNoticeRecipients, PurchaseNoticeRecipients>();
        return services;
    }
}

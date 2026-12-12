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
}

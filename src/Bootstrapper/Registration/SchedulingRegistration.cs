using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Messaging.Application;
using Modules.Scheduling.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Scheduling en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class SchedulingRegistration
{
    /// <summary>Casos de uso y validadores de Scheduling, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddSchedulingModule(this IServiceCollection services)
    {
        // Scheduling, spec 2026-11-21. A mano y con ruta completa, como Hr: un handler olvidado responde 500.
        services.AddScoped<Modules.Scheduling.Application.SchedulingFirstAccess>();
        services.AddScoped<Modules.Scheduling.Application.ResourceScopeResolver>();
        services.AddScoped<Modules.Scheduling.Application.SchedulingComposer>();
        services.AddScoped<
            IQueryHandler<Modules.Scheduling.Application.GetSetupQuery, Modules.Scheduling.Application.SetupDto>,
            Modules.Scheduling.Application.GetSetupHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Scheduling.Application.ListLocationsQuery, IReadOnlyList<Modules.Scheduling.Application.LocationDto>>,
            Modules.Scheduling.Application.ListLocationsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Scheduling.Application.ListResourcesQuery, IReadOnlyList<Modules.Scheduling.Application.ResourceDto>>,
            Modules.Scheduling.Application.ListResourcesHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Scheduling.Application.ListServicesQuery, IReadOnlyList<Modules.Scheduling.Application.ServiceDto>>,
            Modules.Scheduling.Application.ListServicesHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Scheduling.Application.GetSettingsQuery, Modules.Scheduling.Application.SettingsDto>,
            Modules.Scheduling.Application.GetSettingsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.CreateLocationCommand, Modules.Scheduling.Application.LocationDto>,
            Modules.Scheduling.Application.CreateLocationHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.UpdateLocationCommand, Modules.Scheduling.Application.LocationDto>,
            Modules.Scheduling.Application.UpdateLocationHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.ArchiveLocationCommand, Modules.Scheduling.Application.LocationDto>,
            Modules.Scheduling.Application.ArchiveLocationHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.CreateResourceCommand, Modules.Scheduling.Application.ResourceDto>,
            Modules.Scheduling.Application.CreateResourceHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.UpdateResourceCommand, Modules.Scheduling.Application.ResourceDto>,
            Modules.Scheduling.Application.UpdateResourceHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.ArchiveResourceCommand, Modules.Scheduling.Application.ResourceDto>,
            Modules.Scheduling.Application.ArchiveResourceHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.CreateServiceCommand, Modules.Scheduling.Application.ServiceDto>,
            Modules.Scheduling.Application.CreateServiceHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.UpdateServiceCommand, Modules.Scheduling.Application.ServiceDto>,
            Modules.Scheduling.Application.UpdateServiceHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.ArchiveServiceCommand, Modules.Scheduling.Application.ServiceDto>,
            Modules.Scheduling.Application.ArchiveServiceHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.UpdateSettingsCommand, Modules.Scheduling.Application.SettingsDto>,
            Modules.Scheduling.Application.UpdateSettingsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Scheduling.Application.ListSessionsQuery, IReadOnlyList<Modules.Scheduling.Application.PublishedSessionDto>>,
            Modules.Scheduling.Application.ListSessionsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Scheduling.Application.ListBlocksQuery, IReadOnlyList<Modules.Scheduling.Application.BlockDto>>,
            Modules.Scheduling.Application.ListBlocksHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.CreateBlockCommand, Modules.Scheduling.Application.BlockDto>,
            Modules.Scheduling.Application.CreateBlockHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.UpdateBlockCommand, Modules.Scheduling.Application.BlockDto>,
            Modules.Scheduling.Application.UpdateBlockHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.ArchiveBlockCommand, Modules.Scheduling.Application.BlockDto>,
            Modules.Scheduling.Application.ArchiveBlockHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.PublishSessionCommand, Modules.Scheduling.Application.PublishedSessionDto>,
            Modules.Scheduling.Application.PublishSessionHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.RemovePublishedSessionCommand, Modules.Scheduling.Application.PublishedSessionRemovedResult>,
            Modules.Scheduling.Application.RemovePublishedSessionHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Scheduling.Application.ListClosuresQuery, IReadOnlyList<Modules.Scheduling.Application.ClosureDto>>,
            Modules.Scheduling.Application.ListClosuresHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.CreateClosureCommand, Modules.Scheduling.Application.ClosureDto>,
            Modules.Scheduling.Application.CreateClosureHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.DeleteClosureCommand, Modules.Scheduling.Application.ClosureDeletedResult>,
            Modules.Scheduling.Application.DeleteClosureHandler>();
        services.AddScoped<Modules.Scheduling.Application.AvailabilityLoader>();
        services.AddScoped<Modules.Scheduling.Application.AvailabilitySearch>();
        services.AddScoped<Modules.Scheduling.Application.AppointmentBooking>();
        services.AddScoped<Modules.Scheduling.Application.AppointmentCancellation>();
        services.AddScoped<Modules.Scheduling.Application.AppointmentRescheduling>();
        services.AddScoped<Modules.Scheduling.Application.IChannelScheduling, Modules.Scheduling.Application.ChannelScheduling>();
        services.AddScoped<
            IQueryHandler<Modules.Scheduling.Application.ListAvailabilityQuery, Modules.Scheduling.Application.AvailabilityDto>,
            Modules.Scheduling.Application.ListAvailabilityHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Scheduling.Application.SearchAppointmentCustomersQuery, IReadOnlyList<Modules.Scheduling.Application.AppointmentCustomerDto>>,
            Modules.Scheduling.Application.SearchAppointmentCustomersHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.CreateAppointmentCustomerCommand, Modules.Scheduling.Application.AppointmentCustomerDto>,
            Modules.Scheduling.Application.CreateAppointmentCustomerHandler>();
        services.AddScoped<Modules.Scheduling.Application.AppointmentComposer>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.BookAppointmentCommand, Modules.Scheduling.Application.AppointmentDto>,
            Modules.Scheduling.Application.BookAppointmentHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Scheduling.Application.GetAppointmentQuery, Modules.Scheduling.Application.AppointmentDto>,
            Modules.Scheduling.Application.GetAppointmentHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Scheduling.Application.ListCalendarQuery, Modules.Scheduling.Application.CalendarDto>,
            Modules.Scheduling.Application.ListCalendarHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Scheduling.Application.GetDeskQuery, Modules.Scheduling.Application.DeskDto>,
            Modules.Scheduling.Application.GetDeskHandler>();
        services.AddScoped<Modules.Scheduling.Application.AppointmentTransitions>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.ConfirmAppointmentCommand, Modules.Scheduling.Application.AppointmentDto>,
            Modules.Scheduling.Application.ConfirmAppointmentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.CancelAppointmentCommand, Modules.Scheduling.Application.AppointmentDto>,
            Modules.Scheduling.Application.CancelAppointmentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.MarkAttendedCommand, Modules.Scheduling.Application.AppointmentDto>,
            Modules.Scheduling.Application.MarkAttendedHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.MarkNoShowCommand, Modules.Scheduling.Application.AppointmentDto>,
            Modules.Scheduling.Application.MarkNoShowHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Scheduling.Application.RescheduleAppointmentCommand, Modules.Scheduling.Application.AppointmentDto>,
            Modules.Scheduling.Application.RescheduleAppointmentHandler>();
        // Scheduling: igual que Hr, por ensamblado (SchedulingPermissions es estática y no sirve de argumento de tipo).
        services.AddValidatorsFromAssembly(typeof(SchedulingPermissions).Assembly);
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Scheduling: conectan el módulo con otros módulos o con el host, que Scheduling no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddSchedulingModuleAdapters(this IServiceCollection services)
    {
        // Scheduling: las membresías (el vínculo de un recurso y el alcance de quien no ve todas las agendas) y el nombre del tenant, por sus puertos.
        services.AddScoped<ISchedulingMemberDirectory, SchedulingMemberDirectory>();
        services.AddScoped<ISchedulingTenantDirectory, SchedulingTenantDirectory>();
        // La Agenda busca y da de alta al cliente de la cita por su propio puerto (plan 2026-11-21, corrección 5), calco de IPosCustomerLookup.
        services.AddScoped<ISchedulingCustomerLookup, SchedulingCustomerLookup>();
        // Spec 2026-11-21 (Agenda), D-10: los festivos de las franjas, por puerto y con el adaptador de Bootstrapper (calco del de Soporte).
        services.AddScoped<ISchedulingHolidayCalendar, SchedulingHolidayCalendar>();
        // Plan 2026-11-21, Tarea 12: el recordatorio de cita sale por Mensajería (puerto IAppointmentReminderSender) y el cliente, su teléfono y su
        // consentimiento llegan por ISchedulingReminderRecipients; la Agenda no referencia ni Mensajería ni Clientes.
        services.AddScoped<IAppointmentReminderSender, SchedulingReminderSender>();
        services.AddScoped<ISchedulingReminderRecipients, SchedulingReminderRecipients>();
        // Spec 2026-11-23 §2: el estado de la plantilla de recordatorio de la conexión guardada, por puerto y con adaptador hacia Mensajería.
        services.AddScoped<ISchedulingReminderTemplateStatus, SchedulingReminderTemplateStatus>();
        return services;
    }

    /// <summary>Los permisos de Scheduling, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddSchedulingModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-11-21 (Agenda): con [scheduling], ModuleEntitlementMask quita el permiso al apagar el módulo y el editor de roles no
        // lo ofrece; la API responde un 403 pelado, sin tenancy.module_not_enabled. `agenda.read_all` no concede acciones: sólo amplía
        // sobre qué recursos valen las demás.
        services.AddSingleton(new PermissionDefinition(
            SchedulingPermissions.AppointmentRead,
            "Ver citas",
            "Permite ver el calendario, las citas y los espacios libres de los recursos a los que tiene alcance.",
            "Agenda",
            "low",
            RequiredModules: [ModuleKeys.Scheduling])
        {
            Shape = new("scheduling.appointment", "Citas", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            SchedulingPermissions.AppointmentManage,
            "Gestionar citas",
            "Permite crear, confirmar, reprogramar, cancelar y marcar como asistidas las citas de los recursos a los que tiene alcance.",
            "Agenda",
            "medium",
            RequiredModules: [ModuleKeys.Scheduling])
        {
            Shape = new("scheduling.appointment", "Citas", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            SchedulingPermissions.AvailabilityManage,
            "Gestionar franjas y bloqueos",
            "Permite abrir y cerrar franjas, publicar sesiones y bloquear horas de los recursos a los que tiene alcance.",
            "Agenda",
            "medium",
            RequiredModules: [ModuleKeys.Scheduling])
        {
            Shape = new("scheduling.availability", "Franjas y bloqueos", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            SchedulingPermissions.AgendaReadAll,
            "Ver todas las agendas",
            "Amplía el alcance de los demás permisos de la Agenda a todos los recursos del tenant; sin él, sólo los vinculados a su membresía.",
            "Agenda",
            "medium",
            RequiredModules: [ModuleKeys.Scheduling])
        {
            Shape = new("scheduling.agenda", "Todas las agendas", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            SchedulingPermissions.SettingsManage,
            "Configurar la agenda",
            "Permite crear sedes, recursos y servicios, y cambiar las reglas de reserva y el recordatorio.",
            "Agenda",
            "medium",
            RequiredModules: [ModuleKeys.Scheduling])
        {
            Shape = new("scheduling.settings", "Configuración de la agenda", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Scheduling: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddSchedulingModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddSchedulingModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec 2026-11-21 (Agenda): sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                SchedulingPermissions.AppointmentRead,
                policy => AddPermissionRequirement(policy, SchedulingPermissions.AppointmentRead))
            .AddPolicy(
                SchedulingPermissions.AppointmentManage,
                policy => AddPermissionRequirement(policy, SchedulingPermissions.AppointmentManage))
            .AddPolicy(
                SchedulingPermissions.AvailabilityManage,
                policy => AddPermissionRequirement(policy, SchedulingPermissions.AvailabilityManage))
            .AddPolicy(
                SchedulingPermissions.AgendaReadAll,
                policy => AddPermissionRequirement(policy, SchedulingPermissions.AgendaReadAll))
            .AddPolicy(
                SchedulingPermissions.SettingsManage,
                policy => AddPermissionRequirement(policy, SchedulingPermissions.SettingsManage));
}

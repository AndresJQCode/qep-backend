using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Scheduling.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Scheduling en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class SchedulingRegistration
{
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

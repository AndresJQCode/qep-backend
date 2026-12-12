using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using SupportPermissions = Modules.Support.Application.SupportPermissions;
using SupportPolicies = Modules.Support.Application.SupportPolicies;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Support en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class SupportRegistration
{
    /// <summary>Los permisos de Support, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddSupportModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-11-14 (soporte, C1): con [support], ModuleEntitlementMask quita el permiso al apagar el módulo y el editor de
        // roles no lo ofrece; la API responde un 403 pelado, sin tenancy.module_not_enabled.
        services.AddSingleton(new PermissionDefinition(
            SupportPermissions.Read,
            "Ver tickets de soporte",
            "Permite ver todos los tickets de soporte del tenant, su detalle y su trazabilidad.",
            "Soporte",
            "low",
            RequiredModules: [ModuleKeys.Support])
        {
            Shape = new("support.ticket", "Tickets", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            SupportPermissions.Manage,
            "Gestionar tickets de soporte",
            "Permite crear tickets y cambiar su estado, su responsable, su tipo y su cliente.",
            "Soporte",
            "medium",
            RequiredModules: [ModuleKeys.Support])
        {
            Shape = new("support.ticket", "Tickets", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            SupportPermissions.SettingsManage,
            "Configurar soporte",
            "Permite crear, editar y ordenar los tipos de ticket y fijar cuántos días hábiles antes un ticket está por vencer.",
            "Soporte",
            "medium",
            RequiredModules: [ModuleKeys.Support])
        {
            Shape = new("support.settings", "Configuración de soporte", "manage"),
        });
        // Spec 2026-11-22 (tareas internas, §5.6): riesgo bajo, porque no abre ningún ticket de cliente; con [support],
        // ModuleEntitlementMask lo quita al apagar el módulo.
        services.AddSingleton(new PermissionDefinition(
            SupportPermissions.TaskUse,
            "Usar tareas internas",
            "Permite crear tareas internas y trabajar las propias, las que creaste o te asignaron. No da acceso a los tickets de clientes.",
            "Soporte",
            "low",
            RequiredModules: [ModuleKeys.Support])
        {
            Shape = new("support.task", "Tareas internas", "use"),
        });
        return services;
    }

    /// <summary>Las políticas de Support: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddSupportModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddSupportModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec 2026-11-14 (soporte): sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                SupportPermissions.Read,
                policy => AddPermissionRequirement(policy, SupportPermissions.Read))
            .AddPolicy(
                SupportPermissions.Manage,
                policy => AddPermissionRequirement(policy, SupportPermissions.Manage))
            .AddPolicy(
                SupportPermissions.SettingsManage,
                policy => AddPermissionRequirement(policy, SupportPermissions.SettingsManage))
            // Plan D5: ver tickets acepta leer o gestionar, y D15: leer los ajustes acepta además configurar. Un solo claim con
            // varios valores permitidos; no son permisos, así que no se asignan a roles.
            .AddPolicy(
                SupportPolicies.TicketView,
                policy => AddAnyPermissionRequirement(policy, SupportPermissions.Read, SupportPermissions.Manage))
            .AddPolicy(
                SupportPolicies.SettingsView,
                policy => AddAnyPermissionRequirement(
                    policy, SupportPermissions.Read, SupportPermissions.Manage, SupportPermissions.SettingsManage))
            // Spec 2026-11-22 (tareas internas) §5.6 y plan D10: actuar sobre un ticket y verlo por la puerta; la decisión fina por
            // ticket es de SupportTicketScope. No son permisos, así que no se asignan a roles.
            .AddPolicy(
                SupportPolicies.TicketAct,
                policy => AddAnyPermissionRequirement(policy, SupportPermissions.Manage, SupportPermissions.TaskUse))
            .AddPolicy(
                SupportPolicies.TicketScopedView,
                policy => AddAnyPermissionRequirement(
                    policy, SupportPermissions.Read, SupportPermissions.Manage, SupportPermissions.TaskUse));
}

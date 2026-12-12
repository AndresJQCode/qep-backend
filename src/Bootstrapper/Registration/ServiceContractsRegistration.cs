using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using ServiceContractsPermissions = Modules.ServiceContracts.Application.ServiceContractsPermissions;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo ServiceContracts en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class ServiceContractsRegistration
{
    /// <summary>Los permisos de ServiceContracts, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddServiceContractsModulePermissions(this IServiceCollection services)
    {
        // Spec cobros-recurrentes (owner, 2026-10-29): nunca se muestran opciones ni permisos que el tenant no tiene. Con
        // [billing], ModuleEntitlementMask quita el permiso al apagar el módulo y el editor de roles no lo ofrece; la API
        // responde un 403 pelado, sin tenancy.module_not_enabled (la revisión de ServiceContractsAuthorization queda de respaldo).
        services.AddSingleton(new PermissionDefinition(
            ServiceContractsPermissions.Read,
            "Ver contratos de servicio",
            "Permite ver los contratos de servicio, los cobros por cobrar y los encargados.",
            "Contratos de servicio",
            "low",
            RequiredModules: [ModuleKeys.ServiceContracts])
        {
            Shape = new("billing.service", "Contratos de servicio", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            ServiceContractsPermissions.Manage,
            "Gestionar contratos de servicio",
            "Permite crear y editar contratos, marcar pagos, definir el perfil de cobro, importar y configurar los avisos.",
            "Contratos de servicio",
            "medium",
            RequiredModules: [ModuleKeys.ServiceContracts])
        {
            Shape = new("billing.service", "Contratos de servicio", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de ServiceContracts: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddServiceContractsModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddServiceContractsModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec cobros-recurrentes: sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                ServiceContractsPermissions.Read,
                policy => AddPermissionRequirement(policy, ServiceContractsPermissions.Read))
            .AddPolicy(
                ServiceContractsPermissions.Manage,
                policy => AddPermissionRequirement(policy, ServiceContractsPermissions.Manage));
}

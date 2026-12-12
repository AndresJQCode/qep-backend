using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using LoansPermissions = Modules.Loans.Application.LoansPermissions;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Loans en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class LoansRegistration
{
    /// <summary>Los permisos de Loans, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddLoansModulePermissions(this IServiceCollection services)
    {
        // Spec de préstamos (2026-10-31): nunca se muestran permisos que el tenant no tiene. Con [loans], ModuleEntitlementMask quita el
        // permiso al apagar el módulo y el editor de roles no lo ofrece; la API responde un 403 pelado, sin tenancy.module_not_enabled.
        services.AddSingleton(new PermissionDefinition(
            LoansPermissions.Read,
            "Ver préstamos",
            "Permite ver los préstamos, las cuotas por cobrar y los abonos.",
            "Préstamos",
            "low",
            RequiredModules: [ModuleKeys.Loans])
        {
            Shape = new("loans.loan", "Préstamos", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            LoansPermissions.Manage,
            "Gestionar préstamos",
            "Permite crear y editar préstamos, marcar cuotas como pagadas y registrar abonos a capital.",
            "Préstamos",
            "medium",
            RequiredModules: [ModuleKeys.Loans])
        {
            Shape = new("loans.loan", "Préstamos", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Loans: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddLoansModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddLoansModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec de préstamos: sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                LoansPermissions.Read,
                policy => AddPermissionRequirement(policy, LoansPermissions.Read))
            .AddPolicy(
                LoansPermissions.Manage,
                policy => AddPermissionRequirement(policy, LoansPermissions.Manage));
}

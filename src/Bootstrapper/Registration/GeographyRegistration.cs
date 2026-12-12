using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Geography.Application;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Geography en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class GeographyRegistration
{
    /// <summary>Los permisos de la consola de operador que son de Geography. Van en su tramo del catálogo, entre los de los otros módulos: el orden es el de hoy.</summary>
    internal static IServiceCollection AddGeographyModuleOperatorPermissions(this IServiceCollection services)
    {
        // Spec 2026-10-26 §6: misma categoría y núcleo. Gestionar es "high": un sinónimo corrige pedidos y clientes de todos los
        // tenants.
        services.AddSingleton(new PermissionDefinition(
            GeographyOperatorPermissions.CitiesRead,
            "Ver ciudades sin resolver",
            "Permite ver la bandeja de ciudades sin resolver, los sinónimos y lo que cambiaría al confirmarlos.",
            "Operator",
            "medium",
            RequiredModules: [])
        {
            Shape = new("operator.cities", "Ciudades", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            GeographyOperatorPermissions.CitiesManage,
            "Gestionar sinónimos de ciudades",
            "Permite confirmar, descartar, corregir y borrar sinónimos de ciudades, que corrigen pedidos y clientes de todos los tenants.",
            "Operator",
            "high",
            RequiredModules: [])
        {
            Shape = new("operator.cities", "Ciudades", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Geography: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddGeographyModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddGeographyModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Sin estas dos, RequireAuthorization de la consola de ciudades no resuelve y el síntoma es 500, no 403 (CLAUDE.md).
            .AddPolicy(
                GeographyOperatorPermissions.CitiesRead,
                policy => AddPermissionRequirement(policy, GeographyOperatorPermissions.CitiesRead))
            .AddPolicy(
                GeographyOperatorPermissions.CitiesManage,
                policy => AddPermissionRequirement(policy, GeographyOperatorPermissions.CitiesManage));
}

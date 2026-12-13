using Bootstrapper.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Support.Application;

namespace ArchitectureTests;

/// <summary>
/// Un permiso necesita dos mitades: la <c>PermissionDefinition</c> que el catálogo de roles registra y la política que
/// <c>RequireAuthorization</c> resuelve por nombre. Sin la política, la ruta que la nombra responde 500, no 403: el síntoma no se parece
/// a la causa. Esta prueba amarra la regla y no la forma: no importa en qué archivo del composition root viva cada mitad.
/// </summary>
public sealed class PermissionPolicyCoverageTests
{
    /// <summary>Un permiso registrado que hoy no tiene política propia, con el motivo leído en el código.</summary>
    private static readonly Dictionary<string, string> PermissionsWithoutPolicy = new(StringComparer.Ordinal)
    {
        // Ninguna ruta lo nombra con RequireAuthorization: el acceso a las tareas internas lo piden las políticas SupportPolicies.TicketAct y
        // SupportPolicies.TicketScopedView (que aceptan Manage o TaskUse) y lo decide SupportTicketScope con HasPermission.
        [SupportPermissions.TaskUse] = "sólo entra por SupportPolicies.TicketAct y TicketScopedView, y por SupportTicketScope",
    };

    [Fact]
    public async Task EveryRegisteredPermissionHasItsPolicy()
    {
        var services = CompositionRootTests.BuildPlatformServices();
        using var provider = services.BuildServiceProvider();
        var policies = provider.GetRequiredService<IAuthorizationPolicyProvider>();
        var permissions = provider.GetServices<PermissionDefinition>()
            .Select(definition => definition.Permission)
            .ToArray();
        Assert.NotEmpty(permissions);

        var problems = new List<string>();
        foreach (var permission in permissions.Where(permission => !PermissionsWithoutPolicy.ContainsKey(permission)))
        {
            var policy = await policies.GetPolicyAsync(permission);
            if (policy is null)
            {
                problems.Add($"{permission}: sin política");
                continue;
            }

            var requiresIt = policy.Requirements
                .OfType<ClaimsAuthorizationRequirement>()
                .Any(requirement =>
                    requirement.ClaimType == QepClaimTypes.Permission
                    && requirement.AllowedValues is not null
                    && requirement.AllowedValues.Contains(permission, StringComparer.Ordinal));
            if (!requiresIt)
            {
                problems.Add($"{permission}: su política no exige el claim «{QepClaimTypes.Permission}» con ese valor");
            }
        }

        Assert.True(
            problems.Count == 0,
            "Estos permisos están registrados como PermissionDefinition pero su política no existe o no los exige, así que la ruta que los"
                + " nombra responde 500: " + string.Join("; ", problems));
    }
}

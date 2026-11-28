using BuildingBlocks.Application;
using Modules.Authorization.Domain;
using Modules.Tenancy.Domain;

namespace Modules.Authorization.Application;

/// <summary>
/// Guarda los roles sembrados y la marca de cada tenant ya sembrado. Lo implementa Infrastructure.
/// </summary>
public interface ITenantRoleSeedStore
{
    Task<bool> IsSeededAsync(Guid tenantId, CancellationToken cancellationToken);

    Task<IReadOnlySet<Guid>> SeededTenantIdsAsync(CancellationToken cancellationToken);

    Task<IReadOnlyCollection<string>> RoleKeysAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Las plantillas con módulo que ya se sembraron en el tenant (con o sin su rol todavía).</summary>
    Task<IReadOnlySet<string>> TemplateMarksAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Los tenants que ya tienen la marca de esa plantilla.</summary>
    Task<IReadOnlySet<Guid>> TenantsMarkedForTemplateAsync(string templateKey, CancellationToken cancellationToken);

    /// <summary>
    /// Guarda los roles y las marcas de plantilla juntos. <c>false</c> significa que otra siembra del tenant ganó la carrera.
    /// </summary>
    Task<bool> TrySaveTemplatesAsync(
        Guid tenantId,
        IReadOnlyCollection<Role> roles,
        IReadOnlyCollection<string> templateKeys,
        DateTimeOffset seededAt,
        CancellationToken cancellationToken);

    /// <summary>Guarda los roles y la marca juntos. <c>false</c> significa que otra siembra del tenant ganó la carrera.</summary>
    Task<bool> TrySaveAsync(
        Guid tenantId,
        IReadOnlyCollection<Role> roles,
        DateTimeOffset seededAt,
        CancellationToken cancellationToken);
}

/// <summary>
/// Los tenants que hay que revisar al arrancar. Lo implementa Bootstrapper: Authorization no lee las tablas de Tenancy.
/// </summary>
public interface IRoleSeedTenantSource
{
    /// <summary>Todos los tenants, en cualquier estado.</summary>
    Task<IReadOnlyCollection<Guid>> ListTenantIdsAsync(CancellationToken cancellationToken);

    /// <summary>Los tenants que tienen ese módulo en estado <c>Active</c> (spec 2026-11-28).</summary>
    Task<IReadOnlyCollection<Guid>> ListTenantIdsWithModuleAsync(TenantModuleKey moduleKey, CancellationToken cancellationToken);
}

public interface ITenantRoleSeeder
{
    /// <summary>Siembra el tenant si no tiene la marca. <c>true</c> si esta llamada lo sembró.</summary>
    Task<bool> SeedAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>
    /// Siembra las plantillas cuyo módulo está en <paramref name="activatedModules"/> y que el tenant aún no tiene marcadas
    /// (spec 2026-11-28). <c>true</c> si esta llamada sembró algo.
    /// </summary>
    Task<bool> SeedModuleTemplatesAsync(
        Guid tenantId,
        IReadOnlyCollection<TenantModuleKey> activatedModules,
        CancellationToken cancellationToken);

    /// <summary>
    /// Siembra todo tenant sin marca y, por cada plantilla con módulo, todo tenant con el módulo activo y sin marca de esa
    /// plantilla. Devuelve cuántas siembras hizo. Una falla sube.
    /// </summary>
    Task<int> SeedMissingAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Crea en un tenant los roles de las plantillas, una sola vez (spec 2026-11-25, roles por tenant).
/// </summary>
/// <remarks>
/// La marca es lo que impide revivir un rol borrado o pisar uno editado: con marca no se hace nada. Sin marca se crea
/// cada plantilla cuya clave el tenant no tenga, y la marca se escribe aunque no falte ninguna.
///
/// Las plantillas con <see cref="RoleTemplate.RequiredModule"/> las ignora <see cref="SeedAsync"/>: las siembra
/// <see cref="SeedModuleTemplatesAsync"/> al prender el módulo, con una marca por plantilla. Con marca no se hace nada (ni
/// revive un rol borrado, ni duplica al apagar y prender); sin marca y con un rol de esa clave, sólo se escribe la marca y el rol
/// existente, editado o no, no se toca.
///
/// No sube la versión de acceso del tenant: cada clave resuelve los mismos permisos que antes de la siembra, así que la
/// caché de permisos no sirve nada distinto.
/// </remarks>
public sealed class TenantRoleSeeder(
    IEnumerable<RoleTemplate> templates,
    ITenantRoleSeedStore store,
    IRoleSeedTenantSource tenants,
    IClock clock) : ITenantRoleSeeder
{
    public async Task<bool> SeedAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        if (await store.IsSeededAsync(tenantId, cancellationToken))
        {
            return false;
        }

        var existing = (await store.RoleKeysAsync(tenantId, cancellationToken))
            .ToHashSet(StringComparer.Ordinal);
        var now = clock.UtcNow;
        var roles = templates
            .Where(template => template.RequiredModule is null && !existing.Contains(template.Key))
            .Select(template => Role.Create(
                RoleId.New(),
                tenantId,
                template.Key,
                template.DisplayName,
                template.Description,
                template.Permissions,
                now))
            .ToArray();

        return await store.TrySaveAsync(tenantId, roles, now, cancellationToken);
    }

    public async Task<bool> SeedModuleTemplatesAsync(
        Guid tenantId,
        IReadOnlyCollection<TenantModuleKey> activatedModules,
        CancellationToken cancellationToken)
    {
        var candidates = templates
            .Where(template => template.RequiredModule is { } module && activatedModules.Contains(module))
            .ToArray();
        if (candidates.Length == 0)
        {
            return false;
        }

        var marks = await store.TemplateMarksAsync(tenantId, cancellationToken);
        var pending = candidates.Where(template => !marks.Contains(template.Key)).ToArray();
        if (pending.Length == 0)
        {
            return false;
        }

        var existing = (await store.RoleKeysAsync(tenantId, cancellationToken))
            .ToHashSet(StringComparer.Ordinal);
        var now = clock.UtcNow;
        var roles = pending
            .Where(template => !existing.Contains(template.Key))
            .Select(template => Role.Create(
                RoleId.New(),
                tenantId,
                template.Key,
                template.DisplayName,
                template.Description,
                template.Permissions,
                now))
            .ToArray();

        return await store.TrySaveTemplatesAsync(
            tenantId, roles, pending.Select(template => template.Key).ToArray(), now, cancellationToken);
    }

    public async Task<int> SeedMissingAsync(CancellationToken cancellationToken)
    {
        var seeded = await store.SeededTenantIdsAsync(cancellationToken);
        var count = 0;
        // En serie: el store comparte un DbContext, que no admite dos operaciones a la vez.
        foreach (var tenantId in await tenants.ListTenantIdsAsync(cancellationToken))
        {
            if (!seeded.Contains(tenantId) && await SeedAsync(tenantId, cancellationToken))
            {
                count++;
            }
        }

        // Spec 2026-11-28: reparación de las plantillas con módulo. Cubre a los tenants que ya tenían el módulo prendido
        // cuando llegaron las plantillas y cualquier falla del gancho de activación.
        foreach (var module in templates.Select(template => template.RequiredModule).OfType<TenantModuleKey>().Distinct())
        {
            var moduleTemplates = templates.Where(template => template.RequiredModule == module).ToArray();
            // Una consulta por plantilla, no por tenant: los que ya tienen la marca de todas se saltan.
            var markedForAll = (await store.TenantsMarkedForTemplateAsync(moduleTemplates[0].Key, cancellationToken)).ToHashSet();
            foreach (var template in moduleTemplates.Skip(1))
            {
                markedForAll.IntersectWith(await store.TenantsMarkedForTemplateAsync(template.Key, cancellationToken));
            }

            foreach (var tenantId in await tenants.ListTenantIdsWithModuleAsync(module, cancellationToken))
            {
                if (!markedForAll.Contains(tenantId) && await SeedModuleTemplatesAsync(tenantId, [module], cancellationToken))
                {
                    count++;
                }
            }
        }

        return count;
    }
}

using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Authorization.Domain;

namespace Qep.Testing;

/// <summary>
/// Los permisos que una prueba declara en <c>X-Permissions</c> cuando su cliente concede roles o permisos. Desde el techo de
/// privilegios, quien invita, asigna o define roles tiene que tener lo que concede; el default del stub no cambia.
/// </summary>
internal static class StubPermissions
{
    /// <summary>Todos los del rol <c>admin</c> del build. El stub enmascara por módulos y filtra <c>operator.*</c> como el camino real.</summary>
    public static IReadOnlyCollection<string> Admin(IServiceProvider services) =>
        services.GetRequiredService<IRoleCatalog>().PermissionsFor(SystemRoleKeys.Admin);
}

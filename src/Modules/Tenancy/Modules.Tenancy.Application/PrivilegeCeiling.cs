using BuildingBlocks.Application;

namespace Modules.Tenancy.Application;

/// <summary>
/// El techo de privilegios (spec 2026-12-11, D-1): nadie concede un permiso que no tiene. Se mide con los claims de quien pide,
/// que ya son sus permisos efectivos.
/// </summary>
/// <remarks>
/// La usan los cinco caminos que conceden (invitar, asignar roles, reactivar una membresía, crear y editar un rol) y el catálogo
/// (el campo <c>grantable</c>): una sola regla, para que la pantalla no ofrezca lo que la API rechaza. Pura.
/// </remarks>
public static class PrivilegeCeiling
{
    public const string ExceedsOwnPermissions = "authorization.role.exceeds_own_permissions";

    public static bool IsWithin(IExecutionContext context, IEnumerable<string> granted) =>
        granted.All(context.HasPermission);

    public static void EnsureWithin(IExecutionContext context, IEnumerable<string> granted)
    {
        var missing = granted
            .Where(permission => !context.HasPermission(permission))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (missing.Length > 0)
        {
            throw new RequestForbiddenException(
                ExceedsOwnPermissions,
                $"The subject cannot grant permissions they do not hold: {string.Join(", ", missing)}.");
        }
    }
}

using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Invoicing.Application;

/// <summary>
/// Un permiso de otro módulo que vale lo mismo que uno de Facturación electrónica mientras las rutas y los roles anteriores sigan vivos:
/// quien tiene <see cref="AcceptedToo"/> puede hacer lo que pide <see cref="Permission"/>. El adaptador de Bootstrapper los registra; este
/// módulo no sabe de qué módulo vienen.
/// </summary>
public sealed record InvoicingAccessAlias(string Permission, string AcceptedToo);

/// <summary>Un módulo del tenant que vale lo mismo que <c>invoicing</c> para estos casos de uso: con él prendido, el módulo común no
/// responde <c>tenancy.module_not_enabled</c>.</summary>
public sealed record InvoicingModuleAlias(TenantModuleKey Module);

/// <summary>
/// Lo que acepta la doble capa de autorización de las facturas y las tandas (spec 2026-12-15 facturas y tandas, «El acceso de hoy no se
/// pierde»): el permiso de Facturación electrónica <b>o</b> su alias, y el módulo <c>invoicing</c> <b>o</b> un módulo alias. Un rol que sólo
/// tiene el permiso anterior, o un tenant con sólo el módulo anterior prendido, no pierden el acceso que ya tenían hasta que se retire lo
/// viejo. Sin alias registrados vale sólo lo nuevo.
/// </summary>
public sealed class InvoicingAccess(IEnumerable<InvoicingAccessAlias> permissionAliases, IEnumerable<InvoicingModuleAlias> moduleAliases)
{
    private readonly InvoicingAccessAlias[] _permissions = [.. permissionAliases];
    private readonly TenantModuleKey[] _modules = [TenantModuleKeys.Invoicing, .. moduleAliases.Select(alias => alias.Module)];

    /// <summary>Los módulos que bastan para operar: <c>invoicing</c> y sus alias.</summary>
    public IReadOnlyList<TenantModuleKey> AcceptedModules => _modules;

    /// <summary>El permiso pedido o cualquiera de sus alias.</summary>
    public bool HasPermission(IExecutionContext executionContext, string permission)
    {
        ArgumentNullException.ThrowIfNull(executionContext);
        return executionContext.HasPermission(permission)
            || _permissions.Any(alias => alias.Permission == permission && executionContext.HasPermission(alias.AcceptedToo));
    }

    /// <summary>Todos los permisos que valen por <paramref name="permission"/>: él y sus alias.</summary>
    public IReadOnlyList<string> Accepted(string permission) =>
        [permission, .. _permissions.Where(alias => alias.Permission == permission).Select(alias => alias.AcceptedToo)];
}

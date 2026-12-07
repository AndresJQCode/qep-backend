namespace Modules.Tenancy.Domain;

/// <summary>Las dos listas van en el orden de <see cref="TenantModuleKeys.All"/>.</summary>
/// <param name="ToActivate">Efectivos en el origen que el destino no tiene activos.</param>
/// <param name="AlreadyActive">Efectivos en el origen que el destino ya tiene activos.</param>
public sealed record TenantModuleCopyPlan(
    IReadOnlyList<TenantModuleKey> ToActivate, IReadOnlyList<TenantModuleKey> AlreadyActive);

/// <summary>
/// Spec 2026-12-07 (copiar módulos entre tenants): qué se prende en el destino. Sólo agrega, nunca apaga. Se copia
/// lo efectivo del origen y no lo contratado: es lo que ven sus usuarios, un par roto heredado (D9) no viaja y,
/// como el efectivo está cerrado por dependencias, el lote nunca falla por <c>inconsistent_dependencies</c>. La
/// comparten la vista previa y la copia para que muestren exactamente las mismas claves.
/// </summary>
public static class TenantModuleCopy
{
    /// <summary>El origen va en el cuerpo o en la query, no en la ruta: por eso su ausencia es 422 y no 404.</summary>
    public const string SourceNotFoundCode = "tenancy.modules.copy_source_not_found";

    /// <param name="sourceActive">Claves con fila activa en el origen (contratadas).</param>
    /// <param name="targetActive">Claves con fila activa en el destino.</param>
    public static TenantModuleCopyPlan Plan(
        IEnumerable<TenantModuleKey> sourceActive, IEnumerable<TenantModuleKey> targetActive)
    {
        var effective = TenantModuleSet.FromStored(sourceActive).Effective;
        var active = targetActive.ToHashSet();
        return new TenantModuleCopyPlan(
            effective.Where(key => !active.Contains(key)).ToArray(),
            effective.Where(active.Contains).ToArray());
    }
}

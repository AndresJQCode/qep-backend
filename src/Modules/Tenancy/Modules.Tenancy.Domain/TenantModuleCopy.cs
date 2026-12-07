namespace Modules.Tenancy.Domain;

/// <summary>Las tres listas van en el orden de <see cref="TenantModuleKeys.All"/>.</summary>
/// <param name="ToActivate">Efectivos en el origen que el destino no tiene activos.</param>
/// <param name="ToDeactivate">Activos en el destino, efectivos o no, que el origen no tiene efectivos.</param>
/// <param name="Unchanged">Activos en el destino que se conservan.</param>
public sealed record TenantModuleCopyPlan(
    IReadOnlyList<TenantModuleKey> ToActivate,
    IReadOnlyList<TenantModuleKey> ToDeactivate,
    IReadOnlyList<TenantModuleKey> Unchanged);

/// <summary>
/// Spec 2026-12-07 (copiar módulos entre tenants): espejo. Después de copiar, las claves activas del destino son las
/// <b>efectivas</b> del origen: se prende lo que falta y se apaga lo que sobra (decisión del owner). Se copia lo
/// efectivo y no lo contratado: es lo que ven los usuarios del origen, un par roto heredado (D9) no viaja y, como el
/// efectivo está cerrado por dependencias, ni el lote de activación ni el de apagado que le sigue pueden fallar por
/// <c>inconsistent_dependencies</c>. La comparten la vista previa y la copia para que muestren las mismas claves.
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
        var wanted = effective.ToHashSet();
        var active = targetActive.ToHashSet();
        return new TenantModuleCopyPlan(
            effective.Where(key => !active.Contains(key)).ToArray(),
            TenantModuleKeys.All.Where(key => active.Contains(key) && !wanted.Contains(key)).ToArray(),
            effective.Where(active.Contains).ToArray());
    }
}

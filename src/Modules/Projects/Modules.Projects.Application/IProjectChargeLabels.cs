namespace Modules.Projects.Application;

/// <summary>El proyecto de un cobro y su nombre.</summary>
public sealed record ProjectChargeLabel(Guid ProjectId, string ProjectName);

/// <summary>
/// El proyecto de unos cobros, en lote (tarjeta 757: el 409 de las facturas abiertas de Facturación electrónica).
/// <para>
/// <b>No autoriza nada</b>, a diferencia de lo demás del módulo: quien lo llama ya autorizó su propia operación, y ni la falta de permisos
/// de Proyectos ni el módulo apagado deben convertir su respuesta en un 403 o un 404. Sólo entrega el id y el nombre del proyecto.
/// </para>
/// </summary>
public interface IProjectChargeLabels
{
    /// <summary>Por id de cobro. Un cobro que no es de la empresa no aparece en el resultado.</summary>
    Task<IReadOnlyDictionary<Guid, ProjectChargeLabel>> ListAsync(
        Guid tenantId, IReadOnlyCollection<Guid> chargeIds, CancellationToken cancellationToken);
}

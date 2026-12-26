namespace Modules.Projects.Application;

/// <summary>
/// Lo que Facturación electrónica puede preguntarle y hacerle a un cobro (tarjeta 677), además de leer su foto
/// (<see cref="IProjectChargeInvoicing"/>). Todo exige el permiso de cobros y el módulo: sin ellos 403, y un proyecto o cobro que no está en el
/// tenant, 404.
/// </summary>
public interface IProjectChargeElectronicInvoicing
{
    Task EnsureAccessAsync(ProjectChargeKey key, CancellationToken cancellationToken);

    Task<long> GetVersionAsync(ProjectChargeKey key, CancellationToken cancellationToken);

    /// <summary>Si el cobro sigue confirmado. Sólo lee el cobro: reenviar una factura ya armada no necesita su foto.</summary>
    Task<bool> IsConfirmedAsync(ProjectChargeKey key, CancellationToken cancellationToken);

    /// <summary>Si el cobro lleva esa factura electrónica.</summary>
    Task<bool> IsMarkedAsync(ProjectChargeKey key, string number, CancellationToken cancellationToken);

    /// <summary>Antes de confirmar en el proveedor una anulación: un cobro pagado que la lleva es 422 <c>projects.charge.paid</c>.</summary>
    Task EnsureCanReleaseInvoiceAsync(ProjectChargeKey key, string number, CancellationToken cancellationToken);

    /// <summary>La factura ya existe en el proveedor: el cobro queda facturado, con la fecha del día de <paramref name="issuedAt"/> en la zona de
    /// la empresa. Repetirlo no cambia nada.</summary>
    Task MarkInvoicedAsync(ProjectChargeKey key, string number, DateTimeOffset issuedAt, CancellationToken cancellationToken);

    /// <summary>La factura quedó anulada: el cobro vuelve a cobrable. Si no la lleva, no cambia nada.</summary>
    Task ReleaseInvoiceAsync(ProjectChargeKey key, string number, CancellationToken cancellationToken);
}

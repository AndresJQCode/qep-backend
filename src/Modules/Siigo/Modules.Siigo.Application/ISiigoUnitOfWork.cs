namespace Modules.Siigo.Application;

/// <summary>Guarda la configuración, las facturas y su auditoría en una sola transacción. La implementación traduce los índices
/// únicos por nombre y la concurrencia, en Infrastructure (Application no referencia EF Core ni Npgsql).</summary>
public interface ISiigoUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>Abre una transacción explícita sobre la conexión del módulo; <see cref="SaveChangesAsync"/> se suma a ella. Hace
    /// falta para <see cref="LockOrderAsync"/>.</summary>
    Task<ISiigoTransaction> BeginTransactionAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Spec 2026-11-18 §5.4: <c>pg_advisory_xact_lock(20261119, hashtext('{orderId}'))</c>. Exige una transacción abierta con
    /// <see cref="BeginTransactionAsync"/>: el candado se suelta con ella. Serializa dos «Generar factura» del mismo pedido: el
    /// segundo lee la factura que dejó el primero y no manda otra a Siigo.
    /// <para>
    /// Lo toman cuatro operaciones del mismo pedido: la emisión, el sellado, la resolución y la anulación. En tres de ellas el HTTP a
    /// Siigo corre <b>dentro</b> del candado, a propósito (spec 2026-12-11-siigo-stamp-token-and-lock): <c>POST /v1/customers</c> de
    /// la emisión no lleva <c>Idempotency-Key</c>, el sellado no tiene un reclamo persistido, y la anulación decide y guarda con él lo
    /// que leyó. Sacarlo es un cambio de arquitectura que pide su propio spec.
    /// </para>
    /// <para>
    /// Costo aceptado: mientras dura la llamada (plazo de cada una en <c>SiigoApiClient</c>) la conexión del pool queda ocupada con la
    /// transacción abierta, y otra operación del mismo pedido espera, con el plazo de comando de Npgsql. Pedidos distintos no compiten.
    /// </para>
    /// </summary>
    Task LockOrderAsync(Guid orderId, CancellationToken cancellationToken);

    /// <summary>
    /// Tarjeta 516: toma, <b>compartido</b> y hasta el fin de la transacción, el candado de la asignación de facturación de la empresa
    /// (<c>BuildingBlocks.Infrastructure.InvoicingAssignmentLock</c>). La emisión lo toma después del candado del pedido y <b>antes</b>
    /// de leer con qué conexión factura la empresa, y lo sostiene hasta el commit de sus filas <c>Pending</c>: la reasignación de esa
    /// empresa toma el exclusivo, así que o espera a que la factura esté confirmada (y la ve abierta, 409) o la emisión espera y lee la
    /// conexión nueva. Dos emisiones de la misma empresa no hacen fila entre ellas. Exige una transacción abierta.
    /// <para>
    /// Un camino nuevo que cree filas de <c>siigo.invoices</c> leyendo la asignación de la empresa tiene que tomarlo antes de leerla.
    /// Costo aceptado, como el de <see cref="LockOrderAsync"/>: la reasignación de esa empresa espera a las emisiones en curso (plazo
    /// de comando de Npgsql) mientras Siigo contesta el cliente.
    /// </para>
    /// </summary>
    Task HoldCompanyAssignmentAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken);
}

/// <summary>La clave de dos partes del candado de factura (los namespaces de dos claves están en
/// <see cref="BuildingBlocks.Application.AdvisoryLockNamespaces"/>).</summary>
public static class SiigoInvoiceLock
{
    public const int Namespace = BuildingBlocks.Application.AdvisoryLockNamespaces.SiigoInvoice;

    /// <summary>El texto que entra en <c>hashtext</c>: el uuid como lo formatea Postgres.</summary>
    public static string Key(Guid orderId) => orderId.ToString("D");
}

/// <summary>Se confirma con <see cref="CommitAsync"/>; disponerla sin commit hace rollback, que además suelta los candados que haya
/// tomado.</summary>
public interface ISiigoTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken);
}

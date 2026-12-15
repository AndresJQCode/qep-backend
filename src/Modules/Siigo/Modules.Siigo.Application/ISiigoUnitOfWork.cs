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
}

/// <summary>La clave de dos partes del candado de factura (los namespaces de dos claves están en
/// <see cref="BuildingBlocks.Application.AdvisoryLockNamespaces"/>).</summary>
public static class SiigoInvoiceLock
{
    public const int Namespace = BuildingBlocks.Application.AdvisoryLockNamespaces.OrderInvoice;

    /// <summary>El texto que entra en <c>hashtext</c>: el uuid como lo formatea Postgres.</summary>
    public static string Key(Guid orderId) => orderId.ToString("D");
}

/// <summary>Se confirma con <see cref="CommitAsync"/>; disponerla sin commit hace rollback, que además suelta los candados que haya
/// tomado.</summary>
public interface ISiigoTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken);
}

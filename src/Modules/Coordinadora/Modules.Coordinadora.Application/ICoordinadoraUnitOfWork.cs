namespace Modules.Coordinadora.Application;

/// <summary>Guarda la configuración, las guías y su auditoría en una sola transacción. La implementación traduce los índices únicos por
/// nombre y la concurrencia, en Infrastructure (Application no referencia EF Core ni Npgsql).</summary>
public interface ICoordinadoraUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>Abre una transacción explícita sobre la conexión del módulo; <see cref="SaveChangesAsync"/> se suma a ella. Hace falta para
    /// <see cref="LockOrderAsync"/>.</summary>
    Task<ICoordinadoraTransaction> BeginTransactionAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Spec 2026-11-21 §5.4: <c>pg_advisory_xact_lock(20261121, hashtext('{orderId}'))</c>. Exige una transacción abierta con
    /// <see cref="BeginTransactionAsync"/>: el candado se suelta con ella. Serializa dos «Generar guía» del mismo pedido: el segundo lee la
    /// fila que dejó el primero y no manda otra a Coordinadora.
    /// </summary>
    Task LockOrderAsync(Guid orderId, CancellationToken cancellationToken);
}

/// <summary>La clave de dos partes del candado de guía (los namespaces de dos claves están en
/// <see cref="BuildingBlocks.Application.AdvisoryLockNamespaces"/>).</summary>
public static class CoordinadoraShipmentLock
{
    public const int Namespace = BuildingBlocks.Application.AdvisoryLockNamespaces.CoordinadoraShipment;

    /// <summary>El texto que entra en <c>hashtext</c>: el uuid como lo formatea Postgres.</summary>
    public static string Key(Guid orderId) => orderId.ToString("D");
}

/// <summary>Se confirma con <see cref="CommitAsync"/>; disponerla sin commit hace rollback, que además suelta los candados que haya tomado.</summary>
public interface ICoordinadoraTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken);
}

using Modules.Wms.Domain.Control;

namespace Modules.Wms.Application;

public sealed record AdjustmentPage(IReadOnlyList<Adjustment> Items, int TotalCount);

/// <summary>Lo que otra ficha necesita para nombrar un ajuste: su número y su estado.</summary>
public sealed record AdjustmentRef(string Number, AdjustmentStatus Status);

public interface IAdjustmentRepository
{
    /// <summary>Con sus líneas y rastreado: el agregado cambia de estado.</summary>
    Task<Adjustment?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    /// <summary>Con sus líneas y sin rastreo: para leer antes de abrir la transacción. Con esta lectura no se decide nada; quien va a cambiar
    /// el agregado lo vuelve a pedir con <see cref="GetAsync"/>.</summary>
    Task<Adjustment?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    /// <summary>El número y el estado del ajuste, sin cargar sus líneas ni rastrearlo; <c>null</c> si no existe en el tenant.</summary>
    Task<AdjustmentRef?> FindRefAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    void Add(Adjustment adjustment);

    /// <summary>Cuántos ajustes hay en cada estado de la bodega (todas si es <c>null</c>); sólo los estados que tienen alguno: quien arma
    /// la respuesta completa los ceros. Sin rastreo.</summary>
    Task<IReadOnlyDictionary<AdjustmentStatus, int>> CountByStatusAsync(
        Guid tenantId, Guid? warehouseId, CancellationToken cancellationToken);

    /// <summary>Con sus líneas, sin rastreo, los más recientes primero.</summary>
    Task<AdjustmentPage> ListAsync(
        Guid tenantId, AdjustmentStatus? status, Guid? warehouseId, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary><c>ADJ-{yyyyMMdd}-{NNNN}</c>, consecutivo por tenant y día. Toma un lock bloqueante de transacción antes de contar, así
    /// que dos propuestas simultáneas numeran en serie; exige la transacción de <see cref="IWmsUnitOfWork.BeginTransactionAsync"/> y
    /// el lock vive hasta que ella confirme o se deshaga.</summary>
    Task<string> NextNumberAsync(Guid tenantId, DateOnly today, CancellationToken cancellationToken);

    /// <summary>Los siguientes <paramref name="count"/> números, con un solo lock: <see cref="NextNumberAsync"/> cuenta filas de la
    /// base, así que dos llamadas sin guardar en medio darían el mismo. Exige la misma transacción.</summary>
    Task<IReadOnlyList<string>> NextNumbersAsync(Guid tenantId, DateOnly today, int count, CancellationToken cancellationToken);
}

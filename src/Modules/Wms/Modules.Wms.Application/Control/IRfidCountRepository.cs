using Modules.Wms.Domain.Control;

namespace Modules.Wms.Application;

public interface IRfidCountRepository
{
    void Add(RfidCount count);

    /// <summary>Las membresías (sin repetir) de todo conteo por RFID del tenant con una línea que apunte a ese ajuste, lo haya
    /// propuesto o reutilizado, sin rastreo: ninguna puede aprobarlo (DA-17, DA-47).</summary>
    Task<IReadOnlyList<Guid>> ListCountersOfAdjustmentAsync(Guid tenantId, Guid adjustmentId, CancellationToken cancellationToken);

    /// <summary>Las membresías (sin repetir) de todo conteo por RFID del tenant con una línea que haya dejado o reutilizado esa tarea
    /// <c>Count</c>, sin rastreo: ninguna puede aprobar el ajuste que salga de ella.</summary>
    Task<IReadOnlyList<Guid>> ListCountersOfTaskAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken);

    /// <summary>La estantería de un conteo por RFID del tenant que propuso o reutilizó ese ajuste para un producto <c>Unexpected</c>;
    /// <c>null</c> si ninguno. Si varios apuntan a él, cualquiera de ellos.</summary>
    Task<Guid?> FindRackOfUnexpectedAsync(Guid tenantId, Guid adjustmentId, CancellationToken cancellationToken);
}

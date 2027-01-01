using Modules.Wms.Domain.Control;

namespace Modules.Wms.Application;

public interface IRfidCountRepository
{
    void Add(RfidCount count);

    /// <summary>Las membresías (sin repetir) de todo conteo por RFID del tenant con una línea que apunte a uno de esos ajustes, lo haya
    /// propuesto o reutilizado, o que haya dejado o reutilizado una de esas tareas <c>Count</c>, sin rastreo.</summary>
    Task<IReadOnlyList<Guid>> ListCountersAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> adjustmentIds,
        IReadOnlyCollection<Guid> taskIds,
        CancellationToken cancellationToken);

    /// <summary>La estantería de un conteo por RFID del tenant que propuso o reutilizó ese ajuste para un producto <c>Unexpected</c>;
    /// <c>null</c> si ninguno. Si varios apuntan a él, cualquiera de ellos.</summary>
    Task<Guid?> FindRackOfUnexpectedAsync(Guid tenantId, Guid adjustmentId, CancellationToken cancellationToken);
}

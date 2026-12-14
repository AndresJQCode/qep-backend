using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

/// <summary>Las Solicitudes de los empleados. Todo método lleva el tenant: una lectura nunca cruza de tenant.</summary>
public interface ILeaveRequestRepository
{
    /// <summary>Rastreada: lo que se le haga se guarda con el unit of work. Nulo si no existe en el tenant.</summary>
    Task<LeaveRequest?> FindAsync(Guid tenantId, LeaveRequestId id, CancellationToken cancellationToken);

    /// <summary>Las del empleado en todas sus compañías y en cualquier estado, sin seguimiento.</summary>
    Task<IReadOnlyList<LeaveRequest>> ListByEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken cancellationToken);

    /// <summary>Una página de la bandeja, sin seguimiento, con el total de los que cumplen el filtro.</summary>
    Task<(IReadOnlyList<LeaveRequest> Items, int Total)> SearchAsync(
        LeaveRequestSearch search, CancellationToken cancellationToken);

    /// <summary>Cuántas hay en cada estado; un estado sin ninguna no sale.</summary>
    Task<IReadOnlyDictionary<LeaveRequestStatus, int>> CountByStatusAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Los ids de <paramref name="fileIds"/> que alguna Solicitud del tenant nombra como Soporte, en cualquier estado: una
    /// rechazada o anulada conserva su soporte como registro.</summary>
    Task<IReadOnlySet<Guid>> FindNamedAttachmentsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken);

    void Add(LeaveRequest request);
}

/// <param name="OldestFirst">Verdadero ordena por la fecha en que se pidió, ascendente; falso por el último cambio, descendente.</param>
public sealed record LeaveRequestSearch(
    Guid TenantId, IReadOnlyList<LeaveRequestStatus> Statuses, bool OldestFirst, int Page, int PageSize);

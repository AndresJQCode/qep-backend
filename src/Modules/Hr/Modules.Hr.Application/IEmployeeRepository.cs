using Modules.Hr.Domain;

namespace Modules.Hr.Application;

/// <param name="Active">Los contadores respetan la búsqueda e ignoran estado, vencimiento y empresa.</param>
public sealed record EmployeeListPage(
    IReadOnlyList<Employee> Items,
    int Total,
    int Active,
    int Retired,
    int Deactivated,
    int ExpiringSoon);

public interface IEmployeeRepository
{
    /// <summary>Con contratos, registros y prórrogas, rastreado: lo que se le haga se guarda con el unit of work.</summary>
    Task<Employee?> FindAsync(Guid tenantId, EmployeeId id, CancellationToken cancellationToken);

    /// <summary>La ficha vinculada a la membresía, sin seguimiento y con sus contratos; nula si el tenant no tiene ninguna.</summary>
    Task<Employee?> FindByMemberIdAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);

    void Add(Employee employee);

    void AddRange(IEnumerable<Employee> employees);

    void Remove(Employee employee);

    /// <summary>
    /// <paramref name="companyId"/> filtra por la empresa del contrato <b>vigente</b>: un retirado no tiene empresa en la lista.
    /// <paramref name="expiringSoon"/> es término fijo vigente con fin dentro de 30 días (o ya vencido). Orden: apellido, nombre, id.
    /// </summary>
    Task<EmployeeListPage> ListAsync(
        Guid tenantId,
        string? search,
        EmployeeStatus? status,
        bool expiringSoon,
        Guid? companyId,
        DateOnly today,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    /// <summary>Los números de documento de la lista que ya tiene un empleado del tenant.</summary>
    Task<IReadOnlySet<string>> FindTakenDocumentsAsync(
        Guid tenantId, IReadOnlyCollection<string> documentNumbers, CancellationToken cancellationToken);

    Task<IReadOnlySet<Guid>> ListLinkedMemberIdsAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>
    /// Para nómina: los empleados con <b>algún</b> contrato de <paramref name="companyId"/> que cubre un día de
    /// [<paramref name="periodStart"/>, <paramref name="periodEnd"/>] (<c>start_date ≤ periodEnd</c> y <c>ended_on</c> nulo o
    /// <c>≥ periodStart</c>). Sin seguimiento, con contratos, salarios y cargos. Orden: apellido, nombre, id.
    /// </summary>
    Task<IReadOnlyList<Employee>> ListForPayrollAsync(
        Guid tenantId, Guid companyId, DateOnly periodStart, DateOnly periodEnd, CancellationToken cancellationToken);

    /// <summary>
    /// Los empleados pedidos que son del tenant; un id de otro tenant o inexistente no sale. Sin seguimiento y sin contratos: sirve a
    /// quien sólo necesita los datos del empleado (identidad y pago).
    /// </summary>
    Task<IReadOnlyList<Employee>> ListByIdsAsync(
        Guid tenantId, IReadOnlyCollection<EmployeeId> ids, CancellationToken cancellationToken);
}

namespace Modules.Payroll.Domain;

/// <summary>
/// El saldo inicial de vacaciones de un empleado en una compañía: los días hábiles que tenía disponibles «a la fecha»
/// <see cref="AsOfDate"/>. El disponible no se guarda, se calcula al leer (<see cref="VacationBalanceCalculator"/>). Mientras
/// nunca se guarda no hay fila: la pantalla recibe <c>version: 0</c> y el primer <c>PUT</c> va con <c>If-Match: "0"</c>.
/// </summary>
public sealed class VacationBalance
{
    private VacationBalance()
    {
    }

    public VacationBalanceId Id { get; private set; }

    public Guid TenantId { get; private set; }

    /// <summary>FK real a <c>companies.companies</c>, agregada a mano en la migración (R-19): fija desde que se crea.</summary>
    public Guid CompanyId { get; private set; }

    public Guid EmployeeId { get; private set; }

    public decimal InitialDays { get; private set; }

    public DateOnly AsOfDate { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static VacationBalance Create(
        VacationBalanceId id,
        Guid tenantId,
        Guid companyId,
        Guid employeeId,
        decimal initialDays,
        DateOnly asOfDate,
        DateTimeOffset now) => new()
        {
            Id = id,
            TenantId = tenantId,
            CompanyId = companyId,
            EmployeeId = employeeId,
            InitialDays = initialDays,
            AsOfDate = asOfDate,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };
}

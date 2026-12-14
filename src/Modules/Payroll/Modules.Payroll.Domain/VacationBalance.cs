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

    /// <summary>Tope del saldo que se carga a mano; el disponible calculado puede pasarlo o ser negativo.</summary>
    public const decimal MaxInitialDays = 360m;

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
        DateTimeOffset now)
    {
        Ensure(initialDays);
        return new VacationBalance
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

    public void Update(decimal initialDays, DateOnly asOfDate, DateTimeOffset now)
    {
        Ensure(initialDays);
        InitialDays = initialDays;
        AsOfDate = asOfDate;
        Version++;
        UpdatedAt = now;
    }

    // El validador de la solicitud responde 422 por campo; esto sólo defiende los invariantes.
    private static void Ensure(decimal initialDays)
    {
        if (initialDays < 0m || initialDays > MaxInitialDays || decimal.Round(initialDays, 2) != initialDays)
        {
            throw new ArgumentException(
                "The initial balance goes from 0 to 360 days, with at most 2 decimals.", nameof(initialDays));
        }
    }
}

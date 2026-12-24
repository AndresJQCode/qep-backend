namespace Modules.Projects.Domain;

/// <summary>Quién cumple qué rol en el equipo de un proyecto (spec 2026-12-22, tarjeta 645). Una persona tiene un solo rol por proyecto.</summary>
public sealed record ProjectTeamAssignment(Guid MemberId, Guid RoleId);

/// <summary>La cuenta de cobro de la empresa tal como la eligió quien cobra: banco, número y moneda (tarjeta 650).</summary>
public sealed record ProjectBillingAccount(string BankName, string AccountNumber, string Currency)
{
    /// <summary>Los topes de <c>CompanyBankAccount</c> de Companies, que Proyectos no ve.</summary>
    public const int BankNameMaxLength = 120;

    public const int AccountNumberMaxLength = 32;
}

/// <summary>Los valores que guarda <c>PUT …/billing/settings</c>: el día de corte (<c>null</c> es el último del mes), la empresa, la cuenta, si el
/// proyecto pide prefactura (tarjeta 658) y si exige la orden de compra del cliente para facturar (tarjeta 664). Las dos opciones van sin valor por
/// defecto, para que quien guarde diga qué pasa con ellas.</summary>
public sealed record ProjectBillingChange(
    int? CutDay, Guid? CompanyId, ProjectBillingAccount? Account, bool PreInvoiceEnabled, bool PurchaseOrderRequired);

/// <summary>
/// Una persona del equipo de un proyecto con su rol (<c>ProjectTeam</c>). Sólo <see cref="ProjectBillingSettings"/> la crea. Ni la persona ni el rol
/// son llaves foráneas: el purgador de una empresa borra los roles primero (también el de un pod viejo) y los roles nunca se borran, sólo se
/// archivan. La tarifa no se copia aquí: la cotizada ya está congelada en su fuente y la de la configuración debe seguir a la configuración.
/// </summary>
public sealed class ProjectTeamMember
{
    private ProjectTeamMember()
    {
    }

    public Guid TenantId { get; private set; }

    public Guid ProjectId { get; private set; }

    public Guid MemberId { get; private set; }

    public Guid RoleId { get; private set; }

    internal static ProjectTeamMember Create(Guid tenantId, Guid projectId, Guid memberId, Guid roleId) =>
        new() { TenantId = tenantId, ProjectId = projectId, MemberId = memberId, RoleId = roleId };

    internal bool ChangeRole(Guid roleId)
    {
        if (RoleId == roleId)
        {
            return false;
        }

        RoleId = roleId;
        return true;
    }
}

/// <summary>
/// Los ajustes de cobro de un proyecto (spec 2026-12-22, tarjeta 645): raíz propia fuera de <see cref="Project"/>, como
/// <see cref="ProjectAdvanceWaiver"/> y <see cref="ProjectCharge"/>, para no usar el token de versión del tablero: guardar el equipo no choca con
/// quien mueve historias. Tiene el equipo y, desde la tarjeta 650, el corte cambiado y la empresa que factura, con la misma <see cref="Version"/>. Sin fila la versión
/// es 0 (la convención <c>IfMatchZero</c> de <c>GET …/billing</c>); el primer guardado la deja en 1.
/// </summary>
public sealed class ProjectBillingSettings
{
    /// <summary>Tope de personas en un <c>PUT …/team</c> (hallazgo de seguridad de la revisión de la tarjeta 645; precedente
    /// <c>ProjectRoleCatalog.MaxRoles</c>): sin él, una lista enorme paga un mapa <c>errors</c> enorme y una validación por fila.</summary>
    public const int MaxTeamMembers = 500;

    private readonly List<ProjectTeamMember> _team = [];

    private ProjectBillingSettings()
    {
    }

    public Guid TenantId { get; private set; }

    public Guid ProjectId { get; private set; }

    /// <summary>Token de concurrencia: sube una vez por cada guardado que cambia algo.</summary>
    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public IReadOnlyList<ProjectTeamMember> Team => _team;

    /// <summary>El día de corte cambiado aquí (tarjeta 650); <c>null</c> es «último día del mes». Sólo cuenta con
    /// <see cref="CutDayChangedOn"/>: sin él rige el de la cotización.</summary>
    public int? CutDay { get; private set; }

    /// <summary>Cuándo se cambió el corte; <c>null</c> si nadie lo ha cambiado.</summary>
    public DateOnly? CutDayChangedOn { get; private set; }

    /// <summary>El último corte que de verdad pasó antes del último cambio (<see cref="BillingCutSchedule"/>).</summary>
    public DateOnly? CutBeforeChange { get; private set; }

    /// <summary>El corte anterior a <see cref="CutBeforeChange"/> según el día que regía antes del cambio. <c>null</c> en las filas guardadas
    /// antes de esta columna.</summary>
    public DateOnly? PreviousCutBeforeChange { get; private set; }

    /// <summary>La empresa que factura un proyecto en blanco (tarjeta 650). En un proyecto con cotización siempre <c>null</c>: manda la de la
    /// cotización. Referencia blanda: sin FK, la protege <c>CompanyReferenceLock</c>.</summary>
    public Guid? BillingCompanyId { get; private set; }

    public string? BillingBankName { get; private set; }

    public string? BillingAccountNumber { get; private set; }

    public string? BillingAccountCurrency { get; private set; }

    /// <summary>La cuenta de cobro de <see cref="BillingCompanyId"/>, o <c>null</c>. Se guarda entera o nada: una cuenta no tiene id en la empresa.</summary>
    public ProjectBillingAccount? BillingAccount =>
        BillingBankName is { } bank && BillingAccountNumber is { } number && BillingAccountCurrency is { } currency
            ? new ProjectBillingAccount(bank, number, currency)
            : null;

    /// <summary>Si el proyecto pide prefactura aceptada antes de facturar (tarjeta 658). Nace apagada.</summary>
    public bool PreInvoiceEnabled { get; private set; }

    /// <summary>El proyecto sólo deja facturar un cobro con una orden de compra del cliente vigente (tarjeta 664). Apagada por defecto.</summary>
    public bool PurchaseOrderRequired { get; private set; }

    /// <summary>Ajustes nuevos, en versión 0 y sin equipo. Quien los guarda decide si hay algo que escribir (<see cref="ReplaceTeam"/>).</summary>
    public static ProjectBillingSettings Create(Guid tenantId, Guid projectId, DateTimeOffset now) =>
        new() { TenantId = tenantId, ProjectId = projectId, Version = 0, CreatedAt = now, UpdatedAt = now };

    /// <summary>
    /// Deja el equipo igual a la lista: agrega, cambia el rol en la misma fila y quita. Si no cambia nada devuelve <c>false</c> y no toca nada; si
    /// cambia, sube <see cref="Version"/> una vez (el orden de la lista no cuenta). Quién puede estar y qué roles valen lo decide Application.
    /// </summary>
    public bool ReplaceTeam(IReadOnlyList<ProjectTeamAssignment> members, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(members);

        var wanted = members.ToDictionary(member => member.MemberId, member => member.RoleId);
        var changed = false;

        foreach (var removed in _team.Where(member => !wanted.ContainsKey(member.MemberId)).ToList())
        {
            _team.Remove(removed);
            changed = true;
        }

        foreach (var (memberId, roleId) in wanted)
        {
            var current = _team.FirstOrDefault(member => member.MemberId == memberId);
            if (current is null)
            {
                _team.Add(ProjectTeamMember.Create(TenantId, ProjectId, memberId, roleId));
                changed = true;
            }
            else if (current.ChangeRole(roleId))
            {
                changed = true;
            }
        }

        if (!changed)
        {
            return false;
        }

        Version++;
        UpdatedAt = now;
        return true;
    }

    /// <summary>
    /// Deja el día de corte, la empresa, la cuenta y la opción de prefactura como dice <paramref name="change"/> (tarjeta 650). Se compara contra lo que rige
    /// (<see cref="BillingCutSchedule"/> con <paramref name="quotedCutDay"/>): pedir el mismo día no lo marca como cambiado. Si el día cambia, se
    /// guarda el último corte que de verdad pasó antes de <paramref name="today"/>, para que el nuevo rija desde el siguiente. Sin cambios devuelve
    /// <c>false</c> sin tocar nada; con cambios sube <see cref="Version"/> una vez, la misma del equipo. Qué empresa vale lo decide Application.
    /// </summary>
    public bool ChangeBilling(ProjectBillingChange change, int? quotedCutDay, DateOnly today, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.CutDay is { } day)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(day, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(day, 28);
        }

        var schedule = BillingCutSchedule.Of(quotedCutDay, this);
        var changed = false;
        if (change.CutDay != schedule.CutDay)
        {
            var cutBeforeChange = schedule.LastBefore(today);
            // Con el calendario de antes del cambio: después ya no se puede saber.
            PreviousCutBeforeChange = schedule.LastBefore(cutBeforeChange);
            CutBeforeChange = cutBeforeChange;
            CutDayChangedOn = today;
            CutDay = change.CutDay;
            changed = true;
        }

        if (change.CompanyId != BillingCompanyId || change.Account != BillingAccount)
        {
            BillingCompanyId = change.CompanyId;
            BillingBankName = change.Account?.BankName;
            BillingAccountNumber = change.Account?.AccountNumber;
            BillingAccountCurrency = change.Account?.Currency;
            changed = true;
        }

        if (change.PreInvoiceEnabled != PreInvoiceEnabled)
        {
            PreInvoiceEnabled = change.PreInvoiceEnabled;
            changed = true;
        }

        if (change.PurchaseOrderRequired != PurchaseOrderRequired)
        {
            PurchaseOrderRequired = change.PurchaseOrderRequired;
            changed = true;
        }

        if (!changed)
        {
            return false;
        }

        Version++;
        UpdatedAt = now;
        return true;
    }
}

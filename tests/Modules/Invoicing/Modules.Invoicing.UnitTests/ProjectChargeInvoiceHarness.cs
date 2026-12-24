using Microsoft.Extensions.Logging.Abstractions;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.UnitTests;

/// <summary>Lo que comparten las pruebas de emitir, sellar, resolver, anular y leer la factura de un cobro (tarjeta 677). El cobro, el proveedor
/// y la base son los bordes. Las cifras son las de la mesa 16 de la 676.</summary>
internal sealed class ProjectChargeInvoiceHarness
{
    public static readonly DateTimeOffset Now = new(2026, 12, 23, 15, 0, 0, TimeSpan.Zero);
    public const decimal Total = 1_787_866.67m;

    public Guid TenantId { get; } = Guid.CreateVersion7();
    public Guid ProjectId { get; } = Guid.CreateVersion7();
    public Guid ChargeId { get; } = Guid.CreateVersion7();
    public Guid CompanyId { get; } = Guid.CreateVersion7();
    public Guid ConnectionId { get; } = Guid.CreateVersion7();

    public EventLog Log { get; } = new();
    public FakeProjectCharges Charges { get; } = new();
    public FakeInvoiceRepository Invoices { get; } = new();
    public FakeAssignmentRepository Assignments { get; } = new();
    public FakeUnitOfWork UnitOfWork { get; }
    public FakeAuditPublisher Audit { get; }
    public ScriptedProvider Provider { get; } = new("scripted");
    public IssuerContext Context { get; }

    /// <summary>Las preparaciones que se le pidieron al proveedor, en orden.</summary>
    public List<ProjectChargePreparationRequest> Preparations { get; } = [];

    private readonly bool _isMember;

    public ProjectChargeInvoiceHarness(Guid? contextTenant = null, bool canIssue = true, bool isMember = true)
    {
        UnitOfWork = new FakeUnitOfWork(Log);
        Audit = new FakeAuditPublisher(Log);
        Context = new IssuerContext(contextTenant ?? TenantId, canIssue);
        _isMember = isMember;
        var assignment = CompanyInvoicingProvider.Create(TenantId, CompanyId, Now);
        assignment.Assign("scripted", ConnectionId, Now);
        Assignments.Rows.Add(assignment);
        Charges.Charge = Charge();
        Provider.Refusal = _ => null;
        Provider.Usable = () => { };
        Provider.ProjectPreparation = request =>
        {
            Preparations.Add(request);
            return Ready();
        };
        Provider.Send = _ => new InvoiceSendResult.Created("p-1", "FV-1-123", 1_594_266.67m, null);
    }

    public InvoicingProjectCharge Charge(
        IReadOnlyList<string>? blockers = null, IReadOnlyList<InvoiceMissing>? missing = null, bool withCompany = true) =>
        new(
            ProjectId, ChargeId, 3, "COP", new DateOnly(2026, 12, 23), withCompany ? CompanyId : null, 1_760_000m, 27_866.67m, Total,
            true, true, blockers ?? [],
            missing ?? [.. (blockers ?? []).Select(code => new InvoiceMissing(code, null, null))],
            [new InvoicingChargeLine(Guid.CreateVersion7(), "Horas (Desarrollo)", 1_760_000m, 19, 27_866.67m)],
            [], "Bancolombia", "000-123456",
            new InvoicingBilledParty(
                false, InvoicingPersonType.Juridica, InvoicingIdentificationType.Nit, "900.123.456-7", "Verde Esencial S.A.S.",
                "Calle 10", null, null, "CO", "compras@verde.co", "3109352187", null, false),
            Guid.CreateVersion7(), "Walter Trabajador", "Cobro 12.");

    public static InvoicePreparation.Ready Ready(decimal amount = 1_760_000m) =>
        new(
            [
                new PreparedInvoice(
                    InvoiceKind.ProjectCharge, """{"a":1}""", 1_594_266.67m,
                    [new PreparedPayment(null, "5101", 1_594_266.67m, new DateOnly(2026, 12, 23))],
                    new PreparedInvoiceDetail(
                        [new PreparedInvoiceLine("Horas (Desarrollo)", 1m, amount, 19, 27_866.67m)], [], "Cobro 12.")),
            ],
            OrderVersion: 3);

    /// <summary>Una fila del cobro ya guardada, con su reclamo suelto salvo que la prueba lo tome.</summary>
    public Invoice Seed(Action<Invoice>? change = null)
    {
        var row = Invoice.PendingForProjectCharge(
            Guid.CreateVersion7(), TenantId, "scripted", ConnectionId, ChargeId, """{"a":1}""", 3, Guid.CreateVersion7(), Now,
            InvoiceFixtures.Timings);
        change?.Invoke(row);
        Invoices.Rows.Add(row);
        return row;
    }

    public static void Created(Invoice row) => row.MarkCreated("p-1", "FV-1-123", 1_594_266.67m, null, Now);

    public InvoiceDtoReader Reader => new([Provider], new InvoicingStoredCodes([]));

    public ProjectChargeInvoiceView View => new(Charges, Reader, NullLogger<ProjectChargeInvoiceView>.Instance);

    public IssueProjectChargeInvoiceHandler Issue() => new(
        Context,
        new NoModuleRegistry(),
        InvoicingDoubles.Access(),
        new Membership(_isMember),
        Charges,
        Assignments,
        [Provider],
        Invoices,
        UnitOfWork,
        Audit,
        new FakeClock(Now),
        new ProjectChargeInvoiceReader(Charges, new FakeCompanyDirectory().With(CompanyId, "QCode S.A.S.", "900"), Assignments, [Provider]),
        View,
        NullLogger<IssueProjectChargeInvoiceHandler>.Instance);

    public Task<InvoiceDto> IssueAsync(CancellationToken? cancellationToken = null) => Issue().HandleAsync(
        new IssueProjectChargeInvoiceCommand(TenantId, ProjectId, ChargeId), cancellationToken ?? CancellationToken.None);

    public StampProjectChargeInvoiceHandler Stamp() => new(
        Context, new NoModuleRegistry(), InvoicingDoubles.Access(), new Membership(_isMember), Charges, [Provider], Invoices, UnitOfWork,
        new FakeClock(Now), View);

    public ResolveProjectChargeInvoiceHandler Resolve() => new(
        Context, new NoModuleRegistry(), InvoicingDoubles.Access(), new Membership(_isMember), Charges, Invoices, UnitOfWork, Audit,
        new FakeClock(Now), new ResolveProjectChargeInvoiceValidator(), View,
        NullLogger<ResolveProjectChargeInvoiceHandler>.Instance);

    public ConfirmProjectChargeInvoiceAnnulmentHandler Annulment() => new(
        Context, new NoModuleRegistry(), InvoicingDoubles.Access(), new Membership(_isMember), Charges, Invoices, UnitOfWork, Audit, [Provider],
        new FakeClock(Now), View, NullLogger<ConfirmProjectChargeInvoiceAnnulmentHandler>.Instance);

    public GetProjectChargeInvoicePdfHandler Pdf() =>
        new(Context, new NoModuleRegistry(), InvoicingDoubles.Access(), new Membership(_isMember), Charges, [Provider], Invoices);

    public GetProjectChargeInvoiceHandler Get() =>
        new(Context, new NoModuleRegistry(), InvoicingDoubles.Access(), Charges, Invoices, UnitOfWork, new FakeClock(Now), View);

    public Task<InvoiceDto> StampAsync() => Stamp().HandleAsync(
        new StampProjectChargeInvoiceCommand(TenantId, ProjectId, ChargeId), CancellationToken.None);

    public Task<InvoiceDto> ResolveAsync(string outcome, string? number = null) => Resolve().HandleAsync(
        new ResolveProjectChargeInvoiceCommand(TenantId, ProjectId, ChargeId, outcome, number), CancellationToken.None);

    public Task<InvoiceDto> AnnulAsync() => Annulment().HandleAsync(
        new ConfirmProjectChargeInvoiceAnnulmentCommand(TenantId, ProjectId, ChargeId), CancellationToken.None);

    public Task<InvoicePdfDto> PdfAsync() => Pdf().HandleAsync(
        new GetProjectChargeInvoicePdfQuery(TenantId, ProjectId, ChargeId), CancellationToken.None);

    public Task<ProjectChargeInvoiceStateDto> GetAsync() => Get().HandleAsync(
        new GetProjectChargeInvoiceQuery(TenantId, ProjectId, ChargeId), CancellationToken.None);

    public sealed class Membership(bool isMember = true) : IMembershipDirectory
    {
        public Task<Guid?> FindActiveMembershipIdAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<Guid?>(isMember ? Guid.CreateVersion7() : null);

        public Task<IReadOnlyCollection<string>?> FindActiveRolesAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListMembershipIdsByUserAsync(Guid userId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}

/// <summary>El cobro visto desde Facturación electrónica: es el borde hacia Proyectos.</summary>
internal sealed class FakeProjectCharges : IInvoicingProjectCharges
{
    public InvoicingProjectCharge Charge { get; set; } = null!;

    public int Reads { get; private set; }

    public long Version { get; set; } = 3;

    /// <summary>El número de la factura electrónica que el cobro lleva, o <c>null</c>.</summary>
    public string? MarkedNumber { get; set; }

    public List<(string Number, DateTimeOffset IssuedAt)> Marks { get; } = [];

    public List<string> Releases { get; } = [];

    public Exception? MarkFails { get; set; }

    public Exception? ReleaseFails { get; set; }

    /// <summary>Lo que contesta Proyectos si no deja soltar la factura.</summary>
    public Exception? NotReleasable { get; set; }

    public Exception? Denied { get; set; }

    public Task EnsureAccessAsync(InvoicingProjectChargeKey key, CancellationToken cancellationToken) =>
        Denied is { } denied ? Task.FromException(denied) : Task.CompletedTask;

    /// <summary>Lo que falla al leer la foto del cobro (el proyecto, sus líneas o el cliente), o <c>null</c>.</summary>
    public Exception? GetFails { get; set; }

    public Task<InvoicingProjectCharge> GetAsync(InvoicingProjectChargeKey key, CancellationToken cancellationToken)
    {
        Reads++;
        return GetFails is { } failure ? Task.FromException<InvoicingProjectCharge>(failure) : Task.FromResult(Charge);
    }

    public Task<bool> IsConfirmedAsync(InvoicingProjectChargeKey key, CancellationToken cancellationToken) =>
        Task.FromResult(Charge.IsConfirmed);

    public Exception? VersionFails { get; set; }

    public Task<long> GetVersionAsync(InvoicingProjectChargeKey key, CancellationToken cancellationToken) =>
        VersionFails is { } failure ? Task.FromException<long>(failure) : Task.FromResult(Version);

    public Task<bool> IsMarkedInvoicedAsync(InvoicingProjectChargeKey key, string number, CancellationToken cancellationToken) =>
        Task.FromResult(MarkedNumber == number);

    public Task EnsureCanReleaseInvoiceAsync(InvoicingProjectChargeKey key, string number, CancellationToken cancellationToken) =>
        NotReleasable is { } refusal ? Task.FromException(refusal) : Task.CompletedTask;

    public Task MarkInvoicedAsync(
        InvoicingProjectChargeKey key, string number, DateTimeOffset issuedAt, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (MarkFails is { } failure)
        {
            return Task.FromException(failure);
        }

        Marks.Add((number, issuedAt));
        MarkedNumber = number;
        return Task.CompletedTask;
    }

    public Task ReleaseInvoiceAsync(InvoicingProjectChargeKey key, string number, CancellationToken cancellationToken)
    {
        if (ReleaseFails is { } failure)
        {
            return Task.FromException(failure);
        }

        Releases.Add(number);
        MarkedNumber = null;
        return Task.CompletedTask;
    }
}

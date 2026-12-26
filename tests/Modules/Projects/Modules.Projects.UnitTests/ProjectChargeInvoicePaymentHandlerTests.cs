using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-22 (tarjeta 635), pasos 4 y 5: la factura a mano y el pago de un cobro. El reloj, la auditoría y la base son dobles de
/// borde; los esperados son literales: la siembra de la 631 (Anticipo 4000000, Entrega de Descubrimiento 5000000), la factura <c>FV-1024</c>
/// del 2026-12-20 y el pago del 2026-12-21. Los cobros se marcan por el handler de la 633 y se facturan y pagan por los de esta rebanada.</summary>
public sealed class ProjectChargeInvoicePaymentHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid MemberId = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid Beto = Guid.Parse("01900000-0000-7000-8000-000000000a03");
    private static readonly Guid ClientId = Guid.Parse("01900000-0000-7000-8000-000000000f02");
    private static readonly Guid QuotationId = Guid.Parse("01900000-0000-7000-8000-000000000f01");
    private static readonly Guid AdvanceId = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid DeliveryId = Guid.Parse("01900000-0000-7000-8000-000000000b02");
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly IssuedOn = new(2026, 12, 20);
    private static readonly DateOnly PaidOn = new(2026, 12, 21);
    private static readonly string[] BillingOnly = [ProjectsPermissions.BillingManage];

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsBillingPlanSource _plans = new();
    private readonly FakeProjectChargeRepository _charges = new();
    private readonly FakeProjectChargeNumberGenerator _numbers = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectsMemberDirectory _members = new();
    private readonly FakeProjectChargeElectronicInvoices _electronic = new();

    private static FakeExecutionContext Context() => new(Tenant, BillingOnly);

    private ProjectChargeWriter Writer(IExecutionContext context) => new(
        new FakeClock(Now),
        context,
        _unitOfWork,
        _charges,
        _projects,
        _numbers,
        new FakeTimeEntryRepository(),
        _audit,
        new FakeProjectChargeEventPublisher(),
        new FakeProjectBillingCutMarks(),
        new ProjectsCaller(new FakeMembershipDirectory(MemberId), context),
        TestChargeComposer.Create(_charges, _members, plans: _plans, electronic: _electronic),
        TestChargeComposer.PreInvoices(audit: _audit, context: context),
        TestChargeComposer.Gates(electronic: _electronic),
        TestChargeComposer.PurchaseOrders(_charges, context));

    private ChargeProjectMilestoneHandler MarkHandler()
    {
        var context = Context();
        return new(
            context, new FakeTenantModules(), _projects, new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency("COP"), new FakeProjectAddedMilestoneRepository()), Writer(context));
    }

    private SetProjectChargeInvoiceHandler InvoiceHandler(FakeExecutionContext? context = null)
    {
        context ??= Context();
        return new(context, new FakeTenantModules(), _projects, Writer(context), new SetProjectChargeInvoiceValidator());
    }

    private RemoveProjectChargeInvoiceHandler RemoveInvoiceHandler(FakeExecutionContext? context = null)
    {
        context ??= Context();
        return new(context, new FakeTenantModules(), _projects, Writer(context), new RemoveProjectChargeInvoiceValidator());
    }

    private SetProjectChargePaymentHandler PaymentHandler(FakeExecutionContext? context = null, DateTimeOffset? now = null)
    {
        context ??= Context();
        return new(
            context, new FakeTenantModules(), new FakeTenantClock(now ?? Now), _projects, Writer(context), new SetProjectChargePaymentValidator());
    }

    private RemoveProjectChargePaymentHandler RemovePaymentHandler(FakeExecutionContext? context = null)
    {
        context ??= Context();
        return new(context, new FakeTenantModules(), _projects, Writer(context));
    }

    private Project ProjectWithPlan()
    {
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(
            ProjectBillingMode.Fixed,
            "USD",
            false,
            [
                new ProjectsBillingMilestone(
                    AdvanceId, "Anticipo", ProjectMilestoneTrigger.Approval, null, null, 40m, new ProjectsBillingAmounts(4000000m, 3000000m, 1000000m, 570000m, null)),
                new ProjectsBillingMilestone(
                    DeliveryId, "Entrega de Descubrimiento", ProjectMilestoneTrigger.PhaseDelivery, null, null, null,
                    new ProjectsBillingAmounts(5000000m, 5000000m, 0m, 950000m, null)),
            ],
            null,
            [], null, null, 0);
        var project = Project.CreateFromQuotation(
            Tenant,
            "Portal",
            MemberId,
            new ProjectQuotationOrigin(QuotationId, "COT-0001", ClientId, "Verde Esencial S.A.S."),
            new QuotedScope([], [], string.Empty, string.Empty),
            null,
            DateTimeOffset.UtcNow);
        _projects.Add(project);
        return project;
    }

    private Task<ProjectChargeDto> MarkAsync(Project project, Guid milestoneId = default) =>
        MarkHandler().HandleAsync(
            new ChargeProjectMilestoneCommand(Tenant, project.Id, milestoneId == default ? AdvanceId : milestoneId), CancellationToken.None);

    private Task<ProjectChargeDto> InvoiceAsync(
        Project project, ProjectChargeDto charge, string number = "FV-1024", DateOnly? issuedOn = null) =>
        InvoiceHandler().HandleAsync(
            new SetProjectChargeInvoiceCommand(
                Tenant, project.Id, charge.Id, charge.Version, new SetProjectChargeInvoiceRequest(number, issuedOn ?? IssuedOn)),
            CancellationToken.None);

    // Tarjeta 818: la corrección audita sólo lo que cambió. La factura de partida es FV-1024 del 2026-12-20 y el número se compara normalizado.
    [Theory]
    [InlineData("FV-1025", 20, new[] { "invoiceNumber" })]
    [InlineData("  FV-1024  ", 19, new[] { "invoiceIssuedOn" })]
    [InlineData("FV-1025", 19, new[] { "invoiceNumber", "invoiceIssuedOn" })]
    public async Task CorrectingTheInvoiceAuditsOnlyWhatChanged(string number, int day, string[] expected)
    {
        var project = ProjectWithPlan();
        var invoiced = await InvoiceAsync(project, await MarkAsync(project));
        project.Update(project.Name, Beto, Now);

        await InvoiceAsync(project, invoiced, number, new DateOnly(2026, 12, day));

        Assert.Equal(expected, _audit.ChangedFields[^1]);
    }

    [Fact]
    public async Task InvoicingAChargeShowsItsInvoiceAndIsAudited()
    {
        var project = ProjectWithPlan();
        var marked = await MarkAsync(project);

        var invoiced = await InvoiceAsync(project, marked, "  FV-1024  ");

        Assert.Equal("Invoiced", invoiced.Status);
        Assert.Equal(new ProjectChargeInvoiceDto("FV-1024", IssuedOn), invoiced.Invoice);
        Assert.Null(invoiced.Payment);
        Assert.Equal(2, invoiced.Version);
        Assert.Equal(marked.Id, invoiced.Id);
        Assert.Equal(2, _audit.Entries.Count);
        Assert.Equal((Tenant, "projects.charge.invoice_set", "charge", marked.Id.ToString(), "success"), _audit.Entries[1]);
        // Nombres de campos, nunca el número ni las fechas.
        Assert.Equal(["status", "invoiceNumber", "invoiceIssuedOn", "invoiceSource", "invoicedResponsibleMemberId"], _audit.ChangedFields[1]);
    }

    [Fact]
    public async Task TheManualInvoiceAsksAfterTheLock()
    {
        var project = ProjectWithPlan();
        var marked = await MarkAsync(project);
        var saves = _unitOfWork.Saves;
        _unitOfWork.OnChargeLock = chargeId => _electronic.Live.Add(chargeId);

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() => InvoiceAsync(project, marked));

        Assert.Equal("projects.charge.invoice_electronic", error.Code);
        Assert.Equal([marked.Id], _unitOfWork.LockedCharges);
        Assert.Equal(saves, _unitOfWork.Saves);
    }

    // Tarjeta 817: lo cambian mientras la petición espera el candado; el proyecto que ya cargó el handler sigue con el anterior.
    [Fact]
    public async Task TheManualInvoiceTakesTheResponsibleReadAfterTheLock()
    {
        var project = ProjectWithPlan();
        var marked = await MarkAsync(project);
        _unitOfWork.OnChargeLock = _ =>
        {
            var changed = FakeProjectRepository.Snapshot(project);
            changed.Update(changed.Name, Beto, Now);
            _projects.Stored[0] = changed;
        };

        await InvoiceAsync(project, marked);

        Assert.Equal(Beto, Assert.Single(_charges.Stored).InvoicedResponsibleMemberId);
    }

    [Fact]
    public async Task InvoicingAgainTakesTheNewResponsible()
    {
        var project = ProjectWithPlan();
        var invoiced = await InvoiceAsync(project, await MarkAsync(project));
        project.Update(project.Name, Beto, Now);

        var corrected = await InvoiceAsync(project, invoiced, "FV-1025");
        Assert.Equal(MemberId, Assert.Single(_charges.Stored).InvoicedResponsibleMemberId);
        var confirmed = await RemoveInvoiceHandler().HandleAsync(
            new RemoveProjectChargeInvoiceCommand(
                Tenant, project.Id, corrected.Id, corrected.Version, new RemoveProjectChargeInvoiceRequest("Número mal digitado")),
            CancellationToken.None);
        await InvoiceAsync(project, confirmed, "FV-1026");

        Assert.Equal(Beto, Assert.Single(_charges.Stored).InvoicedResponsibleMemberId);
    }

    [Fact]
    public async Task WritingAndRemovingTheInvoiceAuditTheResponsibleByNameOnly()
    {
        var project = ProjectWithPlan();
        var invoiced = await InvoiceAsync(project, await MarkAsync(project));

        await RemoveInvoiceHandler().HandleAsync(
            new RemoveProjectChargeInvoiceCommand(
                Tenant, project.Id, invoiced.Id, invoiced.Version, new RemoveProjectChargeInvoiceRequest("Motivo")),
            CancellationToken.None);

        Assert.All(_audit.ChangedFields.Skip(1), fields =>
        {
            Assert.Contains("invoicedResponsibleMemberId", fields);
            Assert.DoesNotContain(MemberId.ToString(), fields);
        });
        Assert.Equal(3, _audit.ChangedFields.Count);
    }

    // Tarjeta 753: la anulación que iba en curso confirma mientras el pago espera el candado; las anuladas se preguntan ya con él.
    [Fact]
    public async Task ThePaymentAsksForTheAnnulledInvoiceAfterTheLock()
    {
        var project = ProjectWithPlan();
        var marked = await MarkAsync(project);
        var charge = _charges.Stored.Single();
        charge.MarkInvoicedElectronically("FV-1-123", IssuedOn, Guid.CreateVersion7(), Now);
        var saves = _unitOfWork.Saves;
        _unitOfWork.OnChargeLock = chargeId => _electronic.Annulled[chargeId] = ["FV-1-123"];

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() => PaymentHandler().HandleAsync(
            new SetProjectChargePaymentCommand(
                Tenant, project.Id, marked.Id, charge.Version, new SetProjectChargePaymentRequest(PaidOn, null)),
            CancellationToken.None));

        Assert.Equal("projects.charge.not_invoiced", error.Code);
        Assert.Equal([marked.Id], _unitOfWork.LockedCharges);
        Assert.Equal(saves, _unitOfWork.Saves);
    }

    [Fact]
    public async Task TheSameInvoiceAgainIsNotAudited()
    {
        var project = ProjectWithPlan();
        var invoiced = await InvoiceAsync(project, await MarkAsync(project));
        var savesBefore = _unitOfWork.Saves;

        var again = await InvoiceAsync(project, invoiced);
        var corrected = await InvoiceAsync(project, again, "FV-1025");

        // Repetir los mismos valores responde 200 con la misma versión; corregir el número sube la versión.
        Assert.Equal(2, again.Version);
        Assert.Equal("FV-1025", corrected.Invoice!.Number);
        Assert.Equal(3, corrected.Version);
        // La repetición no guarda ni audita: de las dos llamadas sólo la corrección guarda.
        Assert.Equal(savesBefore + 1, _unitOfWork.Saves);
        Assert.Equal(
            ["projects.charge.created", "projects.charge.invoice_set", "projects.charge.invoice_set"],
            _audit.Entries.Select(entry => entry.Action));
    }

    [Fact]
    public async Task RemovingTheInvoiceLeavesTheChargeConfirmedAndIsAudited()
    {
        var project = ProjectWithPlan();
        var invoiced = await InvoiceAsync(project, await MarkAsync(project));

        var confirmed = await RemoveInvoiceHandler().HandleAsync(
            new RemoveProjectChargeInvoiceCommand(
                Tenant, project.Id, invoiced.Id, invoiced.Version, new RemoveProjectChargeInvoiceRequest("  Número mal digitado  ")),
            CancellationToken.None);

        Assert.Equal("Confirmed", confirmed.Status);
        Assert.Null(confirmed.Invoice);
        Assert.Equal(3, confirmed.Version);
        var stored = Assert.Single(_charges.Stored);
        Assert.Equal("Número mal digitado", stored.InvoiceRemovedReason);
        Assert.Equal(Now, stored.InvoiceRemovedAt);
        Assert.Equal((Tenant, "projects.charge.invoice_removed", "charge", invoiced.Id.ToString(), "success"), _audit.Entries[^1]);
        // El motivo se guarda en el cobro y nunca viaja a la auditoría.
        Assert.DoesNotContain("Número mal digitado", _audit.ChangedFields[^1]);
        Assert.All(_audit.ChangedFields[^1], field => Assert.Matches("^[a-zA-Z]+$", field));
    }

    [Fact]
    public async Task TheInvoiceOfAPaidChargeIsNotRemoved()
    {
        var project = ProjectWithPlan();
        var invoiced = await InvoiceAsync(project, await MarkAsync(project));
        var charge = Assert.Single(_charges.Stored);
        charge.SetPayment(PaidOn, null, new DateOnly(2026, 12, 22), Now);
        var entriesBefore = _audit.Entries.Count;

        var onRemove = await Assert.ThrowsAsync<ProjectsDomainException>(() => RemoveInvoiceHandler().HandleAsync(
            new RemoveProjectChargeInvoiceCommand(
                Tenant, project.Id, charge.Id, charge.Version, new RemoveProjectChargeInvoiceRequest("Número mal digitado")),
            CancellationToken.None));
        var onSet = await Assert.ThrowsAsync<ProjectsDomainException>(() => InvoiceHandler().HandleAsync(
            new SetProjectChargeInvoiceCommand(
                Tenant, project.Id, charge.Id, charge.Version, new SetProjectChargeInvoiceRequest("FV-1025", IssuedOn)),
            CancellationToken.None));

        Assert.Equal("projects.charge.paid", onRemove.Code);
        Assert.Equal("projects.charge.paid", onSet.Code);
        Assert.Equal(ProjectChargeStatus.Paid, charge.Status);
        Assert.Equal("FV-1024", charge.InvoiceNumber);
        Assert.Equal(entriesBefore, _audit.Entries.Count);
        Assert.Equal(invoiced.Id, charge.Id);
    }

    private Task<ProjectChargeDto> PayAsync(Project project, ProjectChargeDto charge, DateOnly? paidOn = null, string? note = null) =>
        PaymentHandler().HandleAsync(
            new SetProjectChargePaymentCommand(
                Tenant, project.Id, charge.Id, charge.Version, new SetProjectChargePaymentRequest(paidOn ?? PaidOn, note)),
            CancellationToken.None);

    [Fact]
    public async Task ThePaymentOfTheAdvanceNeedsItsInvoice()
    {
        var project = ProjectWithPlan();
        var advance = await MarkAsync(project);

        var withoutInvoice = await Assert.ThrowsAsync<ProjectsDomainException>(() => PayAsync(project, advance));
        var paid = await PayAsync(project, await InvoiceAsync(project, advance), note: "  Transferencia  ");

        Assert.Equal("projects.charge.not_invoiced", withoutInvoice.Code);
        Assert.Equal("Paid", paid.Status);
        Assert.Equal(new ProjectChargePaymentDto(PaidOn, "Transferencia"), paid.Payment);
        Assert.Equal(new ProjectChargeInvoiceDto("FV-1024", IssuedOn), paid.Invoice);
        Assert.Equal(3, paid.Version);
        Assert.Equal(
            ["projects.charge.created", "projects.charge.invoice_set", "projects.charge.payment_set"],
            _audit.Entries.Select(entry => entry.Action));
        Assert.Equal((Tenant, "projects.charge.payment_set", "charge", advance.Id.ToString(), "success"), _audit.Entries[^1]);
        // Nombres de campos, nunca la fecha ni la nota.
        Assert.All(_audit.ChangedFields[^1], field => Assert.Matches("^[a-zA-Z]+$", field));
        Assert.DoesNotContain("Transferencia", _audit.ChangedFields[^1]);
    }

    [Fact]
    public async Task TodayIsTheOneOfTheTenant()
    {
        var project = ProjectWithPlan();
        var invoiced = await InvoiceAsync(project, await MarkAsync(project));
        // 2026-12-23T03:00Z son las 22:00 del 22 de diciembre en Bogotá (UTC−5): el 23 todavía es mañana.
        var lateNight = new DateTimeOffset(2026, 12, 23, 3, 0, 0, TimeSpan.Zero);
        SetProjectChargePaymentCommand Command(DateOnly day) =>
            new(Tenant, project.Id, invoiced.Id, invoiced.Version, new SetProjectChargePaymentRequest(day, null));

        var tomorrow = await Assert.ThrowsAsync<ProjectsDomainException>(() =>
            PaymentHandler(now: lateNight).HandleAsync(Command(new DateOnly(2026, 12, 23)), CancellationToken.None));
        var today = await PaymentHandler(now: lateNight).HandleAsync(Command(new DateOnly(2026, 12, 22)), CancellationToken.None);

        Assert.Equal("validation.failed", tomorrow.Code);
        Assert.Equal(["PaidOn"], tomorrow.FieldErrors.Keys);
        Assert.Equal("Paid", today.Status);
        Assert.Equal(new DateOnly(2026, 12, 22), today.Payment!.PaidOn);
    }

    [Fact]
    public async Task RemovingThePaymentLeavesTheChargeInvoicedAndIsAudited()
    {
        var project = ProjectWithPlan();
        var paid = await PayAsync(project, await InvoiceAsync(project, await MarkAsync(project)), note: "Transferencia");

        var invoiced = await RemovePaymentHandler().HandleAsync(
            new RemoveProjectChargePaymentCommand(Tenant, project.Id, paid.Id, paid.Version), CancellationToken.None);
        var again = await RemovePaymentHandler().HandleAsync(
            new RemoveProjectChargePaymentCommand(Tenant, project.Id, invoiced.Id, invoiced.Version), CancellationToken.None);

        Assert.Equal("Invoiced", invoiced.Status);
        Assert.Null(invoiced.Payment);
        Assert.Equal(new ProjectChargeInvoiceDto("FV-1024", IssuedOn), invoiced.Invoice);
        Assert.Equal(4, invoiced.Version);
        // Quitarlo otra vez responde 200 sin cambios: ni versión nueva ni auditoría.
        Assert.Equal(4, again.Version);
        Assert.Equal("Invoiced", again.Status);
        Assert.Equal(
            ["projects.charge.created", "projects.charge.invoice_set", "projects.charge.payment_set", "projects.charge.payment_removed"],
            _audit.Entries.Select(entry => entry.Action));
        Assert.All(_audit.ChangedFields[^1], field => Assert.Matches("^[a-zA-Z]+$", field));
    }

    // Tarjeta 655: un anticipo que otro cobro vigente ya descontó no pierde su pago; el rechazo no guarda ni audita.
    [Fact]
    public async Task ARejectedRemovalIsNotAudited()
    {
        var project = ProjectWithPlan();
        var paid = await PayAsync(project, await InvoiceAsync(project, await MarkAsync(project)));
        _charges.Stored.Add(TestCharges.Discounting(Tenant, project.Id, 9, "USD", paid.Id, 100m));
        var savesBefore = _unitOfWork.Saves;
        var entriesBefore = _audit.Entries.Count;

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() => RemovePaymentHandler().HandleAsync(
            new RemoveProjectChargePaymentCommand(Tenant, project.Id, paid.Id, paid.Version), CancellationToken.None));

        Assert.Equal("projects.charge.advance_applied", error.Code);
        Assert.Equal((savesBefore, entriesBefore), (_unitOfWork.Saves, _audit.Entries.Count));
        var stored = Assert.Single(_charges.Stored, charge => charge.Id == paid.Id);
        Assert.Equal((ProjectChargeStatus.Paid, paid.Version), (stored.Status, stored.Version));
    }

    // Tarjeta 655: entre leer los cobros y buscar el anticipo otra petición confirma un descuento. Quien adivine la versión nueva no puede quitar
    // el pago con la lista vieja, que todavía no ve el cobro que lo descuenta.
    [Fact]
    public async Task ADiscountConfirmedBetweenTheTwoReadsIsAConflict()
    {
        var project = ProjectWithPlan();
        var paid = await PayAsync(project, await InvoiceAsync(project, await MarkAsync(project)));
        var advance = Assert.Single(_charges.Stored);
        _charges.AfterList = () =>
        {
            _charges.Stored.Add(TestCharges.Discounting(Tenant, project.Id, 9, "USD", advance.Id, 100m));
            advance.HoldAsAdvance(Now);
        };
        var savesBefore = _unitOfWork.Saves;
        var entriesBefore = _audit.Entries.Count;

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() => RemovePaymentHandler().HandleAsync(
            new RemoveProjectChargePaymentCommand(Tenant, project.Id, paid.Id, paid.Version + 1), CancellationToken.None));

        Assert.Equal("concurrency.conflict", error.Code);
        Assert.Equal((savesBefore, entriesBefore), (_unitOfWork.Saves, _audit.Entries.Count));
        Assert.Equal(ProjectChargeStatus.Paid, advance.Status);
    }

    [Fact]
    public async Task AStaleVersionIsAConflictInTheFourCommands()
    {
        var project = ProjectWithPlan();
        var invoiced = await InvoiceAsync(project, await MarkAsync(project));
        var stale = invoiced.Version + 1;
        var entriesBefore = _audit.Entries.Count;

        var errors = new List<RequestConcurrencyException>
        {
            await Assert.ThrowsAsync<RequestConcurrencyException>(() => InvoiceHandler().HandleAsync(
                new SetProjectChargeInvoiceCommand(Tenant, project.Id, invoiced.Id, stale, new SetProjectChargeInvoiceRequest("FV-1025", IssuedOn)),
                CancellationToken.None)),
            await Assert.ThrowsAsync<RequestConcurrencyException>(() => RemoveInvoiceHandler().HandleAsync(
                new RemoveProjectChargeInvoiceCommand(Tenant, project.Id, invoiced.Id, stale, new RemoveProjectChargeInvoiceRequest("Motivo")),
                CancellationToken.None)),
            await Assert.ThrowsAsync<RequestConcurrencyException>(() => PaymentHandler().HandleAsync(
                new SetProjectChargePaymentCommand(Tenant, project.Id, invoiced.Id, stale, new SetProjectChargePaymentRequest(PaidOn, null)),
                CancellationToken.None)),
            await Assert.ThrowsAsync<RequestConcurrencyException>(() => RemovePaymentHandler().HandleAsync(
                new RemoveProjectChargePaymentCommand(Tenant, project.Id, invoiced.Id, stale), CancellationToken.None)),
        };

        Assert.All(errors, error => Assert.Equal("concurrency.conflict", error.Code));
        var charge = Assert.Single(_charges.Stored);
        Assert.Equal(ProjectChargeStatus.Invoiced, charge.Status);
        Assert.Equal("FV-1024", charge.InvoiceNumber);
        Assert.Equal(2, charge.Version);
        Assert.Equal(entriesBefore, _audit.Entries.Count);
    }

    [Fact]
    public async Task AChargeOfAnotherProjectIsNotFoundInTheFourCommands()
    {
        var project = ProjectWithPlan();
        var other = Project.CreateBlank(Tenant, "Mantenimiento", MemberId, ClientId, "Verde Esencial S.A.S.", DateTimeOffset.UtcNow);
        _projects.Add(other);
        var charge = await MarkAsync(project);
        var unknown = Guid.CreateVersion7();

        var errors = new List<ResourceNotFoundException>
        {
            await Assert.ThrowsAsync<ResourceNotFoundException>(() => InvoiceHandler().HandleAsync(
                new SetProjectChargeInvoiceCommand(Tenant, other.Id, charge.Id, 1, new SetProjectChargeInvoiceRequest("FV-1024", IssuedOn)),
                CancellationToken.None)),
            await Assert.ThrowsAsync<ResourceNotFoundException>(() => RemoveInvoiceHandler().HandleAsync(
                new RemoveProjectChargeInvoiceCommand(Tenant, project.Id, unknown, 1, new RemoveProjectChargeInvoiceRequest("Motivo")),
                CancellationToken.None)),
            await Assert.ThrowsAsync<ResourceNotFoundException>(() => PaymentHandler().HandleAsync(
                new SetProjectChargePaymentCommand(Tenant, other.Id, charge.Id, 1, new SetProjectChargePaymentRequest(PaidOn, null)),
                CancellationToken.None)),
            await Assert.ThrowsAsync<ResourceNotFoundException>(() => RemovePaymentHandler().HandleAsync(
                new RemoveProjectChargePaymentCommand(Tenant, project.Id, unknown, 1), CancellationToken.None)),
        };

        Assert.All(errors, error => Assert.Equal("projects.charge.not_found", error.Code));
        Assert.Equal(ProjectChargeStatus.Confirmed, Assert.Single(_charges.Stored).Status);
    }

    [Fact]
    public async Task WithoutBillingManageOrInAnotherTenantNothingChanges()
    {
        var project = ProjectWithPlan();
        var charge = await MarkAsync(project);
        var noPermission = new FakeExecutionContext(Tenant, ProjectsPermissions.Read, ProjectsPermissions.Manage, ProjectsPermissions.Work);
        var otherTenant = new FakeExecutionContext(Guid.Parse("01900000-0000-7000-8000-0000000000ff"), ProjectsPermissions.BillingManage);
        var invoice = new SetProjectChargeInvoiceRequest("FV-1024", IssuedOn);
        var remove = new RemoveProjectChargeInvoiceRequest("Motivo");
        var payment = new SetProjectChargePaymentRequest(PaidOn, null);
        var entriesBefore = _audit.Entries.Count;
        var results = new List<RequestForbiddenException>();

        foreach (var context in new[] { noPermission, otherTenant })
        {
            results.Add(await Assert.ThrowsAsync<RequestForbiddenException>(() => InvoiceHandler(context).HandleAsync(
                new SetProjectChargeInvoiceCommand(Tenant, project.Id, charge.Id, 1, invoice), CancellationToken.None)));
            results.Add(await Assert.ThrowsAsync<RequestForbiddenException>(() => RemoveInvoiceHandler(context).HandleAsync(
                new RemoveProjectChargeInvoiceCommand(Tenant, project.Id, charge.Id, 1, remove), CancellationToken.None)));
            results.Add(await Assert.ThrowsAsync<RequestForbiddenException>(() => PaymentHandler(context).HandleAsync(
                new SetProjectChargePaymentCommand(Tenant, project.Id, charge.Id, 1, payment), CancellationToken.None)));
            results.Add(await Assert.ThrowsAsync<RequestForbiddenException>(() => RemovePaymentHandler(context).HandleAsync(
                new RemoveProjectChargePaymentCommand(Tenant, project.Id, charge.Id, 1), CancellationToken.None)));
        }

        Assert.Equal(8, results.Count);
        Assert.All(results, error => Assert.Equal("authorization.denied", error.Code));
        Assert.Equal(ProjectChargeStatus.Confirmed, Assert.Single(_charges.Stored).Status);
        Assert.Equal(entriesBefore, _audit.Entries.Count);
    }

    [Fact]
    public async Task APausedProjectCanBeInvoicedAndPaid()
    {
        var project = ProjectWithPlan();
        var marked = await MarkAsync(project);
        project.Pause(MemberId, Now);
        var versionBefore = project.Version;

        var paid = await PayAsync(project, await InvoiceAsync(project, marked));

        Assert.Equal("Paid", paid.Status);
        Assert.Equal(ProjectStatus.Paused, project.Status);
        Assert.Equal(versionBefore, project.Version);
    }
}

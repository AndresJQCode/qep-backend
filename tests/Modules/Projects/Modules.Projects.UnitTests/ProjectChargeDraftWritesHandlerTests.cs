using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Las escrituras del borrador de cobro (spec 2026-12-23, tarjeta 651): el orden de los errores, qué se audita y qué pasa con la versión de
/// cada hora. Las carreras y los montos de punta a punta se prueban contra Postgres (<c>ProjectChargeConfirmationApiTests</c>).</summary>
public sealed class ProjectChargeDraftWritesHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid Stranger = Guid.Parse("01900000-0000-7000-8000-000000000a03");
    private static readonly Guid ClientId = Guid.Parse("01900000-0000-7000-8000-000000000f02");
    private static readonly Guid QuotationId = Guid.Parse("01900000-0000-7000-8000-000000000f01");
    private static readonly Guid Company = Guid.Parse("01900000-0000-7000-8000-000000000c11");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-000000000a02");
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 23);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsBillingPlanSource _plans = new();
    private readonly FakeProjectChargeRepository _charges = new();
    private readonly FakeProjectBillingSettingsRepository _settings = new();
    private readonly FakeTimeEntryRepository _entries = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsCompanyLookup _companies = new();
    private readonly FakeServiceTypeRepository _serviceTypes = new();
    private readonly FakeCatalogLookup _catalog = new();
    private readonly FakeProjectRoleRepository _roles = new();
    private readonly FakeProjectsMemberDirectory _members = new();

    private sealed record Services(
        ProjectChargeDraftWriter Writer, ProjectChargeDetailComposer Detail, FakeExecutionContext Context, ProjectChargeComposer Composer);

    private Services Build(string[] permissions)
    {
        var context = new FakeExecutionContext(Tenant, permissions);
        var planReader = new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency("COP"), new FakeProjectAddedMilestoneRepository());
        var reader = new ProjectChargeDraftReader(
            _entries,
            new ProjectMemberRatesLoader(planReader, _roles, _settings, new FakeTenantDefaultCurrency("COP")),
            _companies,
            _serviceTypes,
            _catalog,
            _projects,
            _charges);
        var composer = new ProjectChargeComposer(_charges, _members, reader, TestChargeComposer.Gates(_settings));
        var writer = new ProjectChargeDraftWriter(
            new FakeClock(Now), context, _unitOfWork, _charges, _entries, _audit, reader,
            TestChargeComposer.PreInvoices(_settings, audit: _audit, context: context));
        return new Services(
            writer, new ProjectChargeDetailComposer(_charges, composer, reader, planReader, _settings, _companies, _members,
                new FakeTenantClock(Now)),
            context, composer);
    }

    private Task<ProjectChargeDetailDto> SetNoteAsync(
        Project project, Guid chargeId, IReadOnlyList<Guid> excluded, string? note, long version)
    {
        var services = Build([ProjectsPermissions.BillingManage]);
        var handler = new SetProjectChargeLinesHandler(
            services.Context, new FakeTenantModules(), _projects, services.Writer, services.Detail, new SetProjectChargeLinesValidator());
        return handler.HandleAsync(
            new SetProjectChargeLinesCommand(Tenant, project.Id, chargeId, version, new SetProjectChargeLinesRequest(excluded, note)),
            CancellationToken.None);
    }

    [Fact]
    public async Task AnAbsentNoteKeepsTheSavedOne()
    {
        var ready = Open();
        var entry = Claimed(ready, 60);
        var saved = await SetNoteAsync(ready.Project, ready.Draft.Id, [], "Filtro por sede", 1);

        var unmarked = await SetNoteAsync(ready.Project, ready.Draft.Id, [entry.Id], null, saved.Charge.Version);
        var audited = _audit.ChangedFields.Count;
        var same = await SetNoteAsync(ready.Project, ready.Draft.Id, [entry.Id], "Filtro por sede", unmarked.Charge.Version);
        var removed = await SetNoteAsync(ready.Project, ready.Draft.Id, [entry.Id], string.Empty, same.Charge.Version);

        Assert.Equal("Filtro por sede", saved.Charge.Note);
        Assert.Equal("Filtro por sede", unmarked.Charge.Note);
        Assert.Equal(unmarked.Charge.Version, same.Charge.Version);
        Assert.Null(removed.Charge.Note);
        Assert.Equal(2, audited);
        Assert.Equal([["note"], ["excludedEntryIds"], ["note"]], _audit.ChangedFields);
    }

    private Task<ProjectChargeDetailDto> SetLinesAsync(
        Project project, Guid chargeId, IReadOnlyList<Guid>? excluded, long version = 1, params string[] permissions)
    {
        var services = Build(permissions.Length == 0 ? [ProjectsPermissions.BillingManage] : permissions);
        var handler = new SetProjectChargeLinesHandler(
            services.Context, new FakeTenantModules(), _projects, services.Writer, services.Detail, new SetProjectChargeLinesValidator());
        return handler.HandleAsync(
            new SetProjectChargeLinesCommand(Tenant, project.Id, chargeId, version, new SetProjectChargeLinesRequest(excluded)),
            CancellationToken.None);
    }

    /// <summary>Un proyecto cotizado con una historia gravada al 19 %, Walter como «Desarrollo» a 95.000 y un borrador abierto.</summary>
    private sealed record Ready(Project Project, ProjectCharge Draft);

    private Ready Open(bool withCompany = true)
    {
        var type = _serviceTypes.Seed(Tenant, "Consultoría");
        _catalog.Variants[type.Variant.VariantId] = new ProjectsVariantFacts(
            type.Variant.ProductId, type.Variant.VariantId, "Consultoría", "SRV-001", true, true, 19, "IVA");
        // Las pruebas abren dos proyectos de la misma empresa: el rol se siembra una sola vez.
        if (_roles.Stored.Count == 0)
        {
            _roles.Stored.Add(ProjectRole.Create(
                Tenant, Developer, "Desarrollo", RoleRates.Of(("COP", 95_000m)), "COP", false, 1, Now));
        }

        var project = Project.CreateFromQuotation(
            Tenant, "Portal", Walter, new ProjectQuotationOrigin(QuotationId, "COT-0001", ClientId, "Verde Esencial S.A.S."),
            new QuotedScope(
                [new QuotedPhase(Guid.CreateVersion7(), "Descubrimiento", false, true,
                    [new QuotedItem(Guid.CreateVersion7(), "Talleres", null, type.Id, [])])],
                [], string.Empty, string.Empty),
            null, Now);
        project.PullActivity();
        _projects.Add(project);
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(
            ProjectBillingMode.Executed, "COP", false, [], null, [], 15,
            new ProjectsBillingIssuer(Company, null, null, "COP", "CO", true), 0);
        var settings = ProjectBillingSettings.Create(Tenant, project.Id, Now);
        settings.ReplaceTeam([new ProjectTeamAssignment(Walter, Developer)], Now);
        _settings.Add(settings);
        if (withCompany)
        {
            _companies.Stored[Company] = new ProjectsCompanyFacts(Company, "QCode S.A.S.", "CO", true, true, [], "NIT", "901.000.000-2");
        }

        var draft = ProjectCharge.StartDraft(
            Tenant, project.Id, 1, "Horas trabajadas", "COP", new DateOnly(2026, 12, 16), Today, null, Now);
        _charges.Stored.Add(draft);
        return new Ready(project, draft);
    }

    private TimeEntry Claimed(Ready ready, int minutes, Guid? member = null)
    {
        var entry = ready.Project.LogTime(
            ready.Project.Stories[0].Id, member ?? Walter, new TimeEntryValues(new DateOnly(2026, 12, 20), minutes, null), Today, Now);
        ready.Project.ClaimTimeEntry(entry, ready.Draft.Id, null, Now);
        _entries.Stored.Add(entry);
        return entry;
    }

    [Fact]
    public async Task TheErrorsOfTheLinesComeInTheOrderOfTheContract()
    {
        var ready = Open();
        var other = Open();
        var confirmed = ProjectCharge.Mark(
            Tenant, ready.Project.Id, 9, ProjectChargeKind.Milestone, "Anticipo", "COP", new ProjectChargeAmounts(1m, 1m, 0m, 0m),
            Guid.CreateVersion7(), null, Now);
        _charges.Stored.Add(confirmed);
        var stray = Guid.CreateVersion7();
        var project = ready.Project;

        var forbidden = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => SetLinesAsync(project, Guid.CreateVersion7(), null, permissions: ProjectsPermissions.Manage));
        var invalid = await Assert.ThrowsAsync<FluentValidation.ValidationException>(
            () => SetLinesAsync(project, Guid.CreateVersion7(), null));
        var noCharge = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => SetLinesAsync(project, other.Draft.Id, [stray]));
        var stale = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => SetLinesAsync(project, confirmed.Id, [stray], version: 7));
        var notDraft = await Assert.ThrowsAsync<ProjectsDomainException>(() => SetLinesAsync(project, confirmed.Id, [stray]));
        var notMine = await Assert.ThrowsAsync<ResourceNotFoundException>(() => SetLinesAsync(project, ready.Draft.Id, [stray]));

        Assert.Equal("authorization.denied", forbidden.Code);
        Assert.Equal("ExcludedEntryIds", Assert.Single(invalid.Errors).PropertyName);
        Assert.Equal("projects.charge.not_found", noCharge.Code);
        Assert.Equal("concurrency.conflict", stale.Code);
        Assert.Equal("projects.charge.not_draft", notDraft.Code);
        Assert.Equal("projects.time_entry.not_found", notMine.Code);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task AnEntryOutsideTheDraftIsNotFoundAndNothingChanges()
    {
        var ready = Open();
        var mine = Claimed(ready, 60);

        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => SetLinesAsync(ready.Project, ready.Draft.Id, [mine.Id, Guid.CreateVersion7()]));

        Assert.Equal("projects.time_entry.not_found", error.Code);
        Assert.Empty(ready.Draft.ExcludedEntryIds);
        Assert.Equal(1, ready.Draft.Version);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task AnHourWithoutAPriceCanBeExcludedAndTheDetailSaysSo()
    {
        var ready = Open();
        var unmarked = Claimed(ready, 60, Stranger);
        var kept = Claimed(ready, 30, Stranger);

        var detail = await SetLinesAsync(ready.Project, ready.Draft.Id, [unmarked.Id]);

        var excluded = detail.Unpriceable.ToDictionary(hour => hour.TimeEntryId, hour => hour.Excluded);
        Assert.Equal(2, excluded.Count);
        Assert.True(excluded[unmarked.Id]);
        Assert.False(excluded[kept.Id]);
        Assert.Empty(detail.Lines);
    }

    private Task<ProjectChargeDetailDto> ConfirmAsync(Project project, Guid chargeId, long version = 1, params string[] permissions)
    {
        var services = Build(permissions.Length == 0 ? [ProjectsPermissions.BillingManage] : permissions);
        var handler = new ConfirmProjectChargeHandler(
            services.Context, new FakeTenantModules(), _projects, services.Writer, services.Detail);
        return handler.HandleAsync(new ConfirmProjectChargeCommand(Tenant, project.Id, chargeId, version), CancellationToken.None);
    }

    [Fact]
    public async Task TheErrorsOfConfirmingComeInTheOrderOfTheContract()
    {
        var ready = Open();
        var other = Open();
        var confirmed = ProjectCharge.Mark(
            Tenant, ready.Project.Id, 9, ProjectChargeKind.Milestone, "Anticipo", "COP", new ProjectChargeAmounts(1m, 1m, 0m, 0m),
            Guid.CreateVersion7(), null, Now);
        _charges.Stored.Add(confirmed);
        var project = ready.Project;

        var forbidden = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => ConfirmAsync(project, Guid.CreateVersion7(), permissions: ProjectsPermissions.Manage));
        var noCharge = await Assert.ThrowsAsync<ResourceNotFoundException>(() => ConfirmAsync(project, other.Draft.Id));
        var stale = await Assert.ThrowsAsync<RequestConcurrencyException>(() => ConfirmAsync(project, confirmed.Id, version: 7));
        var notDraft = await Assert.ThrowsAsync<ProjectsDomainException>(() => ConfirmAsync(project, confirmed.Id));
        var empty = await Assert.ThrowsAsync<ProjectsDomainException>(() => ConfirmAsync(project, ready.Draft.Id));

        Assert.Equal("authorization.denied", forbidden.Code);
        Assert.Equal("projects.charge.not_found", noCharge.Code);
        Assert.Equal("concurrency.conflict", stale.Code);
        Assert.Equal("projects.charge.not_draft", notDraft.Code);
        Assert.Equal("projects.charge.empty", empty.Code);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task ConfirmingRaisesTheVersionOfEveryHour()
    {
        var ready = Open();
        var included = Claimed(ready, 90);
        var excluded = Claimed(ready, 20);
        var unpriceable = Claimed(ready, 60, Stranger);
        await SetLinesAsync(ready.Project, ready.Draft.Id, [excluded.Id]);
        long[] before = [included.Version, excluded.Version, unpriceable.Version];
        _audit.Entries.Clear();

        var detail = await ConfirmAsync(ready.Project, ready.Draft.Id, version: 2);

        Assert.Equal(before.Select(version => version + 1), [included.Version, excluded.Version, unpriceable.Version]);
        Assert.Equal((ready.Draft.Id, null, null), (included.ChargeId!.Value, excluded.ChargeId, unpriceable.ChargeId));
        Assert.Equal(("Confirmed", 142_500m), (detail.Charge.Status, detail.Charge.Base));
        Assert.Equal(included.Id, Assert.Single(detail.Lines).TimeEntryId);
        Assert.Empty(detail.Unpriceable);
        var audited = Assert.Single(_audit.Entries);
        Assert.Equal(("projects.charge.confirmed", ready.Draft.Id.ToString()), (audited.Action, audited.ResourceId));
    }

    private static readonly Guid AdvanceMilestone = Guid.Parse("01900000-0000-7000-8000-000000000b01");

    /// <summary>El anticipo de 2.000.000 del proyecto ya pagado (tarjeta 655), en la versión 3.</summary>
    private ProjectCharge PaidAdvance(Ready ready)
    {
        _plans.Plans[QuotationId] = _plans.Plans[QuotationId] with
        {
            Milestones =
            [
                new ProjectsBillingMilestone(
                    AdvanceMilestone, "Anticipo", ProjectMilestoneTrigger.Approval, null, null, null,
                    new ProjectsBillingAmounts(2_000_000m, 2_000_000m, 0m, 380_000m, null)),
            ],
        };
        var advance = ProjectCharge.Mark(
            Tenant, ready.Project.Id, 2, ProjectChargeKind.Milestone, "Anticipo", "COP",
            new ProjectChargeAmounts(2_000_000m, 2_000_000m, 0m, 380_000m), AdvanceMilestone, null, Now);
        advance.SetInvoice("FV-1024", Today, Guid.CreateVersion7(), InvoiceGates.Of(preInvoice: false), Now);
        advance.SetPayment(Today, null, Today, Now);
        _charges.Stored.Add(advance);
        return advance;
    }

    [Fact]
    public async Task ConfirmingWithADiscountRaisesTheVersionOfTheAdvance()
    {
        var ready = Open();
        Claimed(ready, 90);
        var advance = PaidAdvance(ready);

        var detail = await ConfirmAsync(ready.Project, ready.Draft.Id);

        Assert.Equal(4, advance.Version);
        Assert.Equal((142_500m, advance.Id), (ready.Draft.AdvanceApplied, ready.Draft.AdvanceChargeId!.Value));
        Assert.Equal((0m, 1_857_500m), (detail.Charge.Base, detail.Advance!.Balance));
        var audited = Assert.Single(_audit.ChangedFields);
        Assert.Contains("advanceApplied", audited);
        Assert.Contains("advanceChargeId", audited);
    }

    [Fact]
    public async Task ConfirmingWithoutADiscountLeavesTheAdvanceAlone()
    {
        var ready = Open();
        Claimed(ready, 90);
        var advance = PaidAdvance(ready);
        // Un cobro vigente ya descontó el anticipo entero.
        _charges.Stored.Add(TestCharges.Discounting(Tenant, ready.Project.Id, 3, "COP", advance.Id, 2_000_000m));

        var detail = await ConfirmAsync(ready.Project, ready.Draft.Id);

        Assert.Equal(3, advance.Version);
        Assert.Equal((0m, (Guid?)null), (ready.Draft.AdvanceApplied, ready.Draft.AdvanceChargeId));
        Assert.Equal(142_500m, detail.Charge.Base);
    }

    private Task<ProjectChargeDetailDto> GetAsync(Project project, Guid chargeId)
    {
        var services = Build([ProjectsPermissions.BillingManage]);
        var handler = new GetProjectChargeHandler(services.Context, new FakeTenantModules(), _projects, services.Detail);
        return handler.HandleAsync(new GetProjectChargeQuery(Tenant, project.Id, chargeId), CancellationToken.None);
    }

    private static (decimal? AppliedHere, decimal? Taxable, decimal? Exempt) SplitOf(ProjectChargeDetailDto detail) =>
        (detail.Advance!.AppliedHere, detail.Advance.AppliedHereTaxable, detail.Advance.AppliedHereExempt);

    [Fact]
    public async Task AConfirmedChargeKeepsTheSplitOfItsAdvance()
    {
        var ready = Open();
        Claimed(ready, 90);
        PaidAdvance(ready);

        var confirmed = await ConfirmAsync(ready.Project, ready.Draft.Id);
        var variant = Assert.Single(_catalog.Variants.Values);
        _catalog.Variants[variant.VariantId] = variant with { TaxPercentage = 0 };
        var reread = await GetAsync(ready.Project, ready.Draft.Id);

        Assert.Equal((142_500m, 142_500m, 0m), SplitOf(confirmed));
        Assert.Equal((142_500m, 142_500m, 0m), SplitOf(reread));
    }

    [Fact]
    public async Task AMilestoneChargeSplitsNothing()
    {
        var ready = Open();
        var advance = PaidAdvance(ready);

        var detail = await GetAsync(ready.Project, advance.Id);

        Assert.Equal((0m, 0m, 0m), SplitOf(detail));
    }

    // El anticipo cambia entre la foto con que se calculó el descuento y la búsqueda con seguimiento: 412, no un error del agregado.
    [Fact]
    public async Task AnAdvanceThatChangedWhileConfirmingIsAConflict()
    {
        var ready = Open();
        var entry = Claimed(ready, 90);
        var version = entry.Version;
        var advance = PaidAdvance(ready);
        _charges.AfterList = () => advance.RemovePayment(advanceInUse: false, Now);

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() => ConfirmAsync(ready.Project, ready.Draft.Id));

        Assert.Equal("concurrency.conflict", error.Code);
        Assert.Equal((ProjectChargeStatus.Draft, version), (ready.Draft.Status, entry.Version));
        Assert.Equal(0, _unitOfWork.Saves);
    }

    // Tarjeta 655: el plan de cobro calcula el borrador con los mismos cobros que muestra. Un pago que entra en medio no descuenta los montos
    // mientras «advance» sigue diciendo que no se ha recibido nada.
    [Fact]
    public async Task TheBillingPlanComputesTheDraftWithTheChargesItShows()
    {
        var ready = Open();
        Claimed(ready, 90);
        var advance = PaidAdvance(ready);
        advance.RemovePayment(advanceInUse: false, Now);
        _charges.AfterList = () => advance.SetPayment(Today, null, Today, Now);
        var services = Build([ProjectsPermissions.BillingManage]);
        var planReader = new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency("COP"), new FakeProjectAddedMilestoneRepository());

        var billing = await new ProjectBillingComposer(services.Composer, _companies).ComposeAsync(
            Tenant, ready.Project, await planReader.ReadAsync(Tenant, ready.Project, CancellationToken.None),
            await _settings.FindAsync(Tenant, ready.Project.Id, CancellationToken.None), Today, CancellationToken.None);

        Assert.Equal(0m, billing.Advance!.Received);
        Assert.Equal(142_500m, billing.Charges.Single(charge => charge.Id == ready.Draft.Id).Base);
    }

    private async Task ChangeTheCutDayAsync(Project project, int day)
    {
        var settings = await _settings.FindAsync(Tenant, project.Id, CancellationToken.None);
        settings!.ChangeBilling(new ProjectBillingChange(day, null, null, false, false), 15, Today, Now);
    }

    [Fact]
    public async Task TheDetailCarriesTheCutInForce()
    {
        var ready = Open();

        var agreed = await GetAsync(ready.Project, ready.Draft.Id);
        await ChangeTheCutDayAsync(ready.Project, 10);
        var changed = await GetAsync(ready.Project, ready.Draft.Id);

        Assert.Equal((15, new DateOnly(2027, 1, 15)), (agreed.CutDay, agreed.NextCutOn));
        Assert.Equal((10, new DateOnly(2027, 1, 10)), (changed.CutDay, changed.NextCutOn));
    }

    [Fact]
    public async Task AConfirmedChargeShowsTheCutOfToday()
    {
        var ready = Open();
        Claimed(ready, 90);
        var confirmed = await ConfirmAsync(ready.Project, ready.Draft.Id);

        await ChangeTheCutDayAsync(ready.Project, 10);
        var reread = await GetAsync(ready.Project, ready.Draft.Id);

        Assert.Equal((10, new DateOnly(2027, 1, 10)), (reread.CutDay, reread.NextCutOn));
        Assert.Equal((new DateOnly(2026, 12, 16), Today), (reread.Charge.PeriodFrom!.Value, reread.Charge.PeriodTo!.Value));
        Assert.Equal(confirmed.Charge.PeriodFrom, reread.Charge.PeriodFrom);
    }

    [Fact]
    public async Task ACutOnTheLastDayOfTheMonthTravelsAsNull()
    {
        var ready = Open();
        _plans.Plans[QuotationId] = _plans.Plans[QuotationId] with { CutDay = null };

        var detail = await GetAsync(ready.Project, ready.Draft.Id);

        Assert.Equal((null, new DateOnly(2026, 12, 31)), (detail.CutDay, detail.NextCutOn!.Value));
    }

    [Fact]
    public async Task AFixedProjectHasNoCut()
    {
        var ready = Open();
        _plans.Plans[QuotationId] = _plans.Plans[QuotationId] with { BillingMode = ProjectBillingMode.Fixed, CutDay = null };
        var milestone = ProjectCharge.Mark(
            Tenant, ready.Project.Id, 9, ProjectChargeKind.Milestone, "Anticipo", "COP", new ProjectChargeAmounts(1m, 1m, 0m, 0m),
            Guid.CreateVersion7(), null, Now);
        _charges.Stored.Add(milestone);

        var detail = await GetAsync(ready.Project, milestone.Id);

        Assert.Equal(((int?)null, (DateOnly?)null), (detail.CutDay, detail.NextCutOn));
    }

    [Fact]
    public async Task ConfirmingWithoutACompanyIsCompanyRequired()
    {
        var ready = Open(withCompany: false);
        var entry = Claimed(ready, 90);
        var version = entry.Version;

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() => ConfirmAsync(ready.Project, ready.Draft.Id));

        Assert.Equal("projects.charge.company_required", error.Code);
        Assert.Equal((ProjectChargeStatus.Draft, version), (ready.Draft.Status, entry.Version));
        Assert.Equal(0, _unitOfWork.Saves);
    }

    private Task<ProjectBillingDto> DeleteAsync(Project project, Guid chargeId, long version = 1, params string[] permissions)
    {
        var services = Build(permissions.Length == 0 ? [ProjectsPermissions.BillingManage] : permissions);
        var planReader = new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency("COP"), new FakeProjectAddedMilestoneRepository());
        var handler = new DeleteProjectChargeDraftHandler(
            services.Context, new FakeTenantModules(), new FakeTenantClock(Now), _projects, _settings, planReader, services.Writer,
            new ProjectBillingComposer(services.Composer, _companies));
        return handler.HandleAsync(new DeleteProjectChargeDraftCommand(Tenant, project.Id, chargeId, version), CancellationToken.None);
    }

    [Fact]
    public async Task TheErrorsOfDeletingComeInTheOrderOfTheContract()
    {
        var ready = Open();
        var confirmed = ProjectCharge.Mark(
            Tenant, ready.Project.Id, 9, ProjectChargeKind.Milestone, "Anticipo", "COP", new ProjectChargeAmounts(1m, 1m, 0m, 0m),
            Guid.CreateVersion7(), null, Now);
        _charges.Stored.Add(confirmed);
        var project = ready.Project;

        var forbidden = await Assert.ThrowsAsync<RequestForbiddenException>(
            () => DeleteAsync(project, ready.Draft.Id, permissions: ProjectsPermissions.Manage));
        var noCharge = await Assert.ThrowsAsync<ResourceNotFoundException>(() => DeleteAsync(project, Guid.CreateVersion7()));
        var stale = await Assert.ThrowsAsync<RequestConcurrencyException>(() => DeleteAsync(project, confirmed.Id, version: 7));
        var notDraft = await Assert.ThrowsAsync<ProjectsDomainException>(() => DeleteAsync(project, confirmed.Id));

        Assert.Equal("authorization.denied", forbidden.Code);
        Assert.Equal("projects.charge.not_found", noCharge.Code);
        Assert.Equal("concurrency.conflict", stale.Code);
        Assert.Equal("projects.charge.not_draft", notDraft.Code);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task DeletingADraftReleasesItsHoursAndRaisesTheirVersion()
    {
        var ready = Open();
        var first = Claimed(ready, 90);
        var second = Claimed(ready, 20);
        long[] before = [first.Version, second.Version];

        var billing = await DeleteAsync(ready.Project, ready.Draft.Id);

        Assert.Equal((null, null), (first.ChargeId, second.ChargeId));
        Assert.Equal(before.Select(version => version + 1), [first.Version, second.Version]);
        Assert.Empty(billing.Charges);
        var audited = Assert.Single(_audit.Entries);
        Assert.Equal(("projects.charge.deleted", ready.Draft.Id.ToString()), (audited.Action, audited.ResourceId));
    }

    [Fact]
    public async Task TheSameListIsNotAudited()
    {
        var ready = Open();
        var first = Claimed(ready, 90);
        var second = Claimed(ready, 20);

        var detail = await SetLinesAsync(ready.Project, ready.Draft.Id, [second.Id]);
        var again = await SetLinesAsync(ready.Project, ready.Draft.Id, [second.Id, second.Id], version: 2);

        Assert.Equal([(first.Id, true), (second.Id, false)],
            detail.Lines.OrderByDescending(line => line.Minutes).Select(line => (line.TimeEntryId, line.Included)));
        Assert.Equal(142_500m, detail.Charge.Base);
        Assert.Equal(2, again.Charge.Version);
        var audited = Assert.Single(_audit.Entries);
        Assert.Equal(("projects.charge.lines_set", "charge", ready.Draft.Id.ToString()),
            (audited.Action, audited.ResourceType, audited.ResourceId));
        Assert.Equal(1, _unitOfWork.Saves);
    }
}

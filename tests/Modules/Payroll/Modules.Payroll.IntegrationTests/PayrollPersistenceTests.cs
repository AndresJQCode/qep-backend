using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Payroll.Application;
using Modules.Payroll.Domain;
using Modules.Payroll.Domain.Engine;
using Modules.Payroll.Infrastructure.Persistence;
using Npgsql;
using Testcontainers.PostgreSql;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// El mapeo, los repositorios y la traducción de errores de Payroll contra Postgres real. Una sola base para la clase; cada prueba
/// trabaja en su propio tenant (los ids de tenant no tienen FK), así que no se estorban.
/// </summary>
public sealed class PayrollPersistenceTests : IClassFixture<PayrollPersistenceTests.World>
{
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 15, 0, 0, TimeSpan.Zero);
    private static readonly PayrollActor Ana = new(Guid.Parse("01900000-0000-7000-8000-0000000000a1"), "Ana Gómez");
    private static readonly Guid Commissions = Guid.Parse("00000000-0000-0000-0002-000000000001");
    private static readonly (DateOnly Start, DateOnly End, PayrollHalf Half) FirstHalf =
        (new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 15), PayrollHalf.First);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly World _world;

    public PayrollPersistenceTests(World world) => _world = world;

    public sealed class World : IAsyncLifetime
    {
        private PostgreSqlContainer? _database;

        internal QepApiFactory Factory { get; private set; } = null!;

        public Guid CompanyId { get; private set; }

        public async ValueTask InitializeAsync()
        {
            _database = await StartDatabaseAsync();
            Factory = new QepApiFactory(_database.GetConnectionString());
            await SeedTenantAsync(Factory);
            using var client = CreateClient(
                Factory, SubjectId, TenantId, "companies.company.read", "companies.company.manage");
            CompanyId = (await CreateCompanyAsync(client, Guid.Parse(TenantId), "Empresa uno")).Id;
        }

        public async ValueTask DisposeAsync()
        {
            Factory?.Dispose();
            if (_database is not null)
            {
                await _database.DisposeAsync();
            }
        }
    }

    // Corre una unidad de trabajo en su propio scope: lo que no se guardó no se ve, y cada lectura sale de la base.
    private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = _world.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private Task<object?> InScopeAsync(Func<IServiceProvider, Task> action) =>
        InScopeAsync<object?>(async provider =>
        {
            await action(provider);
            return null;
        });

    private static Task SaveAsync(IServiceProvider provider) =>
        provider.GetRequiredService<IPayrollUnitOfWork>().SaveChangesAsync(Ct);

    private PayrollPeriod NewPeriod(Guid tenantId, Guid? companyId = null) =>
        PayrollPeriod.Open(PayrollPeriodId.New(), tenantId, companyId ?? _world.CompanyId, FirstHalf, Ana, Now);

    private async Task AddAsync(PayrollPeriod period) =>
        await InScopeAsync(async provider =>
        {
            provider.GetRequiredService<IPayrollPeriodRepository>().Add(period);
            await SaveAsync(provider);
        });

    private Task<PayrollPeriod?> LoadAsync(Guid tenantId, PayrollPeriodId id) =>
        InScopeAsync(provider => provider.GetRequiredService<IPayrollPeriodRepository>().FindAsync(tenantId, id, Ct));

    private static EmployeeResult ResultOf(
        Guid employeeId, string name, decimal salary, int vacationDays = 0, IReadOnlyList<VacationPhoto>? photos = null, int absenceDays = 0)
    {
        PayrollLine[] lines =
        [
            new("salary", PayrollLineGroup.Earning, "Salario", salary, null,
                new LineTrace("salario × días ÷ 30", [new TraceInput("salario mensual", 1_750_905m), new TraceInput("modalidad", "Mensual")],
                    [new LegalValue("Smmlv", 1_750_905m, new DateOnly(2026, 1, 1))], null)),
            new("health_employee", PayrollLineGroup.Deduction, "Salud", 35_000m, null,
                new LineTrace("techo100(IBC × 4 %)", [], [], "Exonerado")),
        ];
        var liquidation = new EmployeeLiquidation(
            employeeId, 15, true, false, lines, PayrollSummary.From(lines), MonthAccumulators.Empty with { WorkedDays = 15 }, "2026.11.1", vacationDays, photos ?? [], absenceDays);
        return new EmployeeResult(
            employeeId, "CC", "1020304050", name, "Analista", "Bodega - Principal", liquidation, "fp-" + name,
            new Dictionary<Guid, decimal> { [Commissions] = 100_000m });
    }

    private Vacation NewVacation(
        Guid tenantId, Guid employeeId, DateOnly start, DateOnly end, VacationOrigin origin = VacationOrigin.Qep,
        decimal? previousIbc = null, IReadOnlyList<ExternalVacationMonth>? months = null) =>
        Vacation.Create(
            VacationId.New(), tenantId, _world.CompanyId, employeeId, origin, start, end,
            origin == VacationOrigin.External ? 12 : 15, end.AddDays(1), previousIbc, months ?? [], Now);

    private async Task AddAsync(Vacation vacation) =>
        await InScopeAsync(async provider =>
        {
            provider.GetRequiredService<IVacationRepository>().Add(vacation);
            await SaveAsync(provider);
        });

    [Fact]
    public async Task APeriodWithInputsAndEventsRoundTrips()
    {
        var tenant = Guid.NewGuid();
        var employee = Guid.NewGuid();
        var period = NewPeriod(tenant);
        period.ReplaceInputs(
            employee,
            [
                new PeriodInputDraft(SystemConcepts.All[0].Id, ConceptKind.Overtime, 4.5m, null, null),
                new PeriodInputDraft(Commissions, ConceptKind.Income, null, 500_000.50m, true),
                new PeriodInputDraft(Commissions, ConceptKind.Income, null, 1_000m, false),
                new PeriodInputDraft(SystemConcepts.All.Single(item => item.Key == SystemConceptKey.OtherDeduction).Id, ConceptKind.Deduction, null, 20_000m, null),
            ],
            Ana,
            Now);
        period.RecordLiquidation(
            Ana, true, "{\"smmlv\":1750905}", new DateOnly(2026, 11, 1), "2026.11.1", "fp-1",
            "[{\"employeeId\":\"" + Guid.Empty + "\"}]", Now.AddMinutes(1));
        await AddAsync(period);

        var loaded = await LoadAsync(tenant, period.Id);

        Assert.NotNull(loaded);
        Assert.Equal(period.Version, loaded.Version);
        Assert.Equal(PayrollPeriodStatus.Liquidated, loaded.Status);
        Assert.Equal(new DateOnly(2026, 11, 1), loaded.StartDate);
        Assert.Equal(PayrollHalf.First, loaded.Half);
        Assert.Equal(Ana.SubjectId, loaded.LastLiquidatedBy);
        Assert.Equal("2026.11.1", loaded.EngineVersion);
        Assert.Equal(1_750_905, JsonDocument.Parse(loaded.LegalValuesJson!).RootElement.GetProperty("smmlv").GetInt32());
        Assert.Equal(new DateOnly(2026, 11, 1), loaded.LegalValuesDate);
        Assert.NotNull(loaded.ExcludedJson);
        Assert.Equal(4, loaded.Inputs.Count);
        var incomes = loaded.Inputs.Where(input => input.Kind == ConceptKind.Income).OrderBy(input => input.Position).ToList();
        Assert.Equal([500_000.50m, 1_000m], incomes.Select(input => input.Amount!.Value));
        Assert.Equal([0, 1], incomes.Select(input => input.Position));
        Assert.Equal([true, false], incomes.Select(input => input.SalaryConstitutive!.Value));
        Assert.Equal(4.5m, loaded.Inputs.Single(input => input.Kind == ConceptKind.Overtime).Hours);
        Assert.Equal(2, loaded.Events.Count);
        var liquidated = loaded.Events.Single(evt => evt.Action == PeriodAction.Liquidated);
        Assert.Equal(PayrollPeriodStatus.Draft, liquidated.FromStatus);
        Assert.Equal(PayrollPeriodStatus.Liquidated, liquidated.ToStatus);
        Assert.True(liquidated.AbsencesConfirmed);
        Assert.Equal("Ana Gómez", liquidated.ActorName);
    }

    [Fact]
    public async Task EmployeeResultsRoundTripAndAreReplacedInPlace()
    {
        var tenant = Guid.NewGuid();
        var period = NewPeriod(tenant);
        await AddAsync(period);
        var ana = Guid.NewGuid();
        var beto = Guid.NewGuid();

        await InScopeAsync(async provider =>
        {
            await provider.GetRequiredService<IPayrollResultStore>()
                .ReplaceAllAsync(tenant, period.Id, [ResultOf(ana, "Ana Pérez", 875_453m), ResultOf(beto, "Beto Ruiz", 800_000m)], Ct);
            await SaveAsync(provider);
        });
        await InScopeAsync(async provider =>
        {
            // Ana vuelve a salir con otro monto y Beto ya no está en el resultado.
            await provider.GetRequiredService<IPayrollResultStore>()
                .ReplaceAllAsync(tenant, period.Id, [ResultOf(ana, "Ana Pérez", 900_000m)], Ct);
            await SaveAsync(provider);
        });

        var listed = await InScopeAsync(provider => provider.GetRequiredService<IPayrollResultStore>().ListAsync(tenant, period.Id, Ct));
        var other = await InScopeAsync(provider => provider.GetRequiredService<IPayrollResultStore>().ListAsync(Guid.NewGuid(), period.Id, Ct));
        var found = await InScopeAsync(provider => provider.GetRequiredService<IPayrollResultStore>().FindAsync(tenant, period.Id, ana, Ct));

        var result = Assert.Single(listed);
        Assert.Empty(other);
        Assert.NotNull(found);
        Assert.Equal(ana, result.EmployeeId);
        Assert.Equal("Ana Pérez", result.FullName);
        Assert.Equal("Bodega - Principal", result.Workplace);
        Assert.Equal("fp-Ana Pérez", result.Fingerprint);
        Assert.Equal(100_000m, result.RecurringApplied[Commissions]);
        var liquidation = result.Liquidation;
        Assert.Equal(15, liquidation.WorkedDays);
        Assert.True(liquidation.FinalSettlementPending);
        Assert.Equal("2026.11.1", liquidation.EngineVersion);
        Assert.Equal(15, liquidation.Month.WorkedDays);
        Assert.Equal(2, liquidation.Lines.Count);
        var salary = liquidation.Lines[0];
        Assert.Equal("salary", salary.Code);
        Assert.Equal(PayrollLineGroup.Earning, salary.Group);
        Assert.Equal(900_000m, salary.Amount);
        Assert.Equal("salario × días ÷ 30", salary.Trace.Formula);
        Assert.Equal("Smmlv", salary.Trace.LegalValues[0].Key);
        Assert.Equal("Mensual", salary.Trace.Inputs[1].Value.ToString());
        Assert.Equal("Exonerado", liquidation.Lines[1].Trace.Note);
        Assert.Equal(900_000m - 35_000m, liquidation.Summary.Net);
    }

    [Fact]
    public async Task RecurringAppliedIsSummedOverTheNonDraftPeriodsBeforeADate()
    {
        var tenant = Guid.NewGuid();
        var employee = Guid.NewGuid();
        var draft = NewPeriod(tenant);
        var liquidated = PayrollPeriod.Open(
            PayrollPeriodId.New(), tenant, _world.CompanyId, (new DateOnly(2026, 11, 16), new DateOnly(2026, 11, 30), PayrollHalf.Second), Ana, Now);
        liquidated.RecordLiquidation(Ana, true, "{}", new DateOnly(2026, 11, 16), "2026.11.1", "fp", "[]", Now);
        await AddAsync(draft);
        await AddAsync(liquidated);
        await InScopeAsync(async provider =>
        {
            var store = provider.GetRequiredService<IPayrollResultStore>();
            await store.ReplaceAllAsync(tenant, draft.Id, [ResultOf(employee, "Ana Pérez", 1m)], Ct);
            await store.ReplaceAllAsync(tenant, liquidated.Id, [ResultOf(employee, "Ana Pérez", 1m)], Ct);
            await SaveAsync(provider);
        });

        var all = await InScopeAsync(provider => provider.GetRequiredService<IPayrollResultStore>()
            .SumRecurringAppliedAsync(tenant, _world.CompanyId, employee, null, Ct));
        var before = await InScopeAsync(provider => provider.GetRequiredService<IPayrollResultStore>()
            .SumRecurringAppliedAsync(tenant, _world.CompanyId, employee, new DateOnly(2026, 11, 16), Ct));

        // El borrador no cuenta; la segunda quincena sí, salvo que se pida lo anterior a ella.
        Assert.Equal(100_000m, all[Commissions]);
        Assert.Empty(before);
    }

    [Fact]
    public async Task TwoPeriodsCannotShareAStart()
    {
        var tenant = Guid.NewGuid();
        await AddAsync(NewPeriod(tenant));

        var exception = await Assert.ThrowsAsync<ResourceConflictException>(() => AddAsync(NewPeriod(tenant)));

        Assert.Equal(PayrollErrorCodes.PeriodAlreadyExists, exception.Code);
        // El mismo inicio en otra empresa o en otro tenant sí vale.
        await AddAsync(NewPeriod(Guid.NewGuid()));
    }

    [Fact]
    public async Task AFlushedPeriodIsGoneWhenTheTransactionIsDropped()
    {
        var tenant = Guid.NewGuid();
        var period = NewPeriod(tenant);

        await InScopeAsync(async provider =>
        {
            var unitOfWork = provider.GetRequiredService<IPayrollUnitOfWork>();
            await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
            var periods = provider.GetRequiredService<IPayrollPeriodRepository>();
            periods.Add(period);
            await unitOfWork.FlushAsync(Ct);
            // Sent, so the same transaction already reads it.
            Assert.Single(await periods.ListAsync(tenant, _world.CompanyId, Ct));
        });

        Assert.Null(await LoadAsync(tenant, period.Id));
    }

    [Fact]
    public async Task SavingAfterAFlushConfirmsIt()
    {
        var tenant = Guid.NewGuid();
        var period = NewPeriod(tenant);

        await InScopeAsync(async provider =>
        {
            var unitOfWork = provider.GetRequiredService<IPayrollUnitOfWork>();
            await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
            provider.GetRequiredService<IPayrollPeriodRepository>().Add(period);
            await unitOfWork.FlushAsync(Ct);
            await unitOfWork.SaveChangesAsync(Ct);
        });

        Assert.NotNull(await LoadAsync(tenant, period.Id));
    }

    [Fact]
    public async Task FlushingWithoutATransactionIsRejected()
    {
        var tenant = Guid.NewGuid();
        var period = NewPeriod(tenant);

        await InScopeAsync(async provider =>
        {
            provider.GetRequiredService<IPayrollPeriodRepository>().Add(period);
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => provider.GetRequiredService<IPayrollUnitOfWork>().FlushAsync(Ct));
        });

        Assert.Null(await LoadAsync(tenant, period.Id));
    }

    [Fact]
    public async Task AFlushedDuplicateIsPeriodAlreadyExists()
    {
        var tenant = Guid.NewGuid();
        await AddAsync(NewPeriod(tenant));
        var otherTenantPeriod = NewPeriod(Guid.NewGuid());

        await InScopeAsync(async provider =>
        {
            var unitOfWork = provider.GetRequiredService<IPayrollUnitOfWork>();
            var periods = provider.GetRequiredService<IPayrollPeriodRepository>();
            await using (await unitOfWork.BeginTransactionAsync(Ct))
            {
                periods.Add(NewPeriod(tenant));
                var exception = await Assert.ThrowsAsync<ResourceConflictException>(() => unitOfWork.FlushAsync(Ct));
                Assert.Equal(PayrollErrorCodes.PeriodAlreadyExists, exception.Code);
            }

            // Once the transaction and what is pending are dropped, the same scope reads and saves again.
            unitOfWork.DiscardPendingChanges();
            Assert.Single(await periods.ListAsync(tenant, _world.CompanyId, Ct));
            periods.Add(otherTenantPeriod);
            await unitOfWork.SaveChangesAsync(Ct);
        });

        Assert.NotNull(await LoadAsync(otherTenantPeriod.TenantId, otherTenantPeriod.Id));
    }

    [Fact]
    public async Task AStaleVersionIsAConcurrencyConflict()
    {
        var tenant = Guid.NewGuid();
        var period = NewPeriod(tenant);
        await AddAsync(period);

        await using var firstScope = _world.Factory.Services.CreateAsyncScope();
        await using var secondScope = _world.Factory.Services.CreateAsyncScope();
        var first = (await firstScope.ServiceProvider.GetRequiredService<IPayrollPeriodRepository>().FindAsync(tenant, period.Id, Ct))!;
        var second = (await secondScope.ServiceProvider.GetRequiredService<IPayrollPeriodRepository>().FindAsync(tenant, period.Id, Ct))!;
        first.ReplaceInputs(Guid.NewGuid(), [new PeriodInputDraft(Commissions, ConceptKind.Income, null, 1m, true)], Ana, Now);
        second.ReplaceInputs(Guid.NewGuid(), [new PeriodInputDraft(Commissions, ConceptKind.Income, null, 2m, true)], Ana, Now);

        await SaveAsync(firstScope.ServiceProvider);
        var exception = await Assert.ThrowsAsync<RequestConcurrencyException>(() => SaveAsync(secondScope.ServiceProvider));

        Assert.Equal("concurrency.conflict", exception.Code);
        var loaded = await LoadAsync(tenant, period.Id);
        Assert.Equal(2, loaded!.Version);
        Assert.Equal(1m, Assert.Single(loaded.Inputs).Amount);
    }

    // Two first notes of the same employee at once: the second INSERT hits PK_period_notes before the UPDATE of periods can raise the
    // concurrency token, so it must be translated to the same 412 and not leak as a 500.
    [Fact]
    public async Task TwoFirstNotesOfTheSameEmployeeAreAConcurrencyConflict()
    {
        var tenant = Guid.NewGuid();
        var period = NewPeriod(tenant);
        await AddAsync(period);
        var employee = Guid.NewGuid();

        await using var firstScope = _world.Factory.Services.CreateAsyncScope();
        await using var secondScope = _world.Factory.Services.CreateAsyncScope();
        var first = (await firstScope.ServiceProvider.GetRequiredService<IPayrollPeriodRepository>().FindAsync(tenant, period.Id, Ct))!;
        var second = (await secondScope.ServiceProvider.GetRequiredService<IPayrollPeriodRepository>().FindAsync(tenant, period.Id, Ct))!;
        first.ReplaceInputs(employee, [], Ana, Now, "Primera");
        second.ReplaceInputs(employee, [], Ana, Now, "Segunda");

        await SaveAsync(firstScope.ServiceProvider);
        var exception = await Assert.ThrowsAsync<RequestConcurrencyException>(() => SaveAsync(secondScope.ServiceProvider));

        Assert.Equal("concurrency.conflict", exception.Code);
        var loaded = await LoadAsync(tenant, period.Id);
        Assert.Equal(2, loaded!.Version);
        Assert.Equal("Primera", loaded.NoteOf(employee));
    }

    [Fact]
    public async Task APeriodOfAnUnknownCompanyViolatesTheForeignKey()
    {
        var period = NewPeriod(Guid.NewGuid(), companyId: Guid.NewGuid());

        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => AddAsync(period));

        var postgres = Assert.IsType<PostgresException>(exception.InnerException);
        Assert.Equal("FK_periods_companies_company_id", postgres.ConstraintName);
    }

    [Fact]
    public async Task ASettingsRowOfAnUnknownCompanyViolatesTheForeignKey()
    {
        var settings = CompanyPayrollSettings.Create(
            CompanyPayrollSettingsId.New(), Guid.NewGuid(), Guid.NewGuid(),
            TransportFrequency.Biweekly, TransportCapBase.SalaryOnly, OvertimeBase.SalaryOnly, true, false, GeneralIllnessTopUp.None,
            Now);

        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => InScopeAsync(async provider =>
        {
            provider.GetRequiredService<ICompanyPayrollSettingsRepository>().Add(settings);
            await SaveAsync(provider);
        }));

        var postgres = Assert.IsType<PostgresException>(exception.InnerException);
        Assert.Equal("FK_company_settings_companies_company_id", postgres.ConstraintName);
    }

    [Fact]
    public async Task AVacationRoundTripsWithItsExternalMonths()
    {
        var tenant = Guid.NewGuid();
        var employee = Guid.NewGuid();
        ExternalVacationMonth[] months =
        [
            new(new DateOnly(2026, 11, 1), 400_000.50m, 16_000m, 16_000m, 0m),
            new(new DateOnly(2026, 12, 1), null, 0m, 0m, 1_000m),
        ];
        var external = NewVacation(
            tenant, employee, new DateOnly(2026, 11, 23), new DateOnly(2026, 12, 4), VacationOrigin.External, 2_800_000.25m, months);
        var qep = NewVacation(tenant, employee, new DateOnly(2027, 1, 12), new DateOnly(2027, 2, 1));
        await AddAsync(external);
        await AddAsync(qep);

        var listed = await InScopeAsync(provider => provider.GetRequiredService<IVacationRepository>()
            .ListByEmployeeAsync(tenant, _world.CompanyId, employee, Ct));
        var found = await InScopeAsync(provider => provider.GetRequiredService<IVacationRepository>().FindAsync(tenant, external.Id, Ct));
        var otherTenant = await InScopeAsync(provider => provider.GetRequiredService<IVacationRepository>().FindAsync(Guid.NewGuid(), external.Id, Ct));

        Assert.Equal(2, listed.Count);
        Assert.Null(otherTenant);
        Assert.NotNull(found);
        Assert.Equal(VacationOrigin.External, found.Origin);
        Assert.Equal((new DateOnly(2026, 11, 23), new DateOnly(2026, 12, 4)), (found.StartDate, found.EndDate));
        Assert.Equal(12, found.BusinessDays);
        Assert.Equal(new DateOnly(2026, 12, 5), found.ReturnDate);
        Assert.Equal(2_800_000.25m, found.PreviousMonthIbc);
        Assert.Equal(1, found.Version);
        Assert.Equal(months, found.ExternalMonths);
        Assert.Empty(listed.Single(item => item.Id == qep.Id).ExternalMonths);
        Assert.Null(listed.Single(item => item.Id == qep.Id).PreviousMonthIbc);
    }

    [Fact]
    public async Task AnUpdateAndARemoveAreSaved()
    {
        var tenant = Guid.NewGuid();
        var employee = Guid.NewGuid();
        var vacation = NewVacation(tenant, employee, new DateOnly(2026, 12, 14), new DateOnly(2027, 1, 5));
        await AddAsync(vacation);

        await InScopeAsync(async provider =>
        {
            var tracked = (await provider.GetRequiredService<IVacationRepository>().FindAsync(tenant, vacation.Id, Ct))!;
            tracked.Update(VacationOrigin.Qep, tracked.StartDate, new DateOnly(2027, 1, 8), 17, new DateOnly(2027, 1, 12), 2_900_000m, [], Now.AddHours(1));
            await SaveAsync(provider);
        });
        var updated = await InScopeAsync(provider => provider.GetRequiredService<IVacationRepository>().FindAsync(tenant, vacation.Id, Ct));
        await InScopeAsync(async provider =>
        {
            var repository = provider.GetRequiredService<IVacationRepository>();
            repository.Remove((await repository.FindAsync(tenant, vacation.Id, Ct))!);
            await SaveAsync(provider);
        });
        var removed = await InScopeAsync(provider => provider.GetRequiredService<IVacationRepository>().FindAsync(tenant, vacation.Id, Ct));

        Assert.Equal(2, updated!.Version);
        Assert.Equal(new DateOnly(2027, 1, 8), updated.EndDate);
        Assert.Equal(2_900_000m, updated.PreviousMonthIbc);
        Assert.Null(removed);
    }

    [Fact]
    public async Task OverlappingListsTheVacationsThatShareAnyDayOfTheRange()
    {
        var tenant = Guid.NewGuid();
        var one = NewVacation(tenant, Guid.NewGuid(), new DateOnly(2026, 12, 14), new DateOnly(2027, 1, 5));
        var other = NewVacation(tenant, Guid.NewGuid(), new DateOnly(2027, 1, 12), new DateOnly(2027, 2, 1));
        await AddAsync(one);
        await AddAsync(other);

        var december = await InScopeAsync(provider => provider.GetRequiredService<IVacationRepository>()
            .ListOverlappingAsync(tenant, _world.CompanyId, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 15), Ct));
        var touchingTheEnd = await InScopeAsync(provider => provider.GetRequiredService<IVacationRepository>()
            .ListOverlappingAsync(tenant, _world.CompanyId, new DateOnly(2027, 1, 5), new DateOnly(2027, 1, 11), Ct));
        var nothing = await InScopeAsync(provider => provider.GetRequiredService<IVacationRepository>()
            .ListOverlappingAsync(tenant, _world.CompanyId, new DateOnly(2027, 1, 6), new DateOnly(2027, 1, 11), Ct));
        var otherTenant = await InScopeAsync(provider => provider.GetRequiredService<IVacationRepository>()
            .ListOverlappingAsync(Guid.NewGuid(), _world.CompanyId, new DateOnly(2026, 12, 1), new DateOnly(2027, 3, 1), Ct));

        Assert.Equal([one.Id], december.Select(item => item.Id));
        Assert.Equal([one.Id], touchingTheEnd.Select(item => item.Id));
        Assert.Empty(nothing);
        Assert.Empty(otherTenant);
    }

    [Fact]
    public async Task TwoOverlappingVacationsOfTheSameEmployeeConflict()
    {
        var tenant = Guid.NewGuid();
        var employee = Guid.NewGuid();
        await AddAsync(NewVacation(tenant, employee, new DateOnly(2026, 12, 14), new DateOnly(2027, 1, 5)));

        // The handler's check cannot see a concurrent insert: the database constraint is the one that stops it (Review Focus 5).
        var exception = await Assert.ThrowsAsync<ResourceConflictException>(
            () => AddAsync(NewVacation(tenant, employee, new DateOnly(2027, 1, 5), new DateOnly(2027, 1, 10))));

        Assert.Equal(PayrollErrorCodes.VacationOverlap, exception.Code);
        // The day after the end does not overlap.
        await AddAsync(NewVacation(tenant, employee, new DateOnly(2027, 1, 6), new DateOnly(2027, 1, 10)));
    }

    [Fact]
    public async Task ADifferentEmployeeDoesNotConflict()
    {
        var tenant = Guid.NewGuid();
        await AddAsync(NewVacation(tenant, Guid.NewGuid(), new DateOnly(2026, 12, 14), new DateOnly(2027, 1, 5)));

        await AddAsync(NewVacation(tenant, Guid.NewGuid(), new DateOnly(2026, 12, 14), new DateOnly(2027, 1, 5)));
        await AddAsync(NewVacation(Guid.NewGuid(), Guid.NewGuid(), new DateOnly(2026, 12, 14), new DateOnly(2027, 1, 5)));
    }

    private Vacation NewCompensated(Guid tenantId, Guid employeeId, DateOnly paymentDate, decimal days) =>
        Vacation.Create(
            VacationId.New(), tenantId, _world.CompanyId, employeeId, VacationOrigin.Qep, paymentDate, paymentDate, 0, paymentDate, null, [],
            Now, VacationKind.Compensated, days);

    // Exactly the columns the previous version names: the row is an enjoyed vacation without compensated days (spec «Migración»).
    [Fact]
    public async Task AddVacationKindKeepsRowsAsEnjoyed()
    {
        var tenant = Guid.NewGuid();
        var id = Guid.CreateVersion7();
        await InScopeAsync(async provider =>
        {
            var context = provider.GetRequiredService<Modules.Payroll.Infrastructure.Persistence.PayrollDbContext>();
            await context.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO payroll.vacations
                    (id, tenant_id, company_id, employee_id, origin, start_date, end_date, business_days, return_date, version, created_at, updated_at)
                VALUES ({id}, {tenant}, {_world.CompanyId}, {Guid.NewGuid()}, 'Qep', {new DateOnly(2026, 12, 14)}, {new DateOnly(2026, 12, 18)},
                    5, {new DateOnly(2026, 12, 21)}, 1, now(), now())
                """,
                Ct);
        });

        var found = await InScopeAsync(provider => provider.GetRequiredService<IVacationRepository>().FindAsync(tenant, new VacationId(id), Ct));

        Assert.Equal(VacationKind.Enjoyed, found!.Kind);
        Assert.Null(found.CompensatedDays);
    }

    [Fact]
    public async Task ExclusionIgnoresCompensated()
    {
        var tenant = Guid.NewGuid();
        var employee = Guid.NewGuid();
        await AddAsync(NewVacation(tenant, employee, new DateOnly(2026, 12, 14), new DateOnly(2027, 1, 5)));

        // Inside the enjoyed range and twice on the same day: the exclusion only looks at the enjoyed ones.
        var compensated = NewCompensated(tenant, employee, new DateOnly(2026, 12, 15), 7.5m);
        await AddAsync(compensated);
        await AddAsync(NewCompensated(tenant, employee, new DateOnly(2026, 12, 15), 2m));

        var read = await InScopeAsync(provider => provider.GetRequiredService<IVacationRepository>().FindAsync(tenant, compensated.Id, Ct));
        Assert.Equal((VacationKind.Compensated, 7.5m), (read!.Kind, read.CompensatedDays));
        var exception = await Assert.ThrowsAsync<ResourceConflictException>(
            () => AddAsync(NewVacation(tenant, employee, new DateOnly(2027, 1, 5), new DateOnly(2027, 1, 10))));
        Assert.Equal(PayrollErrorCodes.VacationOverlap, exception.Code);
    }

    [Fact]
    public async Task TheDatabaseKeepsACompensatedVacationAPayment()
    {
        async Task<string?> ViolationOf(string kind, string origin, DateOnly end, decimal? days)
        {
            var exception = await Record.ExceptionAsync(() => InScopeAsync(async provider =>
            {
                var context = provider.GetRequiredService<Modules.Payroll.Infrastructure.Persistence.PayrollDbContext>();
                await context.Database.ExecuteSqlAsync(
                    $"""
                    INSERT INTO payroll.vacations
                        (id, tenant_id, company_id, employee_id, origin, start_date, end_date, business_days, return_date, version,
                         created_at, updated_at, kind, compensated_days, previous_month_ibc)
                    VALUES ({Guid.CreateVersion7()}, {Guid.NewGuid()}, {_world.CompanyId}, {Guid.NewGuid()}, {origin},
                        {new DateOnly(2026, 12, 14)}, {end}, 0, {new DateOnly(2026, 12, 14)}, 1, now(), now(), {kind}, {days},
                        {(origin == "External" ? 1m : (decimal?)null)})
                    """,
                    Ct);
            }));
            return (exception as PostgresException)?.ConstraintName;
        }

        var day = new DateOnly(2026, 12, 14);
        Assert.Equal("CK_vacations_compensated", await ViolationOf("Compensated", "Qep", day, null));
        Assert.Equal("CK_vacations_compensated", await ViolationOf("Compensated", "External", day, 3m));
        Assert.Equal("CK_vacations_compensated", await ViolationOf("Compensated", "Qep", day.AddDays(1), 3m));
        Assert.Equal("CK_vacations_compensated", await ViolationOf("Enjoyed", "Qep", day, 3m));
        Assert.Null(await ViolationOf("Compensated", "Qep", day, 3m));
    }

    [Fact]
    public async Task AVacationOfAnUnknownCompanyViolatesTheForeignKey()
    {
        var vacation = Vacation.Create(
            VacationId.New(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), VacationOrigin.Qep,
            new DateOnly(2026, 12, 14), new DateOnly(2027, 1, 5), 15, new DateOnly(2027, 1, 6), null, [], Now);

        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => AddAsync(vacation));

        var postgres = Assert.IsType<PostgresException>(exception.InnerException);
        Assert.Equal("FK_vacations_companies_company_id", postgres.ConstraintName);
    }

    private VacationBalance NewBalance(Guid tenantId, Guid employeeId, Guid? companyId = null, decimal initialDays = 10.25m) =>
        VacationBalance.Create(
            VacationBalanceId.New(), tenantId, companyId ?? _world.CompanyId, employeeId, initialDays, new DateOnly(2026, 6, 13), Now);

    private async Task AddAsync(VacationBalance balance) =>
        await InScopeAsync(async provider =>
        {
            provider.GetRequiredService<IVacationBalanceRepository>().Add(balance);
            await SaveAsync(provider);
        });

    [Fact]
    public async Task AVacationBalanceOfAnUnknownCompanyViolatesTheForeignKey()
    {
        var balance = NewBalance(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => AddAsync(balance));

        var postgres = Assert.IsType<PostgresException>(exception.InnerException);
        Assert.Equal("FK_vacation_balances_companies_company_id", postgres.ConstraintName);
    }

    // La segunda primera escritura llega con «sin saldo guardado», que ya no es cierto: el índice único la frena y es un 412.
    [Fact]
    public async Task TwoBalancesOfTheSameEmployeeAndCompanyViolateTheUniqueIndex()
    {
        var tenant = Guid.NewGuid();
        var employee = Guid.NewGuid();
        await AddAsync(NewBalance(tenant, employee));

        var exception = await Assert.ThrowsAsync<RequestConcurrencyException>(() => AddAsync(NewBalance(tenant, employee)));

        Assert.Equal("concurrency.conflict", exception.Code);
        var database = Assert.IsType<DbUpdateException>(exception.InnerException);
        var postgres = Assert.IsType<PostgresException>(database.InnerException);
        Assert.Equal("23505", postgres.SqlState);
        Assert.Equal("IX_vacation_balances_tenant_company_employee", postgres.ConstraintName);
    }

    [Fact]
    public async Task ABalanceRoundTripsItsDaysAndDate()
    {
        var tenant = Guid.NewGuid();
        var employee = Guid.NewGuid();
        await AddAsync(NewBalance(tenant, employee));

        var found = await InScopeAsync(provider => provider.GetRequiredService<IVacationBalanceRepository>()
            .FindAsync(tenant, _world.CompanyId, employee, Ct));
        var listed = await InScopeAsync(provider => provider.GetRequiredService<IVacationBalanceRepository>()
            .ListByEmployeeAsync(tenant, employee, Ct));
        var foreign = await InScopeAsync(provider => provider.GetRequiredService<IVacationBalanceRepository>()
            .ListByEmployeeAsync(Guid.NewGuid(), employee, Ct));

        Assert.NotNull(found);
        Assert.Equal(10.25m, found.InitialDays);
        Assert.Equal(new DateOnly(2026, 6, 13), found.AsOfDate);
        Assert.Equal(1, found.Version);
        Assert.Equal(10.25m, Assert.Single(listed).InitialDays);
        Assert.Empty(foreign);
    }

    // El CHECK es el respaldo del invariante de la entidad: una escritura que no pase por ella tampoco guarda un saldo fuera de rango.
    [Theory]
    [InlineData(-0.01)]
    [InlineData(360.01)]
    public async Task ABalanceOutOfRangeViolatesTheCheck(double initialDays)
    {
        var balance = NewBalance(Guid.NewGuid(), Guid.NewGuid());
        await AddAsync(balance);

        var exception = await Assert.ThrowsAsync<PostgresException>(() => InScopeAsync(async provider =>
            await provider.GetRequiredService<PayrollDbContext>().Database.ExecuteSqlAsync(
                $"UPDATE payroll.vacation_balances SET initial_days = {(decimal)initialDays} WHERE id = {balance.Id.Value}", Ct)));

        Assert.Equal("CK_vacation_balances_initial_days", exception.ConstraintName);
    }

    private LeaveRequest NewLeaveRequest(
        Guid tenantId, Guid employeeId, DateOnly start, DateOnly end, Guid? companyId = null) =>
        LeaveRequest.CreateVacation(
            LeaveRequestId.New(), tenantId, companyId ?? _world.CompanyId, employeeId, start, end, 5, "Viaje familiar", true, Now);

    private async Task AddAsync(LeaveRequest request) =>
        await InScopeAsync(async provider =>
        {
            provider.GetRequiredService<ILeaveRequestRepository>().Add(request);
            await SaveAsync(provider);
        });

    private LeaveRequest NewCompensationRequest(Guid tenantId, Guid employeeId, DateOnly requestedOn) =>
        LeaveRequest.CreateCompensation(
            LeaveRequestId.New(), tenantId, _world.CompanyId, employeeId, requestedOn, 11.25m, 11.25m, "Viaje familiar", Now);

    [Fact]
    public async Task ACompensationRoundTripsItsDays()
    {
        var tenant = Guid.NewGuid();
        var request = NewCompensationRequest(tenant, Guid.NewGuid(), new DateOnly(2026, 12, 14));
        await AddAsync(request);

        var found = await LoadRequestAsync(tenant, request.Id);

        Assert.NotNull(found);
        Assert.Equal(LeaveRequestType.CompensatedVacation, found.Type);
        Assert.Equal(11.25m, found.CompensatedDays);
        Assert.Equal(0, found.Days);
        Assert.Equal(new DateOnly(2026, 12, 14), found.StartDate);
        Assert.Equal(new DateOnly(2026, 12, 14), found.EndDate);
    }

    private async Task<string?> RequestViolationOfAsync(string type, DateOnly end, int days, decimal? compensatedDays)
    {
        var exception = await Record.ExceptionAsync(() => InScopeAsync(async provider =>
            await provider.GetRequiredService<PayrollDbContext>().Database.ExecuteSqlAsync(
                $"""
                INSERT INTO payroll.leave_requests
                    (id, tenant_id, company_id, employee_id, type, status, start_date, end_date, days, compensated_days,
                     exceeds_balance, version, created_at, updated_at)
                VALUES ({Guid.CreateVersion7()}, {Guid.NewGuid()}, {_world.CompanyId}, {Guid.NewGuid()}, {type}, 'Pending',
                    {new DateOnly(2026, 12, 14)}, {end}, {days}, {compensatedDays}, false, 1, now(), now())
                """,
                Ct)));
        return (exception as PostgresException)?.ConstraintName;
    }

    [Fact]
    public async Task ACompensationWithoutDaysViolatesTheCheck() =>
        Assert.Equal(
            "CK_leave_requests_compensated",
            await RequestViolationOfAsync("CompensatedVacation", new DateOnly(2026, 12, 14), 0, null));

    [Fact]
    public async Task AVacationWithCompensatedDaysViolatesTheCheck() =>
        Assert.Equal(
            "CK_leave_requests_compensated",
            await RequestViolationOfAsync("Vacation", new DateOnly(2026, 12, 18), 5, 2m));

    [Fact]
    public async Task ACompensationSpanningDaysViolatesTheCheck() =>
        Assert.Equal(
            "CK_leave_requests_compensated",
            await RequestViolationOfAsync("CompensatedVacation", new DateOnly(2026, 12, 15), 0, 2m));

    [Fact]
    public async Task APendingCompensationAndAPendingVacationTheSameDayBothSave()
    {
        var tenant = Guid.NewGuid();
        var employee = Guid.NewGuid();

        await AddAsync(NewCompensationRequest(tenant, employee, new DateOnly(2026, 12, 14)));
        await AddAsync(NewLeaveRequest(tenant, employee, new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 18)));

        var listed = await InScopeAsync(provider => provider.GetRequiredService<ILeaveRequestRepository>()
            .ListByEmployeeAsync(tenant, employee, Ct));
        Assert.Equal(2, listed.Count);
    }

    [Fact]
    public async Task TwoPendingVacationsTheSameDayStillViolateTheExclusion()
    {
        var tenant = Guid.NewGuid();
        var employee = Guid.NewGuid();
        await AddAsync(NewLeaveRequest(tenant, employee, new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 14)));

        var exception = await Assert.ThrowsAsync<ResourceConflictException>(
            () => AddAsync(NewLeaveRequest(tenant, employee, new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 14))));

        Assert.Equal("payroll.vacation.overlap", exception.Code);
    }

    [Fact]
    public async Task ALeaveRequestOfAnUnknownCompanyViolatesTheForeignKey()
    {
        var request = NewLeaveRequest(
            Guid.NewGuid(), Guid.NewGuid(), new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 18), Guid.NewGuid());

        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => AddAsync(request));

        var postgres = Assert.IsType<PostgresException>(exception.InnerException);
        Assert.Equal("FK_leave_requests_companies_company_id", postgres.ConstraintName);
    }

    [Fact]
    public async Task ALeaveRequestRoundTripsItsFields()
    {
        var tenant = Guid.NewGuid();
        var employee = Guid.NewGuid();
        var request = NewLeaveRequest(tenant, employee, new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 18));
        await AddAsync(request);

        var found = await InScopeAsync(provider => provider.GetRequiredService<ILeaveRequestRepository>()
            .FindAsync(tenant, request.Id, Ct));
        var listed = await InScopeAsync(provider => provider.GetRequiredService<ILeaveRequestRepository>()
            .ListByEmployeeAsync(tenant, employee, Ct));
        var foreignFound = await InScopeAsync(provider => provider.GetRequiredService<ILeaveRequestRepository>()
            .FindAsync(Guid.NewGuid(), request.Id, Ct));
        var foreignListed = await InScopeAsync(provider => provider.GetRequiredService<ILeaveRequestRepository>()
            .ListByEmployeeAsync(Guid.NewGuid(), employee, Ct));

        Assert.NotNull(found);
        Assert.Equal(_world.CompanyId, found.CompanyId);
        Assert.Equal(employee, found.EmployeeId);
        Assert.Equal(LeaveRequestType.Vacation, found.Type);
        Assert.Equal(LeaveRequestStatus.Pending, found.Status);
        Assert.Equal(new DateOnly(2026, 12, 14), found.StartDate);
        Assert.Equal(new DateOnly(2026, 12, 18), found.EndDate);
        Assert.Equal(5, found.Days);
        Assert.Equal("Viaje familiar", found.Notes);
        Assert.Null(found.RejectionReason);
        Assert.True(found.ExceedsBalance);
        Assert.Equal(1, found.Version);
        Assert.Equal(Now, found.CreatedAt);
        Assert.Equal(request.Id, Assert.Single(listed).Id);
        Assert.Null(foreignFound);
        Assert.Empty(foreignListed);
    }

    [Fact]
    public async Task TwoPendingRequestsThatShareADayConflict()
    {
        var tenant = Guid.NewGuid();
        var employee = Guid.NewGuid();
        await AddAsync(NewLeaveRequest(tenant, employee, new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 18)));

        var exception = await Assert.ThrowsAsync<ResourceConflictException>(
            () => AddAsync(NewLeaveRequest(tenant, employee, new DateOnly(2026, 12, 18), new DateOnly(2026, 12, 22))));

        Assert.Equal(PayrollErrorCodes.VacationOverlap, exception.Code);
        var database = Assert.IsType<DbUpdateException>(exception.InnerException);
        var postgres = Assert.IsType<PostgresException>(database.InnerException);
        Assert.Equal("23P01", postgres.SqlState);
        Assert.Equal("EX_leave_requests_no_overlap", postgres.ConstraintName);
        // The day after the end does not overlap.
        await AddAsync(NewLeaveRequest(tenant, employee, new DateOnly(2026, 12, 19), new DateOnly(2026, 12, 22)));
    }

    [Fact]
    public async Task ACancelledRequestDoesNotBlockTheSameDays()
    {
        var tenant = Guid.NewGuid();
        var employee = Guid.NewGuid();
        var first = NewLeaveRequest(tenant, employee, new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 18));
        await AddAsync(first);
        await InScopeAsync(async provider =>
        {
            var tracked = await provider.GetRequiredService<ILeaveRequestRepository>().FindAsync(tenant, first.Id, Ct);
            tracked!.Cancel(Now);
            await SaveAsync(provider);
        });

        await AddAsync(NewLeaveRequest(tenant, employee, new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 18)));

        var listed = await InScopeAsync(provider => provider.GetRequiredService<ILeaveRequestRepository>()
            .ListByEmployeeAsync(tenant, employee, Ct));
        Assert.Equal(2, listed.Count);
        Assert.Single(listed, item => item.Status == LeaveRequestStatus.Cancelled);
        Assert.Single(listed, item => item.Status == LeaveRequestStatus.Pending);
    }

    [Fact]
    public async Task ALeaveRequestCountsAsAPayrollRecordOfTheEmployee()
    {
        var tenant = Guid.NewGuid();
        var employee = Guid.NewGuid();
        await AddAsync(NewLeaveRequest(tenant, employee, new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 18)));

        var own = await InScopeAsync(provider => provider.GetRequiredService<IPayrollEmployeeRecords>()
            .AnyOfEmployeeAsync(tenant, employee, Ct));
        var foreign = await InScopeAsync(provider => provider.GetRequiredService<IPayrollEmployeeRecords>()
            .AnyOfEmployeeAsync(Guid.NewGuid(), employee, Ct));

        Assert.True(own);
        Assert.False(foreign);
    }

    // The CHECK backs the rule that only a rejected request carries a reason: the entity has no way to set one yet.
    [Fact]
    public async Task ARejectionReasonOnAPendingRequestViolatesTheCheck()
    {
        var exception = await Assert.ThrowsAsync<PostgresException>(() => InScopeAsync(async provider =>
            await provider.GetRequiredService<PayrollDbContext>().Database.ExecuteSqlAsync(
                $"""
                INSERT INTO payroll.leave_requests
                    (id, tenant_id, company_id, employee_id, type, status, start_date, end_date, days, rejection_reason,
                     exceeds_balance, version, created_at, updated_at)
                VALUES ({Guid.CreateVersion7()}, {Guid.NewGuid()}, {_world.CompanyId}, {Guid.NewGuid()}, 'Vacation', 'Pending',
                    {new DateOnly(2026, 12, 14)}, {new DateOnly(2026, 12, 18)}, 5, 'No alcanza', false, 1, now(), now())
                """,
                Ct)));

        Assert.Equal("CK_leave_requests_rejection_reason", exception.ConstraintName);
    }

    [Fact]
    public async Task TheInboxSearchFiltersOrdersAndPages()
    {
        var tenant = Guid.NewGuid();
        // One employee per request: two pending requests of the same employee cannot share days.
        async Task<LeaveRequest> AskAsync(Guid tenantId, int createdMinute)
        {
            var request = LeaveRequest.CreateVacation(
                LeaveRequestId.New(), tenantId, _world.CompanyId, Guid.NewGuid(), new DateOnly(2026, 12, 14),
                new DateOnly(2026, 12, 18), 5, null, false, Now.AddMinutes(createdMinute));
            await AddAsync(request);
            return request;
        }

        var newest = await AskAsync(tenant, 3);
        var oldest = await AskAsync(tenant, 1);
        var middle = await AskAsync(tenant, 2);
        var approved = await AskAsync(tenant, 4);
        var annulled = await AskAsync(tenant, 5);
        var cancelled = await AskAsync(tenant, 6);
        await AskAsync(Guid.NewGuid(), 0);
        var vacation = NewVacation(tenant, approved.EmployeeId, new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 18));
        await AddAsync(vacation);
        await ReviewAsync(tenant, approved.Id, tracked => tracked.Approve(vacation.Id, Ana, null, Now.AddHours(1)));
        var other = NewVacation(tenant, annulled.EmployeeId, new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 18));
        await AddAsync(other);
        await ReviewAsync(tenant, annulled.Id, tracked => tracked.Approve(other.Id, Ana, null, Now.AddHours(1)));
        // The annulment is the latest change, so it comes first among the closed ones although it was asked before the cancelled one.
        await ReviewAsync(tenant, cancelled.Id, tracked => tracked.Cancel(Now.AddHours(2)));
        await ReviewAsync(tenant, annulled.Id, tracked => tracked.Annul(Ana, Now.AddHours(3)));

        Task<(IReadOnlyList<LeaveRequest> Items, int Total)> SearchAsync(
            IReadOnlyList<LeaveRequestStatus> statuses, bool oldestFirst, int page) =>
            InScopeAsync(provider => provider.GetRequiredService<ILeaveRequestRepository>()
                .SearchAsync(new LeaveRequestSearch(tenant, statuses, oldestFirst, page, 2), Ct));

        var first = await SearchAsync([LeaveRequestStatus.Pending], oldestFirst: true, page: 1);
        var second = await SearchAsync([LeaveRequestStatus.Pending], oldestFirst: true, page: 2);
        var closed = await SearchAsync(
            [LeaveRequestStatus.Cancelled, LeaveRequestStatus.Annulled], oldestFirst: false, page: 1);
        var counts = await InScopeAsync(provider => provider.GetRequiredService<ILeaveRequestRepository>()
            .CountByStatusAsync(tenant, Ct));

        Assert.Equal([oldest.Id, middle.Id], first.Items.Select(item => item.Id));
        Assert.Equal(3, first.Total);
        Assert.Equal([newest.Id], second.Items.Select(item => item.Id));
        Assert.Equal([annulled.Id, cancelled.Id], closed.Items.Select(item => item.Id));
        Assert.Equal(2, closed.Total);
        Assert.Equal(
            new Dictionary<LeaveRequestStatus, int>
            {
                [LeaveRequestStatus.Pending] = 3,
                [LeaveRequestStatus.Approved] = 1,
                [LeaveRequestStatus.Cancelled] = 1,
                [LeaveRequestStatus.Annulled] = 1,
            },
            counts);
    }

    private async Task ReviewAsync(Guid tenantId, LeaveRequestId id, Action<LeaveRequest> review) =>
        await InScopeAsync(async provider =>
        {
            var tracked = await provider.GetRequiredService<ILeaveRequestRepository>().FindAsync(tenantId, id, Ct);
            review(tracked!);
            await SaveAsync(provider);
        });

    private Task<LeaveRequest?> LoadRequestAsync(Guid tenantId, LeaveRequestId id) =>
        InScopeAsync(provider => provider.GetRequiredService<ILeaveRequestRepository>().FindAsync(tenantId, id, Ct));

    [Fact]
    public async Task AReviewedRequestRoundTripsItsReview()
    {
        var tenant = Guid.NewGuid();
        var employee = Guid.NewGuid();
        var vacation = NewVacation(tenant, employee, new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 18));
        await AddAsync(vacation);
        var request = NewLeaveRequest(tenant, employee, new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 18));
        await AddAsync(request);
        var reviewedAt = Now.AddHours(1);
        var annulledAt = Now.AddHours(2);

        await ReviewAsync(tenant, request.Id, tracked => tracked.Approve(vacation.Id, Ana, null, reviewedAt));
        var approved = await LoadRequestAsync(tenant, request.Id);
        await ReviewAsync(tenant, request.Id, tracked => tracked.Annul(Ana, annulledAt));
        var annulled = await LoadRequestAsync(tenant, request.Id);

        Assert.NotNull(approved);
        Assert.Equal(LeaveRequestStatus.Approved, approved.Status);
        Assert.Equal(vacation.Id, approved.VacationId);
        Assert.Equal(Ana.SubjectId, approved.ReviewedBy);
        Assert.Equal("Ana Gómez", approved.ReviewedByName);
        Assert.Equal(reviewedAt, approved.ReviewedAt);
        Assert.NotNull(annulled);
        Assert.Equal(LeaveRequestStatus.Annulled, annulled.Status);
        Assert.Null(annulled.VacationId);
        Assert.Equal(Ana.SubjectId, annulled.AnnulledBy);
        Assert.Equal("Ana Gómez", annulled.AnnulledByName);
        Assert.Equal(annulledAt, annulled.AnnulledAt);
        Assert.Equal(reviewedAt, annulled.ReviewedAt);
    }

    [Fact]
    public async Task DeletingTheVacationOfAnApprovedRequestLeavesItWithoutVacation()
    {
        var tenant = Guid.NewGuid();
        var employee = Guid.NewGuid();
        var vacation = NewVacation(tenant, employee, new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 18));
        await AddAsync(vacation);
        var request = NewLeaveRequest(tenant, employee, new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 18));
        await AddAsync(request);
        await ReviewAsync(tenant, request.Id, tracked => tracked.Approve(vacation.Id, Ana, null, Now));

        await InScopeAsync(async provider =>
        {
            var repository = provider.GetRequiredService<IVacationRepository>();
            repository.Remove((await repository.FindAsync(tenant, vacation.Id, Ct))!);
            await SaveAsync(provider);
        });

        var found = await LoadRequestAsync(tenant, request.Id);
        Assert.NotNull(found);
        Assert.Equal(LeaveRequestStatus.Approved, found.Status);
        Assert.Null(found.VacationId);
    }

    // The CHECKs back the invariants of the entity for a write that does not go through it.
    private async Task<string?> ViolatedByAReviewRowAsync(
        string status, Guid? vacationId = null, DateTimeOffset? reviewedAt = null)
    {
        var exception = await Assert.ThrowsAsync<PostgresException>(() => InScopeAsync(async provider =>
            await provider.GetRequiredService<PayrollDbContext>().Database.ExecuteSqlAsync(
                $"""
                INSERT INTO payroll.leave_requests
                    (id, tenant_id, company_id, employee_id, type, status, start_date, end_date, days,
                     exceeds_balance, version, created_at, updated_at, vacation_id, reviewed_at)
                VALUES ({Guid.CreateVersion7()}, {Guid.NewGuid()}, {_world.CompanyId}, {Guid.NewGuid()}, 'Vacation', {status},
                    {new DateOnly(2026, 12, 14)}, {new DateOnly(2026, 12, 18)}, 5, false, 1, now(), now(), {vacationId}::uuid,
                    {reviewedAt}::timestamptz)
                """,
                Ct)));
        return exception.ConstraintName;
    }

    [Fact]
    public async Task ARejectedRequestWithoutReasonViolatesTheCheck() =>
        Assert.Equal("CK_leave_requests_rejected_reason", await ViolatedByAReviewRowAsync("Rejected", reviewedAt: Now));

    [Fact]
    public async Task AVacationOnAPendingRequestViolatesTheCheck()
    {
        var vacation = NewVacation(Guid.NewGuid(), Guid.NewGuid(), new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 18));
        await AddAsync(vacation);

        Assert.Equal("CK_leave_requests_vacation", await ViolatedByAReviewRowAsync("Pending", vacation.Id.Value));
    }

    [Fact]
    public async Task AnApprovedRequestWithoutReviewViolatesTheCheck() =>
        Assert.Equal("CK_leave_requests_reviewed", await ViolatedByAReviewRowAsync("Approved"));

    [Fact]
    public async Task AnAnnulledRequestWithoutAnnulmentViolatesTheCheck() =>
        Assert.Equal("CK_leave_requests_annulled", await ViolatedByAReviewRowAsync("Annulled", reviewedAt: Now));

    [Fact]
    public async Task AResultKeepsItsVacationDaysAndPhotos()
    {
        var tenant = Guid.NewGuid();
        var period = NewPeriod(tenant);
        await AddAsync(period);
        var employee = Guid.NewGuid();
        var vacationId = Guid.NewGuid();
        VacationPhoto[] photos =
        [
            new(
                vacationId, 3_000_000m, new DateOnly(2026, 1, 15), 2_800_000m, VacationIbcSource.Typed,
                [
                    new VacationQuincenaDays(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 15), 2),
                    new VacationQuincenaDays(new DateOnly(2026, 12, 16), new DateOnly(2026, 12, 31), 9),
                ],
                [new VacationMonthAdvance(new DateOnly(2026, 12, 1), 900_000m, 36_000m, 36_000m, 0m)]),
        ];

        await InScopeAsync(async provider =>
        {
            await provider.GetRequiredService<IPayrollResultStore>()
                .ReplaceAllAsync(tenant, period.Id, [ResultOf(employee, "Ana Pérez", 875_453m, vacationDays: 2, photos: photos, absenceDays: 3)], Ct);
            await SaveAsync(provider);
        });
        var read = await InScopeAsync(provider => provider.GetRequiredService<IPayrollResultStore>().FindAsync(tenant, period.Id, employee, Ct));

        // Block A left `0, []` placeholders when the row is read: a result with days and a photo must come back identical.
        Assert.NotNull(read);
        Assert.Equal(2, read.Liquidation.VacationDays);
        Assert.Equal(3, read.Liquidation.AbsenceDays);
        var photo = Assert.Single(read.Liquidation.VacationPhotos);
        Assert.Equal(vacationId, photo.VacationId);
        Assert.Equal(3_000_000m, photo.SalaryAtStart);
        Assert.Equal(new DateOnly(2026, 1, 15), photo.SalaryRecordDate);
        Assert.Equal(2_800_000m, photo.PreviousMonthIbc);
        Assert.Equal(VacationIbcSource.Typed, photo.PreviousIbcSource);
        Assert.Equal(
            [(new DateOnly(2026, 12, 1), 2), (new DateOnly(2026, 12, 16), 9)],
            photo.Quincenas.Select(item => (item.Start, item.Days)));
        var month = Assert.Single(photo.Months);
        Assert.Equal(new VacationMonthAdvance(new DateOnly(2026, 12, 1), 900_000m, 36_000m, 36_000m, 0m), month);
    }

    [Fact]
    public async Task ThePreviousPodInsertsAnInputAndAConceptWithoutTheIncomeMarks()
    {
        var tenant = Guid.NewGuid();
        var period = NewPeriod(tenant);
        await AddAsync(period);
        var employee = Guid.NewGuid();
        var conceptId = Guid.CreateVersion7();

        // Exactly the columns the previous version names.
        await InScopeAsync(async provider =>
        {
            var context = provider.GetRequiredService<Modules.Payroll.Infrastructure.Persistence.PayrollDbContext>();
            await context.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO payroll.period_inputs (id, period_id, employee_id, concept_id, kind, hours, amount, salary_constitutive, position)
                VALUES ({Guid.CreateVersion7()}, {period.Id.Value}, {employee}, {Commissions}, 'Income', NULL, 1000, false, 0)
                """,
                Ct);
            await context.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO payroll.concepts
                    (id, tenant_id, company_id, kind, name, normalized_name, default_salary_constitutive, multiplier, version, created_at, updated_at)
                VALUES ({conceptId}, {tenant}, {_world.CompanyId}, 'Income', 'Auxilio', 'AUXILIO', false, NULL, 1, now(), now())
                """,
                Ct);
        });

        var input = Assert.Single((await LoadAsync(tenant, period.Id))!.Inputs);
        var concept = await InScopeAsync(provider => provider.GetRequiredService<IPayrollConceptRepository>()
            .FindAsync(tenant, _world.CompanyId, new PayrollConceptId(conceptId), Ct));
        Assert.False(input.Occasional);
        Assert.False(input.AlreadyPaid);
        Assert.False(concept!.DefaultOccasional);
    }

    [Fact]
    public async Task TheIncomeMarksAreOnlyForIncomesAndOccasionalOnlyForNonSalary()
    {
        async Task<string?> ViolationOf(PeriodInputDraft draft)
        {
            var period = NewPeriod(Guid.NewGuid());
            period.ReplaceInputs(Guid.NewGuid(), [draft], Ana, Now);
            var exception = await Record.ExceptionAsync(() => AddAsync(period));
            return ((exception as DbUpdateException)?.InnerException as PostgresException)?.ConstraintName;
        }

        const string marks = "CK_period_inputs_marks";
        Assert.Equal(marks, await ViolationOf(new PeriodInputDraft(Commissions, ConceptKind.Income, null, 1m, true, Occasional: true)));
        Assert.Equal(marks, await ViolationOf(new PeriodInputDraft(Commissions, ConceptKind.Income, null, 1m, null, Occasional: true)));
        Assert.Equal(marks, await ViolationOf(new PeriodInputDraft(SystemConcepts.All.Single(item => item.Key == SystemConceptKey.OtherDeduction).Id, ConceptKind.Deduction, null, 1m, null, AlreadyPaid: true)));
        Assert.Equal(marks, await ViolationOf(new PeriodInputDraft(SystemConcepts.All[0].Id, ConceptKind.Overtime, 1m, null, null, AlreadyPaid: true)));
        Assert.Null(await ViolationOf(new PeriodInputDraft(Commissions, ConceptKind.Income, null, 1m, true, AlreadyPaid: true)));
        Assert.Null(await ViolationOf(new PeriodInputDraft(Commissions, ConceptKind.Income, null, 1m, false, Occasional: true, AlreadyPaid: true)));
    }

    [Fact]
    public async Task AMonthSavedBeforeTheOccasionalIncomeReadsZero()
    {
        var tenant = Guid.NewGuid();
        var period = NewPeriod(tenant);
        await AddAsync(period);
        var employee = Guid.NewGuid();
        await InScopeAsync(async provider =>
        {
            await provider.GetRequiredService<IPayrollResultStore>()
                .ReplaceAllAsync(tenant, period.Id, [ResultOf(employee, "Ana Pérez", 875_453m)], Ct);
            await SaveAsync(provider);
        });
        await InScopeAsync(async provider =>
        {
            var context = provider.GetRequiredService<Modules.Payroll.Infrastructure.Persistence.PayrollDbContext>();
            var changed = await context.Database.ExecuteSqlAsync(
                $"UPDATE payroll.employee_results SET month = month - 'occasionalIncome' WHERE period_id = {period.Id.Value} AND month ? 'occasionalIncome'",
                Ct);
            Assert.Equal(1, changed);
        });

        var read = await InScopeAsync(provider => provider.GetRequiredService<IPayrollResultStore>().FindAsync(tenant, period.Id, employee, Ct));

        Assert.Equal(0m, read!.Liquidation.Month.OccasionalIncome);
        Assert.Equal(15, read.Liquidation.Month.WorkedDays);
    }

    [Fact]
    public async Task AResultSavedBeforeVacationsReadsZeroAndNoPhotos()
    {
        var tenant = Guid.NewGuid();
        var period = NewPeriod(tenant);
        await AddAsync(period);
        var employee = Guid.NewGuid();
        await InScopeAsync(async provider =>
        {
            await provider.GetRequiredService<IPayrollResultStore>()
                .ReplaceAllAsync(tenant, period.Id, [ResultOf(employee, "Ana Pérez", 875_453m)], Ct);
            await SaveAsync(provider);
        });
        // The row as a pod from before this change wrote it: the new columns at their defaults and a summary without vacationPay.
        await InScopeAsync(async provider =>
        {
            var context = provider.GetRequiredService<Modules.Payroll.Infrastructure.Persistence.PayrollDbContext>();
            await context.Database.ExecuteSqlAsync(
                $"UPDATE payroll.employee_results SET vacation_photos = '[]'::jsonb, vacation_days = 0, absence_days = 0, summary = summary - 'vacationPay' - 'absencePay' WHERE period_id = {period.Id.Value}",
                Ct);
        });

        var read = await InScopeAsync(provider => provider.GetRequiredService<IPayrollResultStore>().FindAsync(tenant, period.Id, employee, Ct));

        Assert.NotNull(read);
        Assert.Equal(0, read.Liquidation.VacationDays);
        Assert.Empty(read.Liquidation.VacationPhotos);
        Assert.Equal(0m, read.Liquidation.Summary.VacationPay);
        Assert.Equal((0, 0m), (read.Liquidation.AbsenceDays, read.Liquidation.Summary.AbsencePay));
    }

    // Spec 2026-12-14 (incapacidades y licencias): el Soporte de la incapacidad y la ausencia que crea la aprobación.
    private LeaveRequest NewIllness(
        Guid tenantId, Guid employeeId, Guid fileId, DateOnly start, DateOnly end, bool isExtension = false) =>
        LeaveRequest.CreateAbsence(
            LeaveRequestId.New(), tenantId, _world.CompanyId, employeeId, LeaveRequestType.GeneralIllness, start, end, isExtension,
            new LeaveAttachment(fileId, "incapacidad-eps.pdf"), null, Now);

    private static Absence NewAbsenceOf(LeaveRequest request) =>
        Absence.Create(
            AbsenceId.New(), request.TenantId, request.CompanyId, request.EmployeeId, AbsenceType.GeneralIllness, request.StartDate,
            request.EndDate, null, null, null, Now);

    private async Task AddAsync(Absence absence) =>
        await InScopeAsync(async provider =>
        {
            provider.GetRequiredService<IAbsenceRepository>().Add(absence);
            await SaveAsync(provider);
        });

    [Fact]
    public async Task AnIllnessRoundTripsItsAttachmentAndExtension()
    {
        var tenant = Guid.NewGuid();
        var employee = Guid.NewGuid();
        var fileId = Guid.CreateVersion7();
        var request = NewIllness(tenant, employee, fileId, new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 16), isExtension: true);
        await AddAsync(request);

        var found = await LoadRequestAsync(tenant, request.Id);
        var absence = NewAbsenceOf(request);
        await AddAsync(absence);
        await ReviewAsync(tenant, request.Id, tracked => tracked.ApproveAbsence(absence.Id, Ana, null, Now));
        var approved = await LoadRequestAsync(tenant, request.Id);

        Assert.NotNull(found);
        Assert.Equal(LeaveRequestType.GeneralIllness, found.Type);
        Assert.Equal(3, found.Days);
        Assert.True(found.IsExtension);
        Assert.Equal(fileId, found.AttachmentFileId);
        Assert.Equal("incapacidad-eps.pdf", found.AttachmentFileName);
        Assert.Null(found.AbsenceId);
        Assert.NotNull(approved);
        Assert.Equal(absence.Id, approved.AbsenceId);
    }

    [Fact]
    public async Task DeletingTheAbsenceOfAnApprovedIllnessLeavesItWithoutAbsence()
    {
        var tenant = Guid.NewGuid();
        var request = NewIllness(tenant, Guid.NewGuid(), Guid.CreateVersion7(), new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 16));
        await AddAsync(request);
        var absence = NewAbsenceOf(request);
        await AddAsync(absence);
        await ReviewAsync(tenant, request.Id, tracked => tracked.ApproveAbsence(absence.Id, Ana, null, Now));

        await InScopeAsync(async provider =>
        {
            var repository = provider.GetRequiredService<IAbsenceRepository>();
            repository.Remove((await repository.FindAsync(tenant, absence.Id, Ct))!);
            await SaveAsync(provider);
        });

        var found = await LoadRequestAsync(tenant, request.Id);
        Assert.NotNull(found);
        Assert.Equal(LeaveRequestStatus.Approved, found.Status);
        Assert.Null(found.AbsenceId);
    }

    private async Task<string?> ViolatedByAnAbsenceRowAsync(
        string type, Guid? fileId = null, string? fileName = null, bool isExtension = false, Guid? absenceId = null)
    {
        var exception = await Assert.ThrowsAsync<PostgresException>(() => InScopeAsync(async provider =>
            await provider.GetRequiredService<PayrollDbContext>().Database.ExecuteSqlAsync(
                $"""
                INSERT INTO payroll.leave_requests
                    (id, tenant_id, company_id, employee_id, type, status, start_date, end_date, days, exceeds_balance, version,
                     created_at, updated_at, attachment_file_id, attachment_file_name, is_extension, absence_id)
                VALUES ({Guid.CreateVersion7()}, {Guid.NewGuid()}, {_world.CompanyId}, {Guid.NewGuid()}, {type}, 'Pending',
                    {new DateOnly(2026, 12, 14)}, {new DateOnly(2026, 12, 16)}, 3, false, 1, now(), now(), {fileId}::uuid,
                    {fileName}::varchar, {isExtension}, {absenceId}::uuid)
                """,
                Ct)));
        return exception.ConstraintName;
    }

    [Fact]
    public async Task AnIllnessWithoutAttachmentViolatesTheCheck() =>
        Assert.Equal("CK_leave_requests_attachment_required", await ViolatedByAnAbsenceRowAsync("GeneralIllness"));

    [Fact]
    public async Task AHalfAttachmentViolatesTheCheck() =>
        Assert.Equal(
            "CK_leave_requests_attachment", await ViolatedByAnAbsenceRowAsync("PaidLeave", fileId: Guid.CreateVersion7()));

    [Fact]
    public async Task AVacationWithAttachmentViolatesTheCheck() =>
        Assert.Equal(
            "CK_leave_requests_attachment_type",
            await ViolatedByAnAbsenceRowAsync("Vacation", fileId: Guid.CreateVersion7(), fileName: "incapacidad-eps.pdf"));

    [Fact]
    public async Task AnExtensionOfAPaidLeaveViolatesTheCheck() =>
        Assert.Equal("CK_leave_requests_extension", await ViolatedByAnAbsenceRowAsync("PaidLeave", isExtension: true));

    [Fact]
    public async Task AnAbsenceOnAPendingRequestViolatesTheCheck()
    {
        var illness = NewIllness(
            Guid.NewGuid(), Guid.NewGuid(), Guid.CreateVersion7(), new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 16));
        var absence = NewAbsenceOf(illness);
        await AddAsync(absence);

        Assert.Equal(
            "CK_leave_requests_absence",
            await ViolatedByAnAbsenceRowAsync(
                "GeneralIllness", Guid.CreateVersion7(), "incapacidad-eps.pdf", absenceId: absence.Id.Value));
    }

    [Fact]
    public async Task AnAbsenceKeepsItsTopUpChoiceAndReason()
    {
        var tenant = Guid.NewGuid();
        var chosen = Absence.Create(
            AbsenceId.New(), tenant, _world.CompanyId, Guid.NewGuid(), AbsenceType.GeneralIllness, new DateOnly(2026, 12, 14),
            new DateOnly(2026, 12, 18), null, null, null, Now, GeneralIllnessTopUpChoice.FirstTwoDays, "Política interna de prueba");
        var plain = Absence.Create(
            AbsenceId.New(), tenant, _world.CompanyId, Guid.NewGuid(), AbsenceType.GeneralIllness, new DateOnly(2026, 12, 14),
            new DateOnly(2026, 12, 18), null, null, null, Now);
        await AddAsync(chosen);
        await AddAsync(plain);

        var (readChosen, readPlain) = await InScopeAsync(async provider =>
        {
            var repository = provider.GetRequiredService<IAbsenceRepository>();
            return (await repository.FindAsync(tenant, chosen.Id, Ct), await repository.FindAsync(tenant, plain.Id, Ct));
        });

        Assert.Equal((GeneralIllnessTopUpChoice.FirstTwoDays, "Política interna de prueba"), (readChosen!.TopUpChoice, readChosen.TopUpReason));
        Assert.Equal(GeneralIllnessTopUpChoice.CompanyPolicy, readPlain!.TopUpChoice);
        Assert.Null(readPlain.TopUpReason);
    }

    [Fact]
    public async Task AnUnknownTopUpChoiceViolatesTheCheck()
    {
        var absence = NewAbsenceOf(NewIllness(
            Guid.NewGuid(), Guid.NewGuid(), Guid.CreateVersion7(), new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 16)));
        await AddAsync(absence);

        var exception = await Assert.ThrowsAsync<PostgresException>(() => InScopeAsync(async provider =>
            await provider.GetRequiredService<PayrollDbContext>().Database.ExecuteSqlAsync(
                $"UPDATE payroll.absences SET top_up_choice = 'Always' WHERE id = {absence.Id.Value}", Ct)));

        Assert.Equal("CK_absences_top_up_choice", exception.ConstraintName);
    }

    [Fact]
    public async Task FindNamedAttachmentsGivesOnlyThoseOfTheTenant()
    {
        var tenant = Guid.NewGuid();
        var pendingFile = Guid.CreateVersion7();
        var rejectedFile = Guid.CreateVersion7();
        var foreignFile = Guid.CreateVersion7();
        await AddAsync(NewIllness(tenant, Guid.NewGuid(), pendingFile, new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 16)));
        var rejected = NewIllness(tenant, Guid.NewGuid(), rejectedFile, new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 16));
        await AddAsync(rejected);
        await ReviewAsync(tenant, rejected.Id, tracked => tracked.Reject("No corresponde", Ana, Now));
        await AddAsync(NewIllness(Guid.NewGuid(), Guid.NewGuid(), foreignFile, new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 16)));

        var named = await InScopeAsync(provider => provider.GetRequiredService<ILeaveRequestRepository>()
            .FindNamedAttachmentsAsync(tenant, [pendingFile, rejectedFile, foreignFile, Guid.CreateVersion7()], Ct));

        Assert.Equal(new[] { pendingFile, rejectedFile }.OrderBy(id => id), named.OrderBy(id => id));
    }
}

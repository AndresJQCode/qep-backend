using Modules.Payroll.Application;
using Modules.Payroll.Domain;

namespace Modules.Payroll.UnitTests;

public sealed class ConceptCatalogTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Company = Guid.Parse("01900000-0000-7000-8000-0000000000c1");
    private static readonly Guid OtherCompany = Guid.Parse("01900000-0000-7000-8000-0000000000c2");
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 15, 0, 0, TimeSpan.Zero);

    private sealed class FakeConceptRepository : IPayrollConceptRepository
    {
        public List<PayrollConcept> Stored { get; } = [];

        public Task<PayrollConcept?> FindAsync(Guid tenantId, Guid companyId, PayrollConceptId id, CancellationToken cancellationToken) =>
            Task.FromResult(Stored.FirstOrDefault(concept =>
                concept.TenantId == tenantId && concept.CompanyId == companyId && concept.Id == id));

        public Task<IReadOnlyList<PayrollConcept>> ListAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PayrollConcept>>(
                Stored.Where(concept => concept.TenantId == tenantId && concept.CompanyId == companyId).ToList());

        public void Add(PayrollConcept concept) => Stored.Add(concept);
    }

    private static PayrollConcept Custom(Guid companyId, ConceptKind kind, string name, bool? constitutive = null, decimal? multiplier = null) =>
        PayrollConcept.Create(PayrollConceptId.New(), Tenant, companyId, kind, name, constitutive, multiplier, Now);

    // Archived at 03:00 UTC of the 16th = 22:00 of the 15th in Bogotá: archived on the 15th, so it is gone from the 16th on.
    [Fact]
    public async Task ArchivedBeforeCountsTheTenantDay()
    {
        var repository = new FakeConceptRepository();
        var bonus = Custom(Company, ConceptKind.Income, "Bono", constitutive: false);
        bonus.Archive(new DateTimeOffset(2026, 11, 16, 3, 0, 0, TimeSpan.Zero));
        repository.Add(bonus);
        var catalog = await new ConceptCatalog(repository).LoadAsync(Tenant, Company, TestContext.Current.CancellationToken);
        static DateOnly Bogota(DateTimeOffset instant) => DateOnly.FromDateTime(instant.ToOffset(TimeSpan.FromHours(-5)).DateTime);

        Assert.Contains(bonus.Id.Value, catalog.ArchivedBefore(new DateOnly(2026, 11, 16), Bogota));
        Assert.DoesNotContain(bonus.Id.Value, catalog.ArchivedBefore(new DateOnly(2026, 11, 1), Bogota));
    }

    [Fact]
    public async Task SystemConceptsAreAlwaysThere()
    {
        var catalog = await new ConceptCatalog(new FakeConceptRepository()).LoadAsync(Tenant, Company, TestContext.Current.CancellationToken);

        var commissions = catalog.Find(Guid.Parse("00000000-0000-0000-0002-000000000001"));
        Assert.NotNull(commissions);
        Assert.True(commissions.System);
        Assert.Equal(SystemConceptKey.Commissions, commissions.SystemKey);
        Assert.Equal(ConceptKind.Income, commissions.Kind);
        Assert.True(commissions.DefaultSalaryConstitutive);
        Assert.Null(commissions.Multiplier);
        Assert.False(commissions.Archived);
        Assert.Equal(43, catalog.ToDtos().Count);
    }

    [Fact]
    public async Task OnlyTheFourOccasionalSystemConceptsCarryTheMark()
    {
        var catalog = await new ConceptCatalog(new FakeConceptRepository()).LoadAsync(Tenant, Company, TestContext.Current.CancellationToken);

        Assert.Equal(43, SystemConcepts.All.Count);
        Assert.Equal(4, SystemConcepts.All.Count(concept => concept.DefaultOccasional));
        Assert.All(SystemConcepts.All, concept => Assert.Equal(concept.DefaultOccasional, catalog.Find(concept.Id)!.DefaultOccasional));
        Assert.All(catalog.ToDtos(), dto => Assert.Equal(SystemConcepts.Find(dto.Id)!.DefaultOccasional, dto.DefaultOccasional));
    }

    [Fact]
    public async Task AnOwnConceptCarriesItsOccasionalDefault()
    {
        var repository = new FakeConceptRepository();
        var gift = PayrollConcept.Create(PayrollConceptId.New(), Tenant, Company, ConceptKind.Income, "Regalo", false, null, Now, true);
        repository.Add(gift);

        var catalog = await new ConceptCatalog(repository).LoadAsync(Tenant, Company, TestContext.Current.CancellationToken);

        Assert.True(catalog.Find(gift.Id.Value)!.DefaultOccasional);
        Assert.True(catalog.ToDtos()[^1].DefaultOccasional);
    }

    // A pod from before this change can turn the classification around without knowing the mark (spec, «Persistencia»): the column
    // stays true and the catalog must read it as not occasional.
    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public async Task AnInvalidCombinationIsReadAsNotOccasional(bool? constitutive)
    {
        var repository = new FakeConceptRepository();
        var gift = PayrollConcept.Create(PayrollConceptId.New(), Tenant, Company, ConceptKind.Income, "Regalo", false, null, Now, true);
        typeof(PayrollConcept).GetProperty(nameof(PayrollConcept.DefaultSalaryConstitutive))!.SetValue(gift, constitutive);
        repository.Add(gift);

        var catalog = await new ConceptCatalog(repository).LoadAsync(Tenant, Company, TestContext.Current.CancellationToken);

        Assert.True(gift.DefaultOccasional);
        Assert.False(catalog.Find(gift.Id.Value)!.DefaultOccasional);
        Assert.False(catalog.ToDtos()[^1].DefaultOccasional);
    }

    [Fact]
    public async Task ACustomConceptOfAnotherCompanyIsNotFound()
    {
        var repository = new FakeConceptRepository();
        var foreign = Custom(OtherCompany, ConceptKind.Income, "Bono de otra empresa", constitutive: false);
        var own = Custom(Company, ConceptKind.Income, "Auxilio de alimentación", constitutive: false);
        repository.Add(foreign);
        repository.Add(own);

        var catalog = await new ConceptCatalog(repository).LoadAsync(Tenant, Company, TestContext.Current.CancellationToken);

        Assert.Null(catalog.Find(foreign.Id.Value));
        var resolved = catalog.Find(own.Id.Value);
        Assert.NotNull(resolved);
        Assert.False(resolved.System);
        Assert.Null(resolved.SystemKey);
        Assert.Equal("Auxilio de alimentación", resolved.Name);
    }

    [Fact]
    public async Task TheSystemConceptsComeFirstInTheContractOrder()
    {
        var repository = new FakeConceptRepository();
        repository.Add(Custom(Company, ConceptKind.Deduction, "Libranza"));
        repository.Add(Custom(Company, ConceptKind.Overtime, "Hora extra especial", multiplier: 1.4m));
        var archived = Custom(Company, ConceptKind.Overtime, "Antigua", multiplier: 2m);
        archived.Archive(Now);
        repository.Add(archived);

        var dtos = (await new ConceptCatalog(repository).LoadAsync(Tenant, Company, TestContext.Current.CancellationToken)).ToDtos();

        Assert.Equal(SystemConcepts.All.Select(concept => concept.Id), dtos.Take(43).Select(dto => dto.Id));
        Assert.All(dtos.Take(43), dto => Assert.True(dto.System));
        Assert.Equal(["Antigua", "Hora extra especial", "Libranza"], dtos.Skip(43).Select(dto => dto.Name));
        Assert.True(dtos[43].Archived);
        Assert.Equal(1.4m, dtos[44].Multiplier);
        // El del sistema no se edita: sin versión; el propio sí la trae.
        Assert.Null(dtos[0].Version);
        Assert.NotNull(dtos[44].Version);
    }

    private static readonly Guid Celular = Guid.Parse("00000000-0000-0000-0003-000000000006");

    private static async Task<ConceptCatalogSnapshot> LoadAsync(params PayrollConcept[] own)
    {
        var repository = new FakeConceptRepository();
        repository.Stored.AddRange(own);
        return await new ConceptCatalog(repository).LoadAsync(Tenant, Company, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AnActiveOwnHomonymHidesTheSystemConceptButItStillResolves()
    {
        // Another case and without the accent: the same normalized name.
        var own = Custom(Company, ConceptKind.Deduction, "  CELULAR ");

        var catalog = await LoadAsync(own);

        var dtos = catalog.ToDtos();
        Assert.Equal(43, dtos.Count);
        Assert.DoesNotContain(dtos, dto => dto.Id == Celular);
        Assert.Contains(dtos, dto => dto.Id == own.Id.Value && !dto.System);
        var system = catalog.Find(Celular)!;
        Assert.True(system.System);
        Assert.False(system.Archived);
        Assert.Equal(own.Id.Value, catalog.FindActiveByName("celular")!.Id);
    }

    [Fact]
    public async Task AnActiveOwnHomonymWithOtherAccentsAlsoHidesIt()
    {
        var own = Custom(Company, ConceptKind.Deduction, "Prestamo");

        var catalog = await LoadAsync(own);

        Assert.DoesNotContain(catalog.ToDtos(), dto => dto.Id == Guid.Parse("00000000-0000-0000-0003-000000000012"));
        Assert.Equal(own.Id.Value, catalog.FindActiveByName("PRÉSTAMO")!.Id);
    }

    [Fact]
    public async Task AnArchivedOwnHomonymLetsTheSystemConceptBack()
    {
        var own = Custom(Company, ConceptKind.Deduction, "Celular");
        own.Archive(Now);

        var catalog = await LoadAsync(own);

        var dtos = catalog.ToDtos();
        Assert.Equal(44, dtos.Count);
        Assert.Contains(dtos, dto => dto.Id == Celular);
        Assert.Equal(Celular, catalog.FindActiveByName("Celular")!.Id);
        Assert.Equal(own.Id.Value, catalog.Find(own.Id.Value)!.Id);
        Assert.True(catalog.Find(own.Id.Value)!.Archived);
        Assert.Equal(Celular, catalog.Find(Celular)!.Id);
    }

    [Fact]
    public async Task AReactivatedOwnHomonymHidesTheSystemConceptAgain()
    {
        var own = Custom(Company, ConceptKind.Deduction, "Celular");
        own.Archive(Now);
        own.Unarchive(Now);

        var catalog = await LoadAsync(own);

        Assert.DoesNotContain(catalog.ToDtos(), dto => dto.Id == Celular);
        Assert.Equal(own.Id.Value, catalog.FindActiveByName("Celular")!.Id);
        Assert.NotNull(catalog.Find(Celular));
    }

    [Fact]
    public async Task AnOwnHomonymOfAnotherKindKeepsBothOnTheScreenAndWinsInTheExcel()
    {
        var own = Custom(Company, ConceptKind.Income, "Celular", constitutive: false);

        var catalog = await LoadAsync(own);

        var dtos = catalog.ToDtos();
        Assert.Equal(44, dtos.Count);
        Assert.Contains(dtos, dto => dto.Id == Celular);
        Assert.Contains(dtos, dto => dto.Id == own.Id.Value);
        Assert.Equal(own.Id.Value, catalog.FindActiveByName("Celular")!.Id);
        Assert.NotNull(catalog.Find(Celular));
        Assert.NotNull(catalog.Find(own.Id.Value));
    }

    [Fact]
    public async Task AnOwnHomonymOfAnotherCompanyChangesNothing()
    {
        var foreign = Custom(OtherCompany, ConceptKind.Deduction, "Celular");

        var catalog = await LoadAsync(foreign);

        Assert.Equal(43, catalog.ToDtos().Count);
        Assert.Contains(catalog.ToDtos(), dto => dto.Id == Celular);
        Assert.Equal(Celular, catalog.FindActiveByName("Celular")!.Id);
    }

    // The twelve of today keep winning in the Excel, so no file that works today changes of concept.
    [Fact]
    public async Task AnOwnDeductionCalledLikeATodayIncomeStillLosesInTheExcel()
    {
        var own = Custom(Company, ConceptKind.Deduction, "Comisiones");

        var catalog = await LoadAsync(own);

        Assert.Equal(Guid.Parse("00000000-0000-0000-0002-000000000001"), catalog.FindActiveByName("Comisiones")!.Id);
        Assert.Contains(catalog.ToDtos(), dto => dto.Id == own.Id.Value);
    }

    [Fact]
    public async Task ANewSystemNameResolvesByNameWhenThereIsNoHomonym()
    {
        var catalog = await LoadAsync();

        Assert.Equal(Celular, catalog.FindActiveByName("celular")!.Id);
        Assert.Equal(SystemConceptKey.IncomeTaxWithholding, catalog.FindActiveByName("retencion en la fuente")!.SystemKey);
    }

    [Fact]
    public async Task TheTemplateListsTheFortyThreeNamesOfANewCompany()
    {
        var names = (await LoadAsync()).ImportableNames();

        Assert.Equal(SystemConcepts.All.Select(concept => concept.Name), names);
    }

    // «Préstamo» (system deduction) and «Prestamo» (own income) are the same name for the Excel: only the one the Excel resolves is
    // listed, so what the person picks is what is imported. The own one wins (D-3).
    [Fact]
    public async Task TheTemplateListsAHomonymOfAnotherKindOnlyOnce()
    {
        var own = Custom(Company, ConceptKind.Income, "Prestamo", constitutive: false);

        var names = (await LoadAsync(own)).ImportableNames();

        Assert.Single(names, name => PayrollText.Fold(name) == "prestamo");
        Assert.Contains("Prestamo", names);
        Assert.DoesNotContain("Préstamo", names);
        Assert.Equal(43, names.Count);
    }

    [Fact]
    public async Task TheTemplateListsAnActiveHomonymOnceAndSkipsArchivedOwnOnes()
    {
        var active = Custom(Company, ConceptKind.Deduction, "celular");
        var archived = Custom(Company, ConceptKind.Deduction, "Libranza vieja");
        archived.Archive(Now);

        var names = (await LoadAsync(active, archived)).ImportableNames();

        Assert.Single(names, name => PayrollText.Fold(name) == "celular");
        Assert.DoesNotContain("Libranza vieja", names);
        Assert.Equal(43, names.Count);
    }
}

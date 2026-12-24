using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Domain;

namespace Modules.Projects.UnitTests;

public sealed class ServiceTypeHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeServiceTypeRepository _types = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeCatalogLookup _catalog = new();
    private readonly FakeSiigoCodes _siigo = new();

    private static readonly string[] Manager = [ProjectsPermissions.Read, ProjectsPermissions.Manage];

    private ServiceTypeComposer Composer(IEnumerable<TenantModuleKey>? modules = null) =>
        new(_catalog, _siigo, new FakeTenantModules(modules));

    private CreateServiceTypeHandler CreateHandler() =>
        new(
            new FakeExecutionContext(Tenant, Manager),
            new FakeTenantModules(),
            new FakeClock(Now),
            _types,
            _unitOfWork,
            _audit,
            new ServiceTypeWriteValidator(),
            new ServiceVariantResolver(_catalog),
            Composer());

    private UpdateServiceTypeHandler UpdateHandler() =>
        new(
            new FakeExecutionContext(Tenant, Manager),
            new FakeTenantModules(),
            new FakeClock(Now),
            _types,
            _unitOfWork,
            _audit,
            new ServiceTypeWriteValidator(),
            new ServiceVariantResolver(_catalog),
            Composer());

    private ArchiveServiceTypeHandler ArchiveHandler() =>
        new(new FakeExecutionContext(Tenant, Manager), new FakeTenantModules(), new FakeClock(Now), _types, _unitOfWork, _audit, Composer());

    private ServiceType Saved(string name, ProjectsVariantFacts facts, bool isDefault = false)
    {
        var type = ServiceType.Create(
            Tenant, name, new ServiceVariantSnapshot(facts.VariantId, facts.ProductId, facts.Name, facts.Code), Now.AddDays(-1));
        if (isDefault)
        {
            type.MarkDefault(Now.AddDays(-1));
        }

        _types.Stored.Add(type);
        return type;
    }

    public static TheoryData<string> NotAnActiveService => new() { "missing", "not a service", "inactive" };

    [Theory]
    [MemberData(nameof(NotAnActiveService))]
    public async Task AVariantThatIsNotAnActiveServiceIsVariantInvalid(string scenario)
    {
        var variantId = scenario switch
        {
            "not a service" => _catalog.Add(isService: false).VariantId,
            "inactive" => _catalog.Add(isActive: false).VariantId,
            _ => Guid.CreateVersion7(),
        };

        var exception = await Assert.ThrowsAsync<ProjectsDomainException>(() => CreateHandler().HandleAsync(
            new CreateServiceTypeCommand(Tenant, new ServiceTypeWriteRequest("Desarrollo", variantId, false)), CancellationToken.None));

        Assert.Equal("projects.service_type.variant_invalid", exception.Code);
        Assert.Equal(["VariantId"], exception.FieldErrors.Keys);
        Assert.Empty(_types.Stored);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task MarkingANewDefaultUnmarksThePreviousOne()
    {
        var current = Saved("Soporte", _catalog.Add("Soporte", "SRV-002"), isDefault: true);
        var variant = _catalog.Add();

        var created = await CreateHandler().HandleAsync(
            new CreateServiceTypeCommand(Tenant, new ServiceTypeWriteRequest("Desarrollo", variant.VariantId, true)), CancellationToken.None);

        Assert.False(current.IsDefault);
        Assert.True(created.IsDefault);
        var added = Assert.Single(_types.Stored, type => type.Id == created.Id);
        Assert.True(added.IsDefault);
        Assert.Equal(1, _unitOfWork.TransactionsBegun);
        Assert.Equal(1, _unitOfWork.Commits);
        Assert.Contains(_audit.Entries, entry => entry.Action == "projects.service_type.created" && entry.ResourceId == created.Id.ToString());
    }

    [Fact]
    public async Task UpdatingWithoutChangingTheVariantDoesNotRevalidateIt()
    {
        var facts = _catalog.Add(isActive: false);
        var type = Saved("Desarrollo", facts);

        var renamed = await UpdateHandler().HandleAsync(
            new UpdateServiceTypeCommand(Tenant, type.Id, new ServiceTypeWriteRequest("Desarrollo web", facts.VariantId, false)),
            CancellationToken.None);

        Assert.Equal("Desarrollo web", renamed.Name);
        Assert.Equal("Desarrollo web", type.Name);

        var otherInactive = _catalog.Add("Otro", "SRV-009", isActive: false);
        var exception = await Assert.ThrowsAsync<ProjectsDomainException>(() => UpdateHandler().HandleAsync(
            new UpdateServiceTypeCommand(Tenant, type.Id, new ServiceTypeWriteRequest("Desarrollo web", otherInactive.VariantId, false)),
            CancellationToken.None));
        Assert.Equal("projects.service_type.variant_invalid", exception.Code);
    }

    [Fact]
    public async Task UpdatingWithIsDefaultFalseUnmarksTheDefault()
    {
        var facts = _catalog.Add();
        var type = Saved("Desarrollo", facts, isDefault: true);

        var result = await UpdateHandler().HandleAsync(
            new UpdateServiceTypeCommand(Tenant, type.Id, new ServiceTypeWriteRequest("Desarrollo", facts.VariantId, false)),
            CancellationToken.None);

        Assert.False(result.IsDefault);
        Assert.False(type.IsDefault);
    }

    [Fact]
    public async Task AServiceTypeOfAnotherIdIsNotFound()
    {
        var facts = _catalog.Add();

        var exception = await Assert.ThrowsAsync<BuildingBlocks.Application.ResourceNotFoundException>(() => UpdateHandler().HandleAsync(
            new UpdateServiceTypeCommand(Tenant, Guid.CreateVersion7(), new ServiceTypeWriteRequest("X", facts.VariantId, false)),
            CancellationToken.None));

        Assert.Equal("projects.service_type.not_found", exception.Code);
    }

    [Fact]
    public async Task TheDtoTakesNameCodeAndTaxFromTheCatalogAndFallsBackToTheSnapshot()
    {
        var present = _catalog.Add("Desarrollo vigente", "SRV-NEW", tax: 19, taxKind: "IVA");
        var gone = _catalog.Add("Soporte guardado", "SRV-OLD");
        Saved("A presente", present);
        Saved("B ausente", gone);
        _catalog.Variants.Remove(gone.VariantId);
        // El catálogo cambió después de guardar el tipo: la foto dice otra cosa.
        _types.Stored[0].Update("A presente", new ServiceVariantSnapshot(present.VariantId, present.ProductId, "Nombre viejo", "VIEJO"), Now);

        var list = await new ListServiceTypesHandler(
                new FakeExecutionContext(Tenant, ProjectsPermissions.Read), new FakeTenantModules(), _types, Composer())
            .HandleAsync(new ListServiceTypesQuery(Tenant), CancellationToken.None);

        var first = list[0];
        Assert.Equal(("Desarrollo vigente", "SRV-NEW", 19, "IVA", true), (first.VariantName, first.VariantCode, first.TaxPercentage, first.TaxKind, first.VariantAvailable));
        var second = list[1];
        Assert.Equal(("Soporte guardado", "SRV-OLD", null, null, false), (second.VariantName, second.VariantCode, second.TaxPercentage, second.TaxKind, second.VariantAvailable));
    }

    [Fact]
    public async Task SiigoCodeIsNullWithTheSiigoModuleOffAndWithoutLink()
    {
        var linked = _catalog.Add("Con vínculo", "SRV-L");
        var unlinked = _catalog.Add("Sin vínculo", "SRV-U");
        var typeLinked = Saved("Con vínculo", linked);
        var typeUnlinked = Saved("Sin vínculo", unlinked);
        _siigo.Codes[linked.VariantId] = "S-100";
        TenantModuleKey[] withSiigo = [.. TenantModuleKeys.All];
        TenantModuleKey[] withoutSiigo =
            [.. TenantModuleKeys.All.Where(key => key != TenantModuleKeys.Siigo && key != TenantModuleKeys.Invoicing)];

        var off = await Composer(withoutSiigo).ComposeAsync(Tenant, [typeLinked, typeUnlinked], CancellationToken.None);
        Assert.All(off, dto => Assert.Null(dto.SiigoCode));
        Assert.Equal(0, _siigo.Calls);

        var on = await Composer(withSiigo).ComposeAsync(Tenant, [typeLinked, typeUnlinked], CancellationToken.None);
        Assert.Equal("S-100", on.Single(dto => dto.Id == typeLinked.Id).SiigoCode);
        Assert.Null(on.Single(dto => dto.Id == typeUnlinked.Id).SiigoCode);
    }

    // Tarjeta 516: con sólo «invoicing» prendido las rutas de Siigo siguen respondiendo, así que el código de Siigo también se muestra.
    [Fact]
    public async Task SiigoCodeShowsWithOnlyTheInvoicingModuleOn()
    {
        var linked = _catalog.Add("Con vínculo", "SRV-L");
        var typeLinked = Saved("Con vínculo", linked);
        _siigo.Codes[linked.VariantId] = "S-100";
        TenantModuleKey[] onlyInvoicing =
            [.. TenantModuleKeys.All.Where(key => key != TenantModuleKeys.Siigo)];
        Assert.Contains(TenantModuleKeys.Invoicing, onlyInvoicing);

        var result = await Composer(onlyInvoicing).ComposeAsync(Tenant, [typeLinked], CancellationToken.None);

        Assert.Equal("S-100", result.Single().SiigoCode);
    }

    [Fact]
    public async Task ArchivingTwiceDoesNotAuditTwice()
    {
        var type = Saved("Desarrollo", _catalog.Add());
        var command = new ArchiveServiceTypeCommand(Tenant, type.Id);

        var first = await ArchiveHandler().HandleAsync(command, CancellationToken.None);
        var versionAfterFirst = type.Version;
        var second = await ArchiveHandler().HandleAsync(command, CancellationToken.None);

        Assert.True(first.Archived);
        Assert.True(second.Archived);
        Assert.Equal(versionAfterFirst, type.Version);
        Assert.Single(_audit.Entries, entry => entry.Action == "projects.service_type.archived");
    }
}

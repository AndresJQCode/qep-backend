using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>Los compositores de la consola que se arman sobre los mismos dobles que los de tareas.</summary>
internal sealed partial class TaskWorld
{
    public AdjustmentDtoComposer AdjustmentComposer() =>
        new(
            Context(), new FakeWarehouses(this), new FakeCatalog(this), new FakeLots(this), new FakeProfiles(this), ActorNamer(),
            new FakeOwners(this));

    // Las novedades de estas pruebas no traen documento de entrada, ajuste ni fotos: sus puertos no se llaman.
    public IncidentDtoComposer IncidentComposer() =>
        new(
            Context(), new FakeWarehouses(this), new FakeCatalog(this), new FakeLots(this), new FakeMembers(this), new FakeTasks(this),
            new FakeProfiles(this), null!, new IncidentReferenceReader(new FakeTasks(this), null!, new FakeEvidence()));

    public MovementActorNamer ActorNamer() => new(new FakeMembers(this));

    public IWmsCatalogReader Catalog() => new FakeCatalog(this);

    public IVariantProfileRepository Profiles() => new FakeProfiles(this);

    public static IWmsProvisioner Provisioner() => new FakeProvisioner();

    public IVariantStockProbe StockProbe() => new FakeStockProbe(this);

    /// <summary>Lo que el catálogo devuelve a la búsqueda de variantes, y con qué argumentos se le pidió.</summary>
    public List<WmsVariantSnapshot> CatalogHits { get; } = [];

    public List<(string? Search, bool ActiveOnly, IReadOnlyCollection<Guid>? OnlyVariantIds, int Page, int PageSize)> CatalogSearches { get; } = [];

    public int StockProbeReads { get; set; }

    private sealed class FakeProvisioner : IWmsProvisioner
    {
        public Task EnsureAsync(Guid tenantId, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeStockProbe(TaskWorld world) : IVariantStockProbe
    {
        public Task<bool> HasStockAsync(Guid tenantId, Guid variantId, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlySet<Guid>> HasStockForManyAsync(Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken ct)
        {
            world.StockProbeReads++;
            return Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());
        }
    }

    /// <summary>Lecturas del listado de dueños: como <see cref="ProfileReads"/>, van aparte de <see cref="Log"/>.</summary>
    public int OwnerReads { get; set; }

    private sealed class FakeOwners(TaskWorld world) : IOwnerRepository
    {
        public Task<IReadOnlyList<Owner>> ListAsync(Guid tenantId, CancellationToken ct)
        {
            world.OwnerReads++;
            return Task.FromResult<IReadOnlyList<Owner>>([Modules.Wms.Domain.Warehousing.Owner.CreateSelf(world.Owner, Tenant, "Casa matriz", Start)]);
        }

        public void Add(Owner owner) => throw new NotSupportedException();

        public Task<Owner?> FindAsync(Guid tenantId, OwnerId id, CancellationToken ct) => throw new NotSupportedException();

        public Task<Owner> GetSelfAsync(Guid tenantId, CancellationToken ct) => throw new NotSupportedException();
    }
}

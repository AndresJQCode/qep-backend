using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>Los compositores de la consola que se arman sobre los mismos dobles que los de tareas.</summary>
internal sealed partial class TaskWorld
{
    public AdjustmentDtoComposer AdjustmentComposer() =>
        new(
            Context(), new FakeWarehouses(this), new FakeCatalog(), new FakeLots(this), new FakeProfiles(this), ActorNamer(),
            new FakeOwners(this));

    public MovementActorNamer ActorNamer() => new(new FakeMembers(this));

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

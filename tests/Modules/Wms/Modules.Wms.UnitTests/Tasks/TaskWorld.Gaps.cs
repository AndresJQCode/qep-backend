using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>Los compositores de la consola que se arman sobre los mismos dobles que los de tareas.</summary>
internal sealed partial class TaskWorld
{
    public AdjustmentDtoComposer AdjustmentComposer() =>
        new(Context(), new FakeWarehouses(this), new FakeCatalog(), new FakeLots(this), new FakeProfiles(this));

    public MovementActorNamer ActorNamer() => new(new FakeMembers(this));
}

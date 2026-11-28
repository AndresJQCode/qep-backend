using Modules.Wms.UnitTests.Tasks;

namespace Modules.Wms.UnitTests.Inventory;

public sealed class MovementActorNamerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // G-5: mismos textos que las novedades: nombre, «Sistema» para Guid.Empty y «Sin nombre» para quien ya no resuelve.
    [Fact]
    public async Task NamesTheActorTheSystemAndTheUnknown()
    {
        var world = new TaskWorld();
        var unknown = Guid.NewGuid();

        var names = await world.ActorNamer().LoadAsync(TaskWorld.Tenant, [TaskWorld.Member, Guid.Empty, unknown], Ct);

        Assert.Equal("Ana Operaria", names.NameOf(TaskWorld.Member));
        Assert.Equal("Sistema", names.NameOf(Guid.Empty));
        Assert.Equal("Sin nombre", names.NameOf(unknown));
    }

    [Fact]
    public async Task DoesNotReadTheDirectoryWhenThereIsNobodyToName()
    {
        var world = new TaskWorld();

        var names = await world.ActorNamer().LoadAsync(TaskWorld.Tenant, [Guid.Empty, Guid.Empty], Ct);

        Assert.Equal("Sistema", names.NameOf(Guid.Empty));
    }
}

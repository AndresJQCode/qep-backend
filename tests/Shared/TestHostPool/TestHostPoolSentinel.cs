// La centinela corre al final del ensamblado: este orden pone su coleccion ultima, y xUnit corre las colecciones sin paralelismo
// despues de las paralelas. Un proyecto con el pool no puede declarar otro TestCollectionOrderer (el atributo es uno por
// ensamblado): si lo necesita, ese orden tiene que dejar la centinela al final.
[assembly: Xunit.TestCollectionOrderer(typeof(Qep.Testing.TestHostPoolSentinelRunsLast))]

namespace Qep.Testing;

/// <summary>
/// Los descartes del pool tienen que verse sin <c>DiagnosticMessages</c>: un par que se descarta en cada devolucion (una tabla que
/// la limpieza no puede vaciar, una cache que deja la linea base rota) degrada el pool a un host por prueba y la corrida sigue en
/// verde, solo que lenta. Esta coleccion corre sola y al final (<see cref="TestHostPoolSentinelRunsLast"/>), y su prueba falla si
/// en el ensamblado hubo mas de <see cref="TestHostPoolDiscards.Tolerated"/> descartes que ninguna prueba pidio.
/// </summary>
[Xunit.CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TestHostPoolSentinel
{
    public const string Name = "TestHostPoolSentinel";
}

/// <summary>El orden por defecto de xUnit, con la coleccion de la centinela al final.</summary>
internal sealed class TestHostPoolSentinelRunsLast : Xunit.v3.ITestCollectionOrderer
{
    public IReadOnlyCollection<TTestCollection> OrderTestCollections<TTestCollection>(
        IReadOnlyCollection<TTestCollection> testCollections)
        where TTestCollection : notnull, Xunit.Sdk.ITestCollection
    {
        var ordered = Xunit.v3.DefaultTestCollectionOrderer.Instance.OrderTestCollections(testCollections);
        return [.. ordered.Where(collection => !IsSentinel(collection)), .. ordered.Where(collection => IsSentinel(collection))];
    }

    private static bool IsSentinel(Xunit.Sdk.ITestCollection collection) =>
        string.Equals(collection.TestCollectionDisplayName, TestHostPoolSentinel.Name, StringComparison.Ordinal);
}

[Xunit.Collection(TestHostPoolSentinel.Name)]
public sealed class TestHostPoolSentinelTests
{
    [Xunit.Fact]
    public void TheAssemblyEndsWithFewDiscards() => TestHostPoolDiscards.Assembly.Verify();

    [Xunit.Fact]
    public void MoreThanThreeUnexpectedDiscardsFailTheSentinel()
    {
        var tally = new TestHostPoolDiscards();
        for (var number = 1; number <= 5; number++)
        {
            tally.Record($"requested by a pool test {number}", expected: true);
        }

        for (var number = 1; number <= TestHostPoolDiscards.Tolerated; number++)
        {
            tally.Record($"tolerated {number}", expected: false);
        }

        tally.Verify();

        tally.Record("one too many", expected: false);
        var failure = Xunit.Assert.Throws<InvalidOperationException>(tally.Verify);
        Xunit.Assert.Contains("one too many", failure.Message, StringComparison.Ordinal);
    }
}

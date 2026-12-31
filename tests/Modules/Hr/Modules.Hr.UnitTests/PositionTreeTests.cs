using Modules.Hr.Domain;
using static Modules.Hr.UnitTests.HrTestData;

namespace Modules.Hr.UnitTests;

public sealed class PositionTreeTests
{
    private const string InvalidMessage = "El cargo al que reporta no existe o está archivado. Elige otro.";
    private const string CycleMessage = "Un cargo no puede reportarse a sí mismo ni a uno que depende de él.";

    private static Position NewPosition(string name, Position? boss = null) =>
        Position.Create(PositionId.New(), TenantId, name, Now, boss?.Id);

    private static HrDomainException Rejected(Action action) => Assert.Throws<HrDomainException>(action);

    private static void AssertRejection(HrDomainException exception, string code, string message)
    {
        Assert.Equal(code, exception.Code);
        var field = Assert.Single(exception.FieldErrors);
        Assert.Equal("reportsToId", field.Key);
        Assert.Equal([message], field.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APositionCannotReportToItself(bool archived)
    {
        var position = NewPosition("Gerente");
        if (archived)
        {
            position.Archive(Now);
        }

        var exception = Rejected(() => PositionTree.EnsureCanReportTo([position], position, position.Id));

        AssertRejection(exception, "hr.position.reports_to_cycle", CycleMessage);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public void APositionCannotReportToOneThatDependsOnIt(int depth)
    {
        var top = NewPosition("Nivel 0");
        var chain = new List<Position> { top };
        for (var level = 1; level <= depth; level++)
        {
            chain.Add(NewPosition($"Nivel {level}", chain[^1]));
        }

        var exception = Rejected(() => PositionTree.EnsureCanReportTo(chain, top, chain[^1].Id));

        AssertRejection(exception, "hr.position.reports_to_cycle", CycleMessage);
    }

    [Fact]
    public void AnUnknownBossIsInvalid()
    {
        var position = NewPosition("Analista");

        var exception = Rejected(() => PositionTree.EnsureCanReportTo([position], position, PositionId.New()));

        AssertRejection(exception, "hr.position.reports_to_invalid", InvalidMessage);
    }

    [Fact]
    public void AnArchivedBossIsInvalid()
    {
        var boss = NewPosition("Coordinador");
        boss.Archive(Now);
        var position = NewPosition("Analista");

        var exception = Rejected(() => PositionTree.EnsureCanReportTo([boss, position], position, boss.Id));

        AssertRejection(exception, "hr.position.reports_to_invalid", InvalidMessage);
    }

    [Fact]
    public void TheArchivedBossItAlreadyHadIsKept()
    {
        var boss = NewPosition("Coordinador");
        var position = NewPosition("Analista", boss);
        boss.Archive(Now);

        PositionTree.EnsureCanReportTo([boss, position], position, boss.Id);
    }

    [Fact]
    public void ANewPositionCanReportToAnyActiveOne()
    {
        var active = NewPosition("Coordinador");
        var archived = NewPosition("Jefe retirado");
        archived.Archive(Now);

        PositionTree.EnsureCanReportTo([active, archived], null, active.Id);

        var exception = Rejected(() => PositionTree.EnsureCanReportTo([active, archived], null, archived.Id));
        AssertRejection(exception, "hr.position.reports_to_invalid", InvalidMessage);
    }

    [Fact]
    public void ASiblingBranchIsAllowed()
    {
        var top = NewPosition("Gerente");
        var sales = NewPosition("Ventas", top);
        var warehouse = NewPosition("Bodega", top);
        var clerk = NewPosition("Auxiliar", sales);

        PositionTree.EnsureCanReportTo([top, sales, warehouse, clerk], sales, warehouse.Id);
    }

    [Fact]
    public void AStoredCycleDoesNotHangTheCheck()
    {
        var x = NewPosition("X");
        var y = NewPosition("Y", x);
        x.Update("X", y.Id, null, Now);
        var z = NewPosition("Z");

        PositionTree.EnsureCanReportTo([x, y, z], z, x.Id);
    }

    [Fact]
    public void TheNearestVisibleSkipsHiddenOnes()
    {
        var top = NewPosition("Gerente");
        var hidden = NewPosition("Oculto 1", top);
        var alsoHidden = NewPosition("Oculto 2", hidden);
        var positions = new[] { top, hidden, alsoHidden }.ToDictionary(position => position.Id);

        Assert.Equal(top.Id, PositionTree.NearestVisible(positions, new HashSet<PositionId> { top.Id }, alsoHidden.Id));
        Assert.Null(PositionTree.NearestVisible(positions, new HashSet<PositionId>(), alsoHidden.Id));

        top.Update("Gerente", alsoHidden.Id, null, Now);
        Assert.Null(PositionTree.NearestVisible(positions, new HashSet<PositionId>(), alsoHidden.Id));
    }
}

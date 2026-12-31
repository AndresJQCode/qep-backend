using Modules.Hr.Application;
using Modules.Hr.Domain;

namespace Modules.Hr.UnitTests;

public sealed class OrgChartComposerTests
{
    private static readonly DateOnly Today = new(2026, 11, 20);

    private static Position NewPosition(string name, Position? boss = null, bool archived = false)
    {
        var position = Position.Create(PositionId.New(), HrTestData.TenantId, name, HrTestData.Now, boss?.Id);
        if (archived)
        {
            position.Archive(HrTestData.Now);
        }

        return position;
    }

    private static OrgChartAssignment Assignment(
        Position position, string firstName, string lastName, string site = "Sede Medellín", EmployeeId? employee = null, DateOnly? from = null) =>
        new(employee ?? EmployeeId.New(), firstName, lastName, position.Id, site, from ?? new DateOnly(2026, 1, 15));

    private static OrgChartDto Compose(Position[] positions, OrgChartAssignment[] assignments, bool canReadContract = true) =>
        OrgChartComposer.Compose(new OrgChartSnapshot(positions, assignments), Today, canReadContract);

    private static OrgChartPositionDto Of(OrgChartDto chart, Position position) =>
        chart.Positions.Single(candidate => candidate.Id == position.Id.Value);

    [Fact]
    public void EachPositionListsItsCurrentHoldersByName()
    {
        var coordinator = NewPosition("Coordinador");
        var assistant = NewPosition("Auxiliar", coordinator);
        var zoe = Assignment(coordinator, "Zoe", "Arango", "Sede Norte");
        var ana = Assignment(coordinator, "ana", "Zapata");
        var luz = Assignment(coordinator, "Luz", "Mora");

        var chart = Compose([coordinator, assistant], [zoe, ana, luz]);

        Assert.True(chart.CanReadContract);
        Assert.Equal(
            [
                new OrgChartHolderDto(ana.EmployeeId.Value, "ana Zapata", "Sede Medellín"),
                new OrgChartHolderDto(luz.EmployeeId.Value, "Luz Mora", "Sede Medellín"),
                new OrgChartHolderDto(zoe.EmployeeId.Value, "Zoe Arango", "Sede Norte"),
            ],
            Of(chart, coordinator).Holders!);
        Assert.Empty(Of(chart, assistant).Holders!);
        Assert.Equal(coordinator.Id.Value, Of(chart, assistant).ReportsToId);
    }

    [Fact]
    public void AHolderIsInThePositionInForceToday()
    {
        var past = NewPosition("Auxiliar");
        var current = NewPosition("Analista");
        var future = NewPosition("Coordinador");
        var ana = EmployeeId.New();
        var luz = EmployeeId.New();

        var chart = Compose(
            [past, current, future],
            [
                Assignment(future, "Ana", "Pérez", employee: ana, from: new DateOnly(2026, 12, 1)),
                Assignment(past, "Ana", "Pérez", employee: ana, from: new DateOnly(2026, 1, 15)),
                Assignment(current, "Ana", "Pérez", employee: ana, from: new DateOnly(2026, 6, 1)),
                // El contrato aún no empieza: rige su primer registro.
                Assignment(future, "Luz", "Mora", employee: luz, from: new DateOnly(2027, 3, 1)),
                Assignment(past, "Luz", "Mora", employee: luz, from: new DateOnly(2027, 1, 1)),
            ]);

        Assert.Equal([ana.Value], Of(chart, current).Holders!.Select(holder => holder.EmployeeId));
        Assert.Equal([luz.Value], Of(chart, past).Holders!.Select(holder => holder.EmployeeId));
        Assert.Empty(Of(chart, future).Holders!);
    }

    [Fact]
    public void AnArchivedPositionWithHoldersIsShownArchived()
    {
        var archived = NewPosition("Coordinador", archived: true);

        var chart = Compose([archived], [Assignment(archived, "Ana", "Pérez")]);

        var shown = Assert.Single(chart.Positions);
        Assert.True(shown.Archived);
        Assert.Single(shown.Holders!);
    }

    [Fact]
    public void AnArchivedPositionWithoutHoldersIsSkippedAndItsReportsClimb()
    {
        var top = NewPosition("Gerente");
        var middle = NewPosition("Director", top, archived: true);
        var lower = NewPosition("Coordinador", middle, archived: true);
        var bottom = NewPosition("Analista", lower);
        var orphanBoss = NewPosition("Jefe", archived: true);
        var orphan = NewPosition("Auxiliar", orphanBoss);

        var chart = Compose([top, middle, lower, bottom, orphanBoss, orphan], []);

        Assert.Equal(["Analista", "Auxiliar", "Gerente"], chart.Positions.Select(position => position.Name));
        Assert.Equal(top.Id.Value, Of(chart, bottom).ReportsToId);
        Assert.Null(Of(chart, orphan).ReportsToId);
    }

    [Fact]
    public void WithoutContractReadHoldersAreNullEverywhere()
    {
        var active = NewPosition("Analista");
        var archived = NewPosition("Coordinador", archived: true);

        var chart = Compose(
            [active, archived], [Assignment(archived, "Ana", "Pérez")], canReadContract: false);

        Assert.False(chart.CanReadContract);
        Assert.Equal(["Analista", "Coordinador"], chart.Positions.Select(position => position.Name));
        Assert.All(chart.Positions, position => Assert.Null(position.Holders));
        Assert.True(Of(chart, archived).Archived);
    }

    [Fact]
    public void PositionsAreSortedByNameIgnoringCase()
    {
        var positions = new[] { NewPosition("zapatero"), NewPosition("Analista"), NewPosition("bodeguero") };

        var chart = Compose(positions, []);

        Assert.Equal(["Analista", "bodeguero", "zapatero"], chart.Positions.Select(position => position.Name));
    }
}

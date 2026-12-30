using Modules.Pos.Application.Restaurant;

namespace Modules.Pos.UnitTests.Restaurant;

public sealed class ReplaceFloorLayoutValidatorTests
{
    private static readonly Guid SharedId = Guid.Parse("0198a000-0000-7000-8000-000000000001");

    private static DiningTableRequest Table() =>
        new(Guid.CreateVersion7(), "Mesa 1", 4, "Round", 3m, 3m, 0.95m, 0.95m, 0m);

    private static DiningZoneRequest Zone() => new(Guid.CreateVersion7(), "Terraza", 3m, 3m, 4m, 4m, "Terrace");

    private static FloorElementRequest Element() =>
        new(Guid.CreateVersion7(), "Wall", null, 9m, 0m, 18m, 0.14m, 0m);

    private static FloorLayoutRequest Layout() => new(18m, 12m, [Zone()], [Table()], [Element()]);

    private static FloorLayoutRequest WithTable(Func<DiningTableRequest, DiningTableRequest> change) =>
        Layout() with { Tables = [change(Table())] };

    private static FluentValidation.Results.ValidationResult Validate(FloorLayoutRequest layout) =>
        new ReplaceFloorLayoutValidator().Validate(new ReplaceFloorLayoutCommand(Guid.CreateVersion7(), 0, layout));

    [Fact]
    public void AValidLayoutPasses() => Assert.True(Validate(Layout()).IsValid);

    public static TheoryData<string, string> Rules() =>
        new()
        {
            { "zeroSeats", "tables[0].seats" },
            { "tooManySeats", "tables[0].seats" },
            { "narrowRoom", "widthM" },
            { "longRoom", "lengthM" },
            { "thinPiece", "tables[0].widthM" },
            { "emptyId", "tables[0].id" },
            { "repeatedId", "elements[0].id" },
            { "unknownShape", "tables[0].shape" },
            { "numericShape", "tables[0].shape" },
            { "unknownFloorStyle", "zones[0].floorStyle" },
            { "unknownKind", "elements[0].kind" },
            { "emptyName", "tables[0].name" },
            { "longName", "tables[0].name" },
            { "longElementName", "elements[0].name" },
            { "tooManyTables", "tables" },
            { "missingZones", "zones" },
            { "nullElement", "elements[0]" },
            { "nulZoneName", "zones[0].name" },
            { "nulTableName", "tables[0].name" },
            { "nulElementName", "elements[0].name" },
            { "rotation", "tables[0].rotationDeg" },
        };

    private static FloorLayoutRequest Broken(string rule) => rule switch
    {
        "zeroSeats" => WithTable(table => table with { Seats = 0 }),
        "tooManySeats" => WithTable(table => table with { Seats = 21 }),
        "narrowRoom" => Layout() with { WidthM = 1.99m },
        "longRoom" => Layout() with { LengthM = 100.01m },
        "thinPiece" => WithTable(table => table with { WidthM = 0.04m }),
        "emptyId" => WithTable(table => table with { Id = Guid.Empty }),
        "repeatedId" => Layout() with
        {
            Tables = [Table() with { Id = SharedId }],
            Elements = [Element() with { Id = SharedId }],
        },
        "unknownShape" => WithTable(table => table with { Shape = "Oval" }),
        "numericShape" => WithTable(table => table with { Shape = "0" }),
        "unknownFloorStyle" => Layout() with { Zones = [Zone() with { FloorStyle = "Marble" }] },
        "unknownKind" => Layout() with { Elements = [Element() with { Kind = "Sofa" }] },
        "emptyName" => WithTable(table => table with { Name = "  " }),
        "longName" => WithTable(table => table with { Name = new string('a', 41) }),
        "longElementName" => Layout() with { Elements = [Element() with { Name = new string('a', 41) }] },
        "tooManyTables" => Layout() with { Tables = [.. Enumerable.Range(0, 201).Select(_ => Table())] },
        "missingZones" => Layout() with { Zones = null },
        "nullElement" => Layout() with { Elements = [null!] },
        "nulZoneName" => Layout() with { Zones = [Zone() with { Name = "Terraza\0" }] },
        "nulTableName" => WithTable(table => table with { Name = "Mesa\01" }),
        "nulElementName" => Layout() with { Elements = [Element() with { Name = "Barra\0" }] },
        "rotation" => WithTable(table => table with { RotationDeg = 361m }),
        _ => throw new ArgumentOutOfRangeException(nameof(rule)),
    };

    [Theory]
    [MemberData(nameof(Rules))]
    public void EachRuleFailsOnItsField(string rule, string field)
    {
        var result = Validate(Broken(rule));

        Assert.Contains(field, result.Errors.Select(error => error.PropertyName), StringComparer.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<TPiece> Many<TPiece>(int count, Func<TPiece> piece) =>
        [.. Enumerable.Range(0, count).Select(_ => piece())];

    // Cada pieza de la lista excedida está mal, y el local también: nada de eso se reporta.
    private static FloorLayoutRequest OverTheCap(string list)
    {
        var badName = new string('a', 41);
        var layout = Layout() with { WidthM = 1.99m };
        return list switch
        {
            "zones" => layout with { Zones = Many(31, () => Zone() with { Id = Guid.Empty, Name = badName }) },
            "tables" => layout with { Tables = Many(201, () => Table() with { Id = Guid.Empty, Name = badName }) },
            "elements" => layout with { Elements = Many(301, () => Element() with { Id = Guid.Empty, Name = badName }) },
            _ => throw new ArgumentOutOfRangeException(nameof(list)),
        };
    }

    [Theory]
    [InlineData("zones")]
    [InlineData("tables")]
    [InlineData("elements")]
    public void OverTheCapOnlyTheCapIsReported(string list)
    {
        var result = Validate(OverTheCap(list));

        Assert.Equal([list], result.Errors.Select(error => error.PropertyName));
    }

    [Fact]
    public void TwoListsOverTheCapReportBothCaps()
    {
        var result = Validate(Layout() with { Tables = Many(201, Table), Elements = Many(301, Element) });

        Assert.Equal(["tables", "elements"], result.Errors.Select(error => error.PropertyName));
    }

    [Fact]
    public void AtTheCapThePiecesAreStillValidated()
    {
        var result = Validate(Layout() with { Tables = [.. Many(199, Table), Table() with { Seats = 0 }] });

        Assert.Equal(
            "tables[199].seats", Assert.Single(result.Errors).PropertyName, StringComparer.OrdinalIgnoreCase);
    }
}

using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;

namespace Modules.Wms.UnitTests.Outbound;

/// <summary>Spec T8 §5.2: el reparto de lo recibido entre los pedidos cortos es puro.</summary>
public sealed class CrossDockPlannerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 2);
    private static readonly Guid Variant = Guid.CreateVersion7();

    private static CrossDockPart Part(decimal quantity, Guid? variant = null, Guid? lot = null, DateOnly? expires = null) =>
        new(variant ?? Variant, lot, expires, quantity);

    private static CrossDockOrderLine Line(decimal missing, int position = 1, Guid? variant = null) =>
        new(Guid.CreateVersion7(), position, variant ?? Variant, missing);

    private static CrossDockOrder Order(DateTimeOffset? dueAt, DateTimeOffset releasedAt, params CrossDockOrderLine[] lines) =>
        new(Guid.CreateVersion7(), dueAt, releasedAt, lines);

    private static Dictionary<Guid, CrossDockVariantRules> Tracking(TrackingPolicy policy = TrackingPolicy.None, int precision = 0) =>
        new() { [Variant] = new CrossDockVariantRules(policy, precision) };

    // Revisión T8a #1: lo que la variante no puede expresar no se cruza; el resto sí.
    [Theory]
    [InlineData(0, "2.75", "2")]
    [InlineData(1, "2.75", "2.7")]
    [InlineData(2, "2.75", "2.75")]
    [InlineData(0, "0.9", "")]
    public void CrossDockPlanTruncatesToTheVariantPrecision(int precision, string missing, string expected)
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;

        var plan = CrossDockPlanner.Plan([Part(8m)], [Order(Now, Now, Line(decimal.Parse(missing, culture)))], Tracking(precision: precision), Today);

        Assert.Equal(expected, string.Join(',', plan.Slices.Select(slice => slice.Quantity.ToString(culture))));
        Assert.Equal(8m - plan.Slices.Sum(slice => slice.Quantity), plan.Remaining[0]);
    }

    // Riesgo T8 #1: una parte cruzada a medias gasta dos entradas del ledger. Con el cupo agotado, la que quedaría partida no se cruza y no le
    // quita nada a las líneas (la siguiente parte todavía las puede cubrir); la que se cruza entera no gasta cupo.
    [Fact]
    public void CrossDockPlanSplitsNoMorePartsThanTheBudgetAllows()
    {
        var (first, second, third) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var rules = new Dictionary<Guid, CrossDockVariantRules>
        {
            [first] = new(TrackingPolicy.None, 0),
            [second] = new(TrackingPolicy.None, 0),
            [third] = new(TrackingPolicy.None, 0),
        };
        var order = Order(Now, Now, Line(1m, 1, first), Line(2m, 2, second), Line(1m, 3, third));

        var plan = CrossDockPlanner.Plan(
            [Part(3m, first), Part(2m, second), Part(3m, third), Part(1m, third)], [order], rules, Today, splitBudget: 1);

        Assert.Equal([(0, 1m), (1, 2m), (3, 1m)], plan.Slices.Select(slice => (slice.PartIndex, slice.Quantity)));
        Assert.Equal([2m, 0m, 3m, 0m], plan.Remaining);
    }

    // D-5: vence antes, primero; sin fecha, al final; a igual fecha, el liberado antes.
    [Fact]
    public void CrossDockPlanSplitsAPartAcrossOrdersByDueAt()
    {
        var undated = Order(null, Now.AddDays(-9), Line(5m));
        var late = Order(Now.AddDays(3), Now, Line(5m));
        var soonReleasedLater = Order(Now.AddDays(1), Now, Line(2m));
        var soon = Order(Now.AddDays(1), Now.AddHours(-1), Line(1m));

        var plan = CrossDockPlanner.Plan([Part(10m)], [undated, late, soonReleasedLater, soon], Tracking(), Today);

        Assert.Equal(
            [(soon.OutboundOrderId, 1m), (soonReleasedLater.OutboundOrderId, 2m), (late.OutboundOrderId, 5m), (undated.OutboundOrderId, 2m)],
            plan.Slices.Select(slice => (slice.OutboundOrderId, slice.Quantity)));
        Assert.Equal([0m], plan.Remaining);
    }

    // Llega más de lo que falta: el resto vuelve para el Putaway. Dentro del pedido manda la posición, y lo que una parte cubrió no lo toma otra.
    [Fact]
    public void CrossDockPlanNeverTakesMoreThanTheLineIsShort()
    {
        var second = Line(2m, position: 2);
        var first = Line(4m, position: 1);
        var order = Order(Now, Now, second, first);

        var plan = CrossDockPlanner.Plan([Part(5m), Part(6m)], [order], Tracking(), Today);

        Assert.Equal(
            [(0, first.LineId, 4m), (0, second.LineId, 1m), (1, second.LineId, 1m)],
            plan.Slices.Select(slice => (slice.PartIndex, slice.LineId, slice.Quantity)));
        Assert.Equal([0m, 5m], plan.Remaining);
    }

    // D-9: lo que el alocador no apartaría no se cruza. El que vence hoy sí.
    [Fact]
    public void CrossDockPlanSkipsSerialExpiredAndWrongLotPolicy()
    {
        var lot = Guid.CreateVersion7();

        Assert.Empty(Plan(TrackingPolicy.Serial, Part(5m)).Slices);
        Assert.Empty(Plan(TrackingPolicy.None, Part(5m, lot: lot)).Slices);
        Assert.Empty(Plan(TrackingPolicy.Lot, Part(5m)).Slices);
        Assert.Empty(Plan(TrackingPolicy.Lot, Part(5m, lot: lot, expires: Today.AddDays(-1))).Slices);

        var expiresToday = Assert.Single(Plan(TrackingPolicy.Lot, Part(5m, lot: lot, expires: Today)).Slices);
        Assert.Equal((lot, 5m), (expiresToday.LotId!.Value, expiresToday.Quantity));
        Assert.Equal([5m], Plan(TrackingPolicy.Serial, Part(5m)).Remaining);

        // Otra variante no se cruza.
        Assert.Empty(CrossDockPlanner.Plan(
            [Part(5m)], [Order(Now, Now, Line(5m, variant: Guid.CreateVersion7()))], Tracking(), Today).Slices);

        static CrossDockPlan Plan(TrackingPolicy policy, CrossDockPart part) =>
            CrossDockPlanner.Plan([part], [Order(Now, Now, Line(5m))], Tracking(policy), Today);
    }
}

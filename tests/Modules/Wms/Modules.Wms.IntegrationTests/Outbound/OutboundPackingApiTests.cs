using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Outbound.OutboundPickingApiTests;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Spec T7 §5.4 contra el esquema migrado y el ledger real: el pedido entregado en empaque tiene un solo <c>Pack</c>
/// (<c>OutboundPackPlanner</c>), que nace cuando el pedido llega a <c>Picked</c> y apunta a las filas sueltas de la estación.</summary>
public sealed class OutboundPackingApiTests
{
    // --- Lo que quedó en la base ---

    internal static async Task<IReadOnlyList<(Guid Id, string Status, int Lines)>> PacksAsync(OutboundFixture f, Guid outboundId)
    {
        await using var connection = new Npgsql.NpgsqlConnection(f.Database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new Npgsql.NpgsqlCommand(
            """
            SELECT t.id, t.status, (SELECT count(*) FROM wms.task_lines l WHERE l.task_id = t.id)::int
            FROM wms.tasks t WHERE t.type = 'Pack' AND t.source_id = @s ORDER BY t.number
            """,
            connection);
        command.Parameters.AddWithValue("s", outboundId);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var packs = new List<(Guid, string, int)>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            packs.Add((reader.GetGuid(0), reader.GetString(1), reader.GetInt32(2)));
        }

        return packs;
    }

    /// <summary>Un pedido de <paramref name="quantity"/> recogido entero y entregado en la estación: <c>Picked</c>, con su <c>Pack</c>.</summary>
    internal static async Task<(WmsSourceOrder Order, OutboundOrderDto Allocated)> PickedAsync(OutboundFixture f, decimal quantity)
    {
        var (order, allocated, pick, picker) = await ClaimedPickAsync(f, quantity, quantity);
        using var _p = picker;
        await OkAsync(await TakeRawAsync(picker, pick, 0, quantity));
        await OkAsync(await DeliverRawAsync(picker, pick, f.Packing));
        return (order, allocated);
    }

    [Fact]
    public async Task DeliveringTheLastPickCreatesOnePack()
    {
        await using var f = await OutboundFixture.CreateAsync();

        var (order, allocated) = await PickedAsync(f, 5);

        var pack = Assert.Single(await PacksAsync(f, allocated.Id));
        Assert.Equal(("Ready", 1), (pack.Status, pack.Lines));
        Assert.Equal("Picked", (await f.GetAsync(allocated.Id)).Status);
        // La línea apunta a la fila suelta de la estación, con su cantidad, desde la estación y sin otro destino.
        Assert.Equal(
            $"{f.Packing}|{f.Packing}|5|Available|t|Pack",
            await ScalarAsync<string>(
                f.Database,
                """
                SELECT l.from_location_id::text || '|' || l.to_location_id::text || '|' || trim_scale(l.quantity_planned)::text || '|'
                       || l.stock_status || '|' || (r.location_id = @p AND r.handling_unit_id IS NULL AND r.status = 'Open')::text::char(1)
                       || '|' || t.type
                FROM wms.task_lines l JOIN wms.tasks t ON t.id = l.task_id JOIN wms.reservations r ON r.id = l.reservation_id
                WHERE t.id = @t AND r.demand_id = @o
                """,
                ("p", f.Packing),
                ("t", pack.Id),
                ("o", order.Id)));
    }

    [Fact]
    public async Task APartialDeliveryCreatesNoPack()
    {
        await using var f = await OutboundFixture.CreateAsync();
        var (_, allocated, pick, picker) = await ClaimedPickAsync(f, 5, 5);
        using var _p = picker;

        await OkAsync(await TakeRawAsync(picker, pick, 0, 2));
        await OkAsync(await DeliverRawAsync(picker, pick, f.Packing));

        Assert.Equal("Picking", (await f.GetAsync(allocated.Id)).Status);
        Assert.Empty(await PacksAsync(f, allocated.Id));
    }
}

using BuildingBlocks.Domain.Pricing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using Modules.Pos.Infrastructure.Persistence;
using static Modules.Pos.IntegrationTests.PosApiHarness;

namespace Modules.Pos.IntegrationTests;

/// <summary>Salón y cuentas de mesa sembrados directo en la base, para lo que no pasa por la API.</summary>
internal static class RestaurantSeed
{
    public static readonly DateTimeOffset Now = new(2026, 12, 30, 18, 5, 0, TimeSpan.Zero);

    /// <summary>Dos zonas, dos mesas y dos elementos, con giro y medidas de tres decimales.</summary>
    public static FloorLayoutInput Layout() =>
        new(
            18.5m,
            12.25m,
            [
                new(Guid.CreateVersion7(), "Terraza", 3.001m, 3.002m, 4.003m, 4.004m, FloorStyle.Terrace),
                new(Guid.CreateVersion7(), "Barra", 10m, 3m, 4m, 4m, FloorStyle.Oak),
            ],
            [
                new(Guid.CreateVersion7(), "Mesa 2", 4, TableShape.Round, 2.125m, 2.25m, 1.025m, 1.025m, 33.33m),
                new(Guid.CreateVersion7(), "Mesa 1", 2, TableShape.Rectangular, 6m, 2m, 1.5m, 0.75m, 0m),
            ],
            [
                new(Guid.CreateVersion7(), FloorElementKind.Wall, null, 9m, 0m, 18m, 0.14m, 0m),
                new(Guid.CreateVersion7(), FloorElementKind.Plant, "Palma", 16.5m, 10.125m, 0.5m, 0.5m, 90m),
            ]);

    public static Floor NewFloor(Guid tenantId, FloorLayoutInput layout)
    {
        var floor = Floor.CreateDefault(tenantId);
        floor.Replace(layout, new HashSet<Guid>(), Now);
        return floor;
    }

    public static TableCheck NewCheck(Floor floor, MemberId waiter, TableCheckId? id = null) =>
        TableCheck.Open(
            id ?? new TableCheckId(Guid.CreateVersion7()), floor.TenantId, floor.Tables[0], 3, waiter, "Laura Gómez", Now);

    public static CheckItemInput Item(string name, decimal quantity, decimal unitPrice, string? note = null) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), "PLT-1", name, quantity, unitPrice, 8, note);

    /// <summary>Un salón con una cuenta abierta, una comanda y la configuración: deja una fila en cada tabla del restaurante.</summary>
    public static async Task SeedAsync(QepApiFactory factory, Guid tenantId)
    {
        var floor = NewFloor(tenantId, Layout());
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();
        db.Floors.Add(floor);
        var check = NewCheck(floor, new MemberId(Guid.CreateVersion7()));
        check.SendRound(
            new KitchenRoundId(Guid.CreateVersion7()), [Item("Limonada", 1m, 6_000m)], "COP", PriceRounding.LegacyFor("COP"),
            check.WaiterId, check.WaiterName, Now);
        db.TableChecks.Add(check);
        // Spec 911: una venta atada a una cuenta, para que el purgador pruebe el orden que pide la FK (ventas antes que cuentas).
        var session = await db.CashSessions.FirstOrDefaultAsync(value => value.TenantId == tenantId, TestContext.Current.CancellationToken);
        if (session is not null)
        {
            var item = Guid.CreateVersion7();
            var sale = PosSale.Create(
                PosSaleId.New(), new string('d', 64), session,
                [new PosSaleLineInput(item, item, "LIM-1", "Limonada", 1m, 6_000m, 0m, 8)],
                [new PosPaymentInput(PosPaymentMethod.Card, 6_600m, null, null)], Now,
                tipAmount: 600m, tableCheckId: check.Id);
            sale.AssignNumber(900_000);
            db.Sales.Add(sale);
        }

        var settings = RestaurantSettings.CreateDefault(tenantId);
        settings.Replace([Guid.CreateVersion7()], Now);
        db.RestaurantSettings.Add(settings);
        // Spec 980: un intento de borrador con IA, para que el purgador pruebe su tabla.
        db.RoundDraftRequests.Add(RoundDraftRequest.Start(
            Guid.CreateVersion7(), tenantId, check.Id.Value, check.WaiterId, Now));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}

using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Fixtures = Modules.Quotations.UnitTests.WholesaleOrderFixtures;

namespace Modules.Quotations.UnitTests;

/// <summary>Tarjeta 947: los topes de «Editar pedido» son relativos a lo guardado, porque un pedido puede nacer más grande
/// por otra ruta y no puede quedar sin editar.</summary>
public sealed class SaveOrderEditsLimitsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid[] Variants(int count) => [.. Enumerable.Range(0, count).Select(_ => Guid.CreateVersion7())];

    private static Order ManualOrder(IEnumerable<Guid> variants) =>
        Fixtures.Manual([.. variants.Select(variant => Fixtures.Line(variant, 1m, 1_000m))]);

    private static SaveOrderEditsHarness Harness(Order order, params Guid[] catalog) =>
        SaveOrderEditsHarness.For(order, [.. catalog.Select(variant => Fixtures.Variant(variant, 1_000m, 0))]);

    private static SaveOrderEditsCommand Command(Order order, IEnumerable<Guid> variants, string? notes = null) =>
        new(
            Fixtures.TenantId,
            order.Id.Value,
            order.Version,
            [.. variants.Select(variant => new OrderItemAddition(variant, 1m))],
            OrderEditProofs.None,
            notes,
            GlobalScaleFloor: null,
            IsRetail: false);

    private static async Task<ValidationFailure> RejectionAsync(SaveOrderEditsHarness harness, SaveOrderEditsCommand command)
    {
        var error = await Assert.ThrowsAsync<ValidationException>(() => harness.Handler.HandleAsync(command, Ct));
        return Assert.Single(error.Errors);
    }

    [Fact]
    public async Task AnOrderCanGrowToFiveHundredLines()
    {
        var variants = Variants(500);
        var order = ManualOrder(variants[..499]);

        await Harness(order, variants).Handler.HandleAsync(Command(order, variants), Ct);

        Assert.Equal(500, order.Items.Count);
    }

    [Fact]
    public async Task TheLineFiveHundredAndOneIsRejected()
    {
        var variants = Variants(501);
        var order = ManualOrder(variants[..500]);
        var version = order.Version;

        var failure = await RejectionAsync(Harness(order, variants), Command(order, variants));

        Assert.Equal("Items", failure.PropertyName);
        Assert.Equal(500, order.Items.Count);
        Assert.Equal(version, order.Version);
    }

    [Fact]
    public async Task AnOrderAlreadyOverTheLimitCanStillBeEdited()
    {
        var variants = Variants(503);
        var order = ManualOrder(variants[..501]);
        var harness = Harness(order, variants);

        await harness.Handler.HandleAsync(Command(order, variants[..501], "Entregar el lunes"), Ct);

        Assert.Equal("Entregar el lunes", order.Notes);

        await harness.Handler.HandleAsync(Command(order, [.. variants[..500], variants[501]], "Entregar el lunes"), Ct);

        Assert.Equal(501, order.Items.Count);
        Assert.Contains(order.Items, item => item.VariantId == variants[501]);

        var failure = await RejectionAsync(harness, Command(order, [.. variants[..500], variants[501], variants[502]]));

        Assert.Equal("Items", failure.PropertyName);
        Assert.Equal("El pedido admite hasta 501 productos.", failure.ErrorMessage);
    }

    [Fact]
    public async Task GiftsHaveTheirOwnLimit()
    {
        var paid = Guid.CreateVersion7();
        var gifts = Variants(501);
        var order = ManualOrder([paid]);
        var harness = Harness(order, [paid, .. gifts]);
        SaveOrderEditsCommand WithGifts(int count) => Command(order, [paid]) with
        {
            Gifts = [.. gifts.Take(count).Select(variant => new OrderItemAddition(variant, 1m))],
        };

        var failure = await RejectionAsync(harness, WithGifts(501));

        Assert.Equal("Gifts", failure.PropertyName);
        Assert.Equal("El pedido admite hasta 500 regalos.", failure.ErrorMessage);

        await harness.Handler.HandleAsync(WithGifts(500), Ct);

        Assert.Equal(500, order.Items.Count(item => item.IsGift));
    }

    [Fact]
    public async Task ReasonsHaveTheirOwnLimit()
    {
        var variant = Guid.CreateVersion7();
        var order = Fixtures.Wholesale(Fixtures.Line(variant, 1m, 1_000m));
        var harness = Harness(order, variant);
        SaveOrderEditsCommand WithReasons(int count) => Command(order, [variant]) with
        {
            WholesaleReasons = [.. Variants(count).Select(foreign => new WholesaleReasonRequest(foreign, "Motivo"))],
        };

        var failure = await RejectionAsync(harness, WithReasons(501));

        Assert.Equal("WholesaleReasons", failure.PropertyName);
        Assert.Equal("El pedido admite hasta 500 motivos.", failure.ErrorMessage);

        // Los motivos de variantes ajenas al pedido se ignoran.
        await harness.Handler.HandleAsync(WithReasons(500), Ct);

        Assert.Empty(harness.Orders.History);
    }

    [Fact]
    public async Task AHugeListIsRejectedBeforeItsLinesAreChecked()
    {
        var variant = Guid.CreateVersion7();
        var order = ManualOrder([variant]);
        var command = Command(order, []) with { Items = Enumerable.Repeat<OrderItemAddition>(null!, 501).ToArray() };

        var failure = await RejectionAsync(Harness(order, variant), command);

        Assert.Equal("Items", failure.PropertyName);
    }

    // Otro dejó el pedido con menos líneas: la pantalla vieja debe recargar (412), no ver un tope que no le toca.
    [Fact]
    public async Task AStaleVersionWinsOverTheListLimit()
    {
        var variants = Variants(600);
        var order = ManualOrder(variants[..400]);
        var command = Command(order, variants) with { ExpectedVersion = order.Version - 1 };

        await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => Harness(order, variants).Handler.HandleAsync(command, Ct));
    }

    // Un pedido mayorista sin captura completa captura sus líneas pagadas después, en el mismo guardado.
    [Fact]
    public async Task ReasonsCoverEveryPaidLineEvenBeforeTheyAreCaptured()
    {
        var variants = Variants(501);
        var order = Fixtures.Wholesale(Fixtures.Line(variants[0], 1m, 1_000m));
        foreach (var variant in variants[1..])
        {
            order.AddItem(
                OrderItemId.New(), variant, variant, 1m, 1_000m, 0m, 0, OrderLineCosts.None, Fixtures.Advisor, Fixtures.Now);
        }

        var command = Command(order, variants) with
        {
            WholesaleReasons = [.. variants.Select(variant => new WholesaleReasonRequest(variant, "Motivo"))],
        };

        await Harness(order, variants).Handler.HandleAsync(command, Ct);

        Assert.Equal(501, order.Items.Count);
    }

    // La nota se mide recortada, como la guarda el pedido.
    [Fact]
    public async Task ANoteOfFourThousandCharactersIsSaved()
    {
        var variant = Guid.CreateVersion7();
        var order = ManualOrder([variant]);
        var note = "  " + new string('n', 4000) + "  ";

        await Harness(order, variant).Handler.HandleAsync(Command(order, [variant], note), Ct);

        Assert.Equal(4000, order.Notes!.Length);
    }

    [Fact]
    public async Task ALongerNoteIsRejectedOnItsField()
    {
        var variant = Guid.CreateVersion7();
        var order = ManualOrder([variant]);
        order.UpdateNotes("Antes", Fixtures.Now);
        var version = order.Version;

        var failure = await RejectionAsync(Harness(order, variant), Command(order, [variant], new string('n', 4001)));

        Assert.Equal("Notes", failure.PropertyName);
        Assert.Equal("La nota admite hasta 4000 caracteres.", failure.ErrorMessage);
        Assert.Equal("Antes", order.Notes);
        Assert.Equal(version, order.Version);
    }

    [Fact]
    public async Task AStoredLongNoteCanBeResentAndShortenedButNotExtended()
    {
        var variant = Guid.CreateVersion7();
        var order = ManualOrder([variant]);
        order.UpdateNotes(new string('n', 6000), Fixtures.Now);
        var harness = Harness(order, variant);
        var resend = Command(order, [variant], new string('n', 6000)) with { Items = [new OrderItemAddition(variant, 2m)] };

        await harness.Handler.HandleAsync(resend, Ct);

        Assert.Equal(2m, Assert.Single(order.Items).Quantity);
        Assert.Equal(6000, order.Notes!.Length);

        await harness.Handler.HandleAsync(Command(order, [variant], new string('n', 5000)), Ct);

        Assert.Equal(5000, order.Notes!.Length);

        var failure = await RejectionAsync(harness, Command(order, [variant], new string('n', 5001)));

        Assert.Equal("Notes", failure.PropertyName);
        Assert.Equal("La nota admite hasta 5000 caracteres.", failure.ErrorMessage);
    }

    // Un textarea devuelve \n donde la nota guardada trae \r\n: se compara el largo, no el texto.
    [Fact]
    public async Task ALongNoteWithWindowsLineBreaksComesBackWithoutThem()
    {
        var variant = Guid.CreateVersion7();
        var order = ManualOrder([variant]);
        var stored = string.Join("\r\n", Enumerable.Repeat(new string('n', 100), 50));
        order.UpdateNotes(stored, Fixtures.Now);
        var sent = stored.Replace("\r\n", "\n", StringComparison.Ordinal);

        await Harness(order, variant).Handler.HandleAsync(Command(order, [variant], sent), Ct);

        Assert.Equal(sent, order.Notes);
    }

    [Fact]
    public async Task AStaleVersionWinsOverTheNoteLength()
    {
        var variant = Guid.CreateVersion7();
        var order = ManualOrder([variant]);
        var command = Command(order, [variant], new string('n', 4001)) with { ExpectedVersion = order.Version - 1 };

        await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => Harness(order, variant).Handler.HandleAsync(command, Ct));
    }

    [Fact]
    public async Task AnOversizedListForAMissingOrderIsNotFound()
    {
        var variants = Variants(501);
        var order = ManualOrder(variants[..1]);
        var command = Command(order, variants) with { OrderId = Guid.CreateVersion7() };

        await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => Harness(order, variants).Handler.HandleAsync(command, Ct));
    }
}

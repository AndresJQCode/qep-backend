using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

public sealed class PurchaseOrderComposerTests
{
    private readonly FakeSupplierLookup _suppliers = new();
    private readonly FakeMemberDirectory _members = new();
    private readonly FakeReceivingModeReader _receivingMode = new();
    private readonly FakeCatalogLookup _catalog = new();
    private readonly FakeWholesaleCatalog _wholesale = new();

    [Fact]
    public async Task DetailCarriesSupplierCreatorHistoryNamesAndTotals()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Textiles del Valle", isActive: false);
        _members.Names[PurchaseOrderTestData.MemberId] = "Ana Compras";
        var order = PurchaseOrderTestData.Order(
            [PurchaseOrderTestData.Line(quantity: 3m, unitCost: 10.5m, taxRatePercent: 19m)], notes: "Urgente");

        var detail = await Composer(PurchasesPermissions.OrderRead).DetailAsync(order, CancellationToken.None);

        Assert.Equal(order.Id.Value, detail.Id);
        Assert.Equal("OC-0001", detail.Number);
        Assert.Equal("Draft", detail.Status);
        Assert.Equal(1, detail.Version);
        Assert.Equal(new PurchaseOrderSupplierDto(PurchaseOrderTestData.SupplierId, "Textiles del Valle", false), detail.Supplier);
        Assert.Equal("COP", detail.Currency);
        Assert.Equal("Urgente", detail.Notes);
        Assert.Equal(new PurchaseOrderMemberDto(PurchaseOrderTestData.MemberId, "Ana Compras"), detail.CreatedBy);
        var history = Assert.Single(detail.History);
        Assert.Equal(new PurchaseOrderHistoryDto("Draft", PurchaseOrderTestData.Now, "Ana Compras"), history);
        var line = Assert.Single(detail.Lines);
        Assert.Equal("Pending", line.LineStatus);
        Assert.Equal(31.5m, line.Subtotal);
        Assert.Null(line.ConfirmedQuantity);
        Assert.Equal(new PurchaseOrderTotalsDto(31.5m, 5.99m, 37.49m), detail.Totals);
        Assert.Equal(37.49m, detail.RequestedTotal);
    }

    [Fact]
    public async Task ConfirmedTotalsDifferFromTheRequestedTotal()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Textiles del Valle");
        var order = PurchaseOrderTestData.OrderIn(PurchaseOrderStatus.Sent);
        var line = order.Lines[0];
        order.Confirm([new PurchaseOrderLineConfirmation(line.Id, 1m, 10m)], PurchaseOrderTestData.MemberId, PurchaseOrderTestData.Now);

        var detail = await Composer(PurchasesPermissions.OrderRead).DetailAsync(order, CancellationToken.None);

        Assert.True(detail.ConfirmedWithChanges);
        Assert.Equal("Changed", detail.Lines[0].LineStatus);
        Assert.Equal(new PurchaseOrderTotalsDto(10m, 1.9m, 11.9m), detail.Totals);
        Assert.Equal(23.8m, detail.RequestedTotal);
    }

    [Fact]
    public async Task APricelessLinkedOrderHasNoAmountsAndSaysShowPricesFalse()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central");
        var order = PurchaseOrderTestData.SentPricelessOrder([PurchaseOrderTestData.LinkedLine(quantity: 120m)]);

        var detail = await Composer(PurchasesPermissions.OrderRead).DetailAsync(order, CancellationToken.None);

        Assert.False(detail.ShowPrices);
        Assert.Null(detail.Totals);
        Assert.Null(detail.RequestedTotal);
        var line = Assert.Single(detail.Lines);
        Assert.Equal((120m, null, null, null, null, "Pending"), (line.Quantity, line.UnitCost, line.ConfirmedUnitCost, line.Subtotal, line.ListPrice, line.LineStatus));

        var summary = Assert.Single(await Composer(PurchasesPermissions.OrderRead)
            .SummariesAsync(order.TenantId, [order], CancellationToken.None));
        Assert.Null(summary.Total);
        Assert.False(summary.ShowPrices);
    }

    [Fact]
    public async Task AnApprovedPricelessOrderShowsConfirmedAmountsButNoRequestedTotal()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central");
        var order = PurchaseOrderTestData.SentPricelessOrder([PurchaseOrderTestData.LinkedLine(quantity: 120m)]);
        order.ApplyWholesalerApproval([PurchaseOrderTestData.FinalOf(order.Lines[0], quantity: 100m, unitCost: 10000m)], PurchaseOrderTestData.Now);

        var detail = await Composer(PurchasesPermissions.OrderRead).DetailAsync(order, CancellationToken.None);

        Assert.True(detail.ShowPrices);
        Assert.Equal(new PurchaseOrderTotalsDto(1_000_000m, 190_000m, 1_190_000m), detail.Totals);
        Assert.Null(detail.RequestedTotal);
        var line = Assert.Single(detail.Lines);
        Assert.Equal((null, 10000m, 1_000_000m, "Changed"), (line.UnitCost, line.ConfirmedUnitCost, line.Subtotal, line.LineStatus));
        Assert.True(detail.ConfirmedWithChanges);

        var summary = Assert.Single(await Composer(PurchasesPermissions.OrderRead)
            .SummariesAsync(order.TenantId, [order], CancellationToken.None));
        Assert.Equal((1_190_000m, true), (summary.Total, summary.ShowPrices));
    }

    // Spec 2026-12-17 rama 1 (R7): el detalle trae, como campos opcionales, el envío, el excedente, las retenciones con su
    // desglose y el neto a pagar de la orden aprobada. El total sigue siendo lo facturado.
    [Fact]
    public async Task AnApprovedLinkedOrderCarriesFreightWithholdingsAndTheNetTotalInTheDetail()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central");
        var order = PurchaseOrderTestData.SentLinkedOrder([PurchaseOrderTestData.LinkedLine(quantity: 7m, unitCost: 8403.36m, taxRatePercent: 19m, unitPrice: 10000m)]);
        order.ApplyWholesalerApproval(
            [PurchaseOrderTestData.FinalOf(order.Lines[0], 7m, 8403.36m)],
            PurchaseOrderTestData.Now,
            new WholesalerApprovalHeader(
                8403.36m, 1596.64m, false, 1470.59m,
                [new WholesalerWithholding("Retefuente", 2.5m, 58823.53m, 1470.59m)]));

        var detail = await Composer(PurchasesPermissions.OrderRead).DetailAsync(order, CancellationToken.None);

        var totals = detail.Totals!;
        Assert.Equal((58823.53m, 11176.47m, 80000.00m), (totals.Subtotal, totals.Tax, totals.Total));
        Assert.Equal((8403.36m, 1596.64m, false), (totals.FreightSubtotal, totals.FreightTax, totals.VatSurplus));
        Assert.Equal((1470.59m, 78529.41m), (totals.RetentionAmount, totals.NetTotal));
        var withholding = Assert.Single(totals.Withholdings!);
        Assert.Equal(("Retefuente", 2.5m, 58823.53m, 1470.59m), (withholding.Name, withholding.RatePercent, withholding.Base, withholding.Amount));
        // El listado sigue mostrando el total facturado.
        var summary = Assert.Single(await Composer(PurchasesPermissions.OrderRead)
            .SummariesAsync(order.TenantId, [order], CancellationToken.None));
        Assert.Equal(80000.00m, summary.Total);
    }

    // R6: una orden aprobada antes del cambio no trae los campos nuevos: el detalle sale como hoy.
    [Fact]
    public async Task AnOrderApprovedWithoutThePhotoLeavesTheOptionalTotalsFieldsOut()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central");
        var order = PurchaseOrderTestData.SentLinkedOrder();
        order.ApplyWholesalerApproval([PurchaseOrderTestData.FinalOf(order.Lines[0])], PurchaseOrderTestData.Now);

        var detail = await Composer(PurchasesPermissions.OrderRead).DetailAsync(order, CancellationToken.None);

        var totals = detail.Totals!;
        Assert.Null(totals.FreightSubtotal);
        Assert.Null(totals.NetTotal);
        Assert.Null(totals.Withholdings);
    }

    [Fact]
    public async Task APricedOrderAndAnExternalOneSayShowPricesTrue()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Textiles del Valle");

        var external = await Composer(PurchasesPermissions.OrderRead)
            .DetailAsync(PurchaseOrderTestData.Order(), CancellationToken.None);
        var linked = await Composer(PurchasesPermissions.OrderRead)
            .DetailAsync(PurchaseOrderTestData.LinkedOrder(), CancellationToken.None);

        Assert.True(external.ShowPrices);
        Assert.True(linked.ShowPrices);
        Assert.NotNull(linked.Totals);
    }

    [Fact]
    public async Task AMissingMemberIsSinNombre()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Textiles del Valle");

        var detail = await Composer(PurchasesPermissions.OrderRead)
            .DetailAsync(PurchaseOrderTestData.Order(), CancellationToken.None);

        Assert.Equal("Sin nombre", detail.CreatedBy.Name);
        Assert.Equal("Sin nombre", detail.History[0].ActorName);
    }

    [Fact]
    public async Task AllowedActionsAreEmptyWithoutTheManagePermission()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Textiles del Valle");

        var detail = await Composer(PurchasesPermissions.OrderRead)
            .DetailAsync(PurchaseOrderTestData.Order(), CancellationToken.None);

        Assert.Empty(detail.AllowedActions);
    }

    [Fact]
    public async Task AllowedActionsAreLowercaseInTheContractOrder()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Textiles del Valle");
        var composer = Composer(PurchasesPermissions.OrderRead, PurchasesPermissions.OrderManage);

        var draft = await composer.DetailAsync(PurchaseOrderTestData.Order(), CancellationToken.None);
        var sent = await composer.DetailAsync(PurchaseOrderTestData.OrderIn(PurchaseOrderStatus.Sent), CancellationToken.None);
        var received = await composer.DetailAsync(PurchaseOrderTestData.OrderIn(PurchaseOrderStatus.Received), CancellationToken.None);

        Assert.Equal(["edit", "delete", "send", "cancel"], draft.AllowedActions);
        Assert.Equal(["confirm", "cancel", "resend_email"], sent.AllowedActions);
        Assert.Equal(["resend_email"], received.AllowedActions);
    }

    [Fact]
    public async Task ResendEmailIsAllowedFromSentOnAndNeverOnDraftOrCancelled()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Textiles del Valle");
        var manage = Composer(PurchasesPermissions.OrderRead, PurchasesPermissions.OrderManage);
        var read = Composer(PurchasesPermissions.OrderRead);

        var confirmed = await manage.DetailAsync(PurchaseOrderTestData.OrderIn(PurchaseOrderStatus.Confirmed), CancellationToken.None);
        var cancelled = await manage.DetailAsync(PurchaseOrderTestData.OrderIn(PurchaseOrderStatus.Cancelled), CancellationToken.None);
        var draft = await manage.DetailAsync(PurchaseOrderTestData.Order(), CancellationToken.None);
        var sentWithoutManage = await read.DetailAsync(PurchaseOrderTestData.OrderIn(PurchaseOrderStatus.Sent), CancellationToken.None);

        Assert.Contains("resend_email", confirmed.AllowedActions);
        Assert.DoesNotContain("resend_email", cancelled.AllowedActions);
        Assert.DoesNotContain("resend_email", draft.AllowedActions);
        Assert.Empty(sentWithoutManage.AllowedActions);
    }

    [Fact]
    public async Task DetailExposesTheRecipientAndTheLastEmailResult()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Textiles del Valle", email: "ventas@textiles.co");
        var order = PurchaseOrderTestData.OrderIn(PurchaseOrderStatus.Sent);
        var at = PurchaseOrderTestData.Now.AddHours(1);
        order.RecordEmail(PurchaseOrderEmailStatus.Failed, "ventas@textiles.co", at);

        var detail = await Composer(PurchasesPermissions.OrderRead).DetailAsync(order, CancellationToken.None);

        Assert.Equal(new PurchaseOrderEmailDto("Failed", "ventas@textiles.co", at, "ventas@textiles.co"), detail.Email);
    }

    [Fact]
    public async Task DetailWithoutAnEmailAttemptHasNullStatusAndTheCurrentRecipient()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Textiles del Valle");

        var detail = await Composer(PurchasesPermissions.OrderRead)
            .DetailAsync(PurchaseOrderTestData.Order(), CancellationToken.None);

        Assert.Equal(new PurchaseOrderEmailDto(null, null, null, null), detail.Email);
    }

    [Fact]
    public async Task SummariesResolveSuppliersInOneCall()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Textiles del Valle");
        var orders = new[]
        {
            PurchaseOrderTestData.Order(),
            PurchaseOrderTestData.Order([PurchaseOrderTestData.Line(), PurchaseOrderTestData.Line()]),
            PurchaseOrderTestData.OrderIn(PurchaseOrderStatus.Sent),
        };

        var summaries = await Composer(PurchasesPermissions.OrderRead)
            .SummariesAsync(PurchaseOrderTestData.TenantId, orders, CancellationToken.None);

        Assert.Equal(1, _suppliers.FindManyCalls);
        Assert.Equal(3, summaries.Count);
        Assert.All(summaries, summary => Assert.Equal("Textiles del Valle", summary.Supplier.Name));
        Assert.Equal(2, summaries[1].LineCount);
        Assert.Equal(47.6m, summaries[1].Total);
        Assert.Equal("Sent", summaries[2].Status);
    }

    // Mayorista fase 3 (contrato y adenda): modo, pedido del mayorista, precio de lista por línea, la línea agregada sin cantidad
    // pedida y los conteos del banner.
    [Fact]
    public async Task LinkedDetailShowsListPriceAndAddedLines()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: PurchaseOrderTestData.SupplierTenantId);
        var order = PurchaseOrderTestData.SentLinkedOrder(
            [PurchaseOrderTestData.LinkedLine(code: "A"), PurchaseOrderTestData.LinkedLine(code: "B"), PurchaseOrderTestData.LinkedLine(code: "C")]);
        var (kept, changed, rejected) = (order.Lines[0], order.Lines[1], order.Lines[2]);
        order.ApplyWholesalerApproval(
            [
                PurchaseOrderTestData.FinalOf(kept),
                PurchaseOrderTestData.FinalOf(changed, quantity: 1m),
                PurchaseOrderTestData.FinalOf(rejected, quantity: 0m),
                new WholesalerFinalLine(null, Guid.CreateVersion7(), "D", "Agregado", 4m, 500m, 19m),
            ],
            PurchaseOrderTestData.Now);
        order.LinkLineToCatalog(kept.Id, Guid.CreateVersion7(), created: true);

        var detail = await Composer(PurchasesPermissions.OrderRead).DetailAsync(order, CancellationToken.None);

        Assert.Equal(("Linked", true), (detail.Mode, detail.Supplier.IsLinked));
        Assert.Equal(new PurchaseOrderLinkedDto("PED-0042"), detail.Linked);
        Assert.Equal(new PurchaseOrderChangesDto(1, 1, 1, 1), detail.Changes);
        var first = detail.Lines[0];
        Assert.Equal((kept.SupplierVariantId, true), (first.SupplierVariantId, first.CreatedInCatalog));
        Assert.Equal(new PurchaseOrderListPriceDto(12500m, 4.8m, 11900m), first.ListPrice);
        var added = detail.Lines[^1];
        Assert.Equal(("Added", (decimal?)null, (PurchaseOrderListPriceDto?)null), (added.LineStatus, added.Quantity, added.ListPrice));
    }

    // Tarjeta 954 (CA-1): la línea que sólo movió un centavo llega a la pantalla como cambiada, con el mismo costo redondeado.
    [Fact]
    public async Task AOneCentPriceChangeIsShownInTheDetail()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: PurchaseOrderTestData.SupplierTenantId);
        var order = PurchaseOrderTestData.SentLinkedOrder(
        [
            PurchaseOrderTestData.LinkedLine(unitCost: 84.03m, code: "A", unitPrice: 100m),
            PurchaseOrderTestData.LinkedLine(unitCost: 84.03m, code: "B", unitPrice: 100m),
        ]);
        order.ApplyWholesalerApproval(
            [
                PurchaseOrderTestData.FinalOf(order.Lines[0]) with { UnitPrice = 99.99m },
                PurchaseOrderTestData.FinalOf(order.Lines[1]) with { UnitPrice = 100m },
            ],
            PurchaseOrderTestData.Now);

        var detail = await Composer(PurchasesPermissions.OrderRead).DetailAsync(order, CancellationToken.None);

        Assert.True(detail.ConfirmedWithChanges);
        Assert.Equal(new PurchaseOrderChangesDto(1, 0, 0, 0), detail.Changes);
        Assert.Equal(["Changed", "Unchanged"], detail.Lines.Select(line => line.LineStatus));
        Assert.Equal([84.03m, 84.03m], detail.Lines.Select(line => line.ConfirmedUnitCost));
    }

    [Fact]
    public async Task AnExternalDetailHasNoLinkedBlock()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Textiles del Valle");

        var detail = await Composer(PurchasesPermissions.OrderRead).DetailAsync(PurchaseOrderTestData.Order(), CancellationToken.None);
        var summary = Assert.Single(await Composer(PurchasesPermissions.OrderRead)
            .SummariesAsync(PurchaseOrderTestData.TenantId, [PurchaseOrderTestData.LinkedOrder()], CancellationToken.None));

        Assert.Equal(("External", false), (detail.Mode, detail.Supplier.IsLinked));
        Assert.Null(detail.Linked);
        Assert.Null(detail.Lines[0].ListPrice);
        Assert.Equal(("Linked", true), (summary.Mode, summary.IsLinked));
    }

    // D-19: lo que hizo el mayorista (sin miembro del comprador) se lee «El mayorista».
    [Fact]
    public async Task WholesalerHistoryEntriesReadElMayorista()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Mayorista Central", linkedTenantId: PurchaseOrderTestData.SupplierTenantId);
        _members.Names[PurchaseOrderTestData.MemberId] = "Ana Compras";
        var order = PurchaseOrderTestData.SentLinkedOrder();
        order.ApplyWholesalerApproval([PurchaseOrderTestData.FinalOf(order.Lines[0])], PurchaseOrderTestData.Now);
        order.ApplyWholesalerCancellation(PurchaseOrderTestData.Now);

        var detail = await Composer(PurchasesPermissions.OrderRead).DetailAsync(order, CancellationToken.None);

        Assert.Equal(
            [("Draft", "Ana Compras"), ("Sent", "Ana Compras"), ("Confirmed", "El mayorista"), ("Cancelled", "El mayorista")],
            detail.History.Select(entry => (entry.Status, entry.ActorName)));
    }

    // Spec T3a §12 I10: con el WMS recibiendo, la orden se recibe contando en la bodega; la consola no ofrece «receive».
    [Fact]
    public async Task ReceiveIsNotOfferedWhenTheTenantReceivesWithTheWms()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Textiles del Valle");
        _receivingMode.Enabled = true;
        var composer = Composer(PurchasesPermissions.OrderRead, PurchasesPermissions.OrderManage);

        var confirmed = await composer.DetailAsync(PurchaseOrderTestData.OrderIn(PurchaseOrderStatus.Confirmed), CancellationToken.None);

        Assert.Equal(["cancel", "resend_email"], confirmed.AllowedActions);
    }

    [Fact]
    public async Task ReceiveIsOfferedWhenTheSwitchIsOff()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Textiles del Valle");
        var composer = Composer(PurchasesPermissions.OrderRead, PurchasesPermissions.OrderManage);

        var confirmed = await composer.DetailAsync(PurchaseOrderTestData.OrderIn(PurchaseOrderStatus.Confirmed), CancellationToken.None);

        Assert.Equal(["receive", "cancel", "resend_email"], confirmed.AllowedActions);
    }

    [Fact]
    public async Task DetailLinesCarryThePhotoOfTheirOwnVariant()
    {
        var (withPhoto, withoutPhoto) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        _catalog.Images[withPhoto] = new PurchasesLineImage("https://cdn.test/a.png", "https://cdn.test/a-thumb.webp");
        var order = PurchaseOrderTestData.Order(
            [PurchaseOrderTestData.Line(variantId: withPhoto), PurchaseOrderTestData.Line(variantId: withoutPhoto)]);

        var detail = await Composer(PurchasesPermissions.OrderRead).DetailAsync(order, CancellationToken.None);

        var first = detail.Lines.Single(line => line.VariantId == withPhoto);
        Assert.Equal(("https://cdn.test/a.png", "https://cdn.test/a-thumb.webp"), (first.ImageUrl, first.ThumbnailUrl));
        var second = detail.Lines.Single(line => line.VariantId == withoutPhoto);
        Assert.Null(second.ImageUrl);
        Assert.Null(second.ThumbnailUrl);
    }

    [Fact]
    public async Task APhotoWithoutThumbnailKeepsTheImageAndLeavesTheThumbnailNull()
    {
        var variantId = Guid.CreateVersion7();
        _catalog.Images[variantId] = new PurchasesLineImage("https://cdn.test/a.png", null);
        var order = PurchaseOrderTestData.Order([PurchaseOrderTestData.Line(variantId: variantId)]);

        var detail = await Composer(PurchasesPermissions.OrderRead).DetailAsync(order, CancellationToken.None);

        var line = Assert.Single(detail.Lines);
        Assert.Equal("https://cdn.test/a.png", line.ImageUrl);
        Assert.Null(line.ThumbnailUrl);
    }

    [Fact]
    public async Task ALinkedDraftLineTakesThePhotoOfTheWholesalerVariant()
    {
        var order = PurchaseOrderTestData.LinkedOrder();
        _wholesale.Images[order.Lines[0].SupplierVariantId!.Value] =
            new PurchasesLineImage("https://cdn.test/w.png", "https://cdn.test/w-thumb.webp");

        var detail = await Composer(PurchasesPermissions.OrderRead).DetailAsync(order, CancellationToken.None);

        var line = Assert.Single(detail.Lines);
        Assert.Equal(("https://cdn.test/w.png", "https://cdn.test/w-thumb.webp"), (line.ImageUrl, line.ThumbnailUrl));
        var request = Assert.Single(_wholesale.ImageRequests);
        Assert.Equal(
            (PurchaseOrderTestData.TenantId, PurchaseOrderTestData.SupplierTenantId),
            (request.BuyerTenantId, request.WholesalerTenantId));
    }

    [Fact]
    public async Task ALinkedLineWithItsOwnVariantNeverFallsBackToTheWholesalerPhoto()
    {
        var order = ConfirmedLinkedOrderLinkedTo(Guid.CreateVersion7());
        _wholesale.Images[order.Lines[0].SupplierVariantId!.Value] =
            new PurchasesLineImage("https://cdn.test/w.png", "https://cdn.test/w-thumb.webp");

        var detail = await Composer(PurchasesPermissions.OrderRead).DetailAsync(order, CancellationToken.None);

        var line = Assert.Single(detail.Lines);
        Assert.Null(line.ImageUrl);
        Assert.Null(line.ThumbnailUrl);
        Assert.Empty(_wholesale.ImageRequests);
    }

    [Fact]
    public async Task ALinkedLineWithItsOwnVariantShowsItsOwnPhoto()
    {
        var variantId = Guid.CreateVersion7();
        var order = ConfirmedLinkedOrderLinkedTo(variantId);
        _catalog.Images[variantId] = new PurchasesLineImage("https://cdn.test/own.png", "https://cdn.test/own-thumb.webp");
        _wholesale.Images[order.Lines[0].SupplierVariantId!.Value] =
            new PurchasesLineImage("https://cdn.test/w.png", "https://cdn.test/w-thumb.webp");

        var detail = await Composer(PurchasesPermissions.OrderRead).DetailAsync(order, CancellationToken.None);

        var line = Assert.Single(detail.Lines);
        Assert.Equal(("https://cdn.test/own.png", "https://cdn.test/own-thumb.webp"), (line.ImageUrl, line.ThumbnailUrl));
    }

    [Fact]
    public async Task ALinkedLineHasNoPhotoWhenTheWholesalerNoLongerShowsIt()
    {
        var order = PurchaseOrderTestData.LinkedOrder();
        _wholesale.Images[order.Lines[0].SupplierVariantId!.Value] =
            new PurchasesLineImage("https://cdn.test/w.png", "https://cdn.test/w-thumb.webp");
        _wholesale.Forbidden = true;

        var detail = await Composer(PurchasesPermissions.OrderRead).DetailAsync(order, CancellationToken.None);

        Assert.Equal("OC-0007", detail.Number);
        var line = Assert.Single(detail.Lines);
        Assert.Null(line.ImageUrl);
        Assert.Null(line.ThumbnailUrl);
    }

    [Fact]
    public async Task TheDetailResolvesTheLinePhotosInOneCallPerCatalog()
    {
        var composer = Composer(PurchasesPermissions.OrderRead);
        var external = PurchaseOrderTestData.Order(
            [PurchaseOrderTestData.Line(), PurchaseOrderTestData.Line(), PurchaseOrderTestData.Line()]);

        await composer.DetailAsync(external, CancellationToken.None);

        Assert.Equal(
            external.Lines.Select(line => line.VariantId!.Value).Order(),
            Assert.Single(_catalog.ImageRequests).Order());
        Assert.Empty(_wholesale.ImageRequests);

        _catalog.ImageRequests.Clear();
        var linked = PurchaseOrderTestData.LinkedOrder(
            [PurchaseOrderTestData.LinkedLine(code: "A"), PurchaseOrderTestData.LinkedLine(code: "B")]);

        await composer.DetailAsync(linked, CancellationToken.None);

        Assert.Equal(
            linked.Lines.Select(line => line.SupplierVariantId!.Value).Order(),
            Assert.Single(_wholesale.ImageRequests).VariantIds.Order());
        Assert.Empty(_catalog.ImageRequests);
    }

    // Tarjeta 613: lo que el detalle dice de las líneas por vincular y de «Recibir».
    private static PurchaseOrder ConfirmedLinkedOrder(int lines, int rejected = 0)
    {
        var order = PurchaseOrderTestData.SentLinkedOrder(
            [.. Enumerable.Range(1, lines).Select(index => PurchaseOrderTestData.LinkedLine(code: $"SKU-{index}"))]);
        order.ApplyWholesalerApproval(
            [.. order.Lines.Take(lines - rejected).Select(line => PurchaseOrderTestData.FinalOf(line))], PurchaseOrderTestData.Now);
        return order;
    }

    private static Task<PurchaseOrderDetailDto> ManagerDetailAsync(PurchaseOrderComposer composer, PurchaseOrder order) =>
        composer.DetailAsync(order, CancellationToken.None);

    [Fact]
    public async Task AConfirmedOrderTellsItsUnlinkedLinesAndDoesNotOfferReceive()
    {
        var order = ConfirmedLinkedOrder(lines: 2);
        var own = _catalog.Add("NUEVO-1", "Producto propio", 19m);
        order.LinkLineToCatalog(order.Lines[0].Id, own.VariantId, created: false);

        var detail = await ManagerDetailAsync(Composer(PurchasesPermissions.OrderManage), order);

        Assert.Equal((1, "UnlinkedLines"), (detail.UnlinkedLineCount, detail.ReceiveBlockedReason));
        Assert.DoesNotContain("receive", detail.AllowedActions);
    }

    [Fact]
    public async Task ALinkedLineCarriesItsOwnProductWithTheCurrentCodeAndName()
    {
        var order = ConfirmedLinkedOrder(lines: 2);
        var own = _catalog.Add("NUEVO-1", "Nombre de hoy", 19m);
        order.LinkLineToCatalog(order.Lines[0].Id, own.VariantId, created: false);

        var detail = await ManagerDetailAsync(Composer(PurchasesPermissions.OrderManage), order);

        Assert.Equal(new PurchaseOrderLineOwnProductDto(own.VariantId, "NUEVO-1", "Nombre de hoy"), detail.Lines[0].OwnProduct);
        Assert.Null(detail.Lines[1].OwnProduct);
    }

    [Fact]
    public async Task AFullyLinkedOrderHasNoBlockAndOffersReceive()
    {
        var order = ConfirmedLinkedOrder(lines: 1);
        var own = _catalog.Add("NUEVO-1", "Producto propio", 19m);
        order.LinkLineToCatalog(order.Lines[0].Id, own.VariantId, created: false);

        var detail = await ManagerDetailAsync(Composer(PurchasesPermissions.OrderManage), order);

        Assert.Equal((0, (string?)null), (detail.UnlinkedLineCount, detail.ReceiveBlockedReason));
        Assert.Contains("receive", detail.AllowedActions);
    }

    [Fact]
    public async Task ARejectedLineDoesNotCountAsUnlinked()
    {
        var order = ConfirmedLinkedOrder(lines: 2, rejected: 1);
        var own = _catalog.Add("NUEVO-1", "Producto propio", 19m);
        order.LinkLineToCatalog(order.Lines[0].Id, own.VariantId, created: false);

        var detail = await ManagerDetailAsync(Composer(PurchasesPermissions.OrderManage), order);

        Assert.Equal(PurchaseOrderLineStatus.Rejected.ToString(), detail.Lines[1].LineStatus);
        Assert.Equal((0, (string?)null), (detail.UnlinkedLineCount, detail.ReceiveBlockedReason));
        Assert.Contains("receive", detail.AllowedActions);
    }

    [Fact]
    public async Task ALineWhoseProductWasDeletedCountsAsUnlinked()
    {
        var order = ConfirmedLinkedOrder(lines: 1);
        order.LinkLineToCatalog(order.Lines[0].Id, Guid.CreateVersion7(), created: false);

        var detail = await ManagerDetailAsync(Composer(PurchasesPermissions.OrderManage), order);

        Assert.Null(Assert.Single(detail.Lines).OwnProduct);
        Assert.Equal((1, "UnlinkedLines"), (detail.UnlinkedLineCount, detail.ReceiveBlockedReason));
        Assert.DoesNotContain("receive", detail.AllowedActions);
    }

    [Fact]
    public async Task AnExternalOrderIsNeverBlocked()
    {
        var detail = await ManagerDetailAsync(
            Composer(PurchasesPermissions.OrderManage), PurchaseOrderTestData.OrderIn(PurchaseOrderStatus.Confirmed));

        Assert.Equal((0, (string?)null), (detail.UnlinkedLineCount, detail.ReceiveBlockedReason));
        Assert.Contains("receive", detail.AllowedActions);
    }

    [Fact]
    public async Task AReaderSeesTheBlockWithoutActions()
    {
        var order = ConfirmedLinkedOrder(lines: 1);

        var detail = await ManagerDetailAsync(Composer(PurchasesPermissions.OrderRead), order);

        Assert.Equal((1, "UnlinkedLines"), (detail.UnlinkedLineCount, detail.ReceiveBlockedReason));
        Assert.Empty(detail.AllowedActions);
    }

    [Fact]
    public async Task WithTheWarehouseReceivingTheBlockIsStillTold()
    {
        _receivingMode.Enabled = true;
        var blocked = ConfirmedLinkedOrder(lines: 1);
        var linked = ConfirmedLinkedOrder(lines: 1);
        var own = _catalog.Add("NUEVO-1", "Producto propio", 19m);
        linked.LinkLineToCatalog(linked.Lines[0].Id, own.VariantId, created: false);
        var composer = Composer(PurchasesPermissions.OrderManage);

        var blockedDetail = await ManagerDetailAsync(composer, blocked);
        var linkedDetail = await ManagerDetailAsync(composer, linked);

        Assert.Equal((1, "UnlinkedLines"), (blockedDetail.UnlinkedLineCount, blockedDetail.ReceiveBlockedReason));
        Assert.DoesNotContain("receive", blockedDetail.AllowedActions);
        Assert.Equal((0, (string?)null), (linkedDetail.UnlinkedLineCount, linkedDetail.ReceiveBlockedReason));
        Assert.DoesNotContain("receive", linkedDetail.AllowedActions);
    }

    // Tarjeta 941: el detalle dice por qué cambió cada línea; sin motivo, sin cambio o en una externa es null.
    [Fact]
    public async Task TheDetailCarriesTheChangeReasonOfEachLine()
    {
        _suppliers.Add(PurchaseOrderTestData.SupplierId, "Textiles del Valle");
        var linked = PurchaseOrderTestData.SentLinkedOrder(
            [PurchaseOrderTestData.LinkedLine(code: "A"), PurchaseOrderTestData.LinkedLine(code: "B")]);
        linked.ApplyWholesalerApproval(
            [PurchaseOrderTestData.FinalOf(linked.Lines[0])], PurchaseOrderTestData.Now,
            removedReasons: new Dictionary<Guid, string> { [linked.Lines[1].Id] = "Descontinuado" });
        var composer = Composer(PurchasesPermissions.OrderRead);

        var detail = await composer.DetailAsync(linked, CancellationToken.None);
        var external = await composer.DetailAsync(
            PurchaseOrderTestData.OrderIn(PurchaseOrderStatus.Confirmed), CancellationToken.None);

        Assert.Equal([null, "Descontinuado"], detail.Lines.Select(line => line.ChangeReason));
        Assert.Null(Assert.Single(external.Lines).ChangeReason);
    }

    /// <summary>Una orden vinculada ya aprobada cuya única línea quedó ligada a <paramref name="variantId"/> del catálogo propio.</summary>
    private static PurchaseOrder ConfirmedLinkedOrderLinkedTo(Guid variantId)
    {
        var order = PurchaseOrderTestData.SentLinkedOrder();
        order.ApplyWholesalerApproval([PurchaseOrderTestData.FinalOf(order.Lines[0])], PurchaseOrderTestData.Now);
        order.LinkLineToCatalog(order.Lines[0].Id, variantId, created: true);
        return order;
    }

    private PurchaseOrderComposer Composer(params string[] permissions) =>
        new(
            new FakeExecutionContext(PurchaseOrderTestData.TenantId, permissions),
            _suppliers,
            _members,
            _receivingMode,
            _catalog,
            _wholesale);
}

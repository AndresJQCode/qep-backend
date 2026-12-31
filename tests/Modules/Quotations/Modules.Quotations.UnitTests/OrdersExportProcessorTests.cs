using BuildingBlocks.Domain.Catalog;
using BuildingBlocks.Domain.Identification;
using BuildingBlocks.Domain.Taxes;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// El Excel de pedidos con las columnas del ERP contable (ajuste 2026-09-20): una fila por línea
/// de producto, con los datos del pedido repetidos en cada una. Reemplaza a la tabla de pedidos
/// (Pedido, Cliente, Asesor...) que este archivo tenía hasta el spec 2026-09-15/17 — ese formato
/// sigue siendo lo que muestra la pantalla (order-table.tsx), pero ya no es lo que exporta este
/// procesador.
/// </summary>
public sealed class OrdersExportProcessorTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly Guid ProductId = Guid.CreateVersion7();
    private static readonly Guid OtherProductId = Guid.CreateVersion7();
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid CityId = Guid.CreateVersion7();
    private static readonly Guid CustomerCityId = Guid.CreateVersion7();
    private static readonly MemberId AdvisorId = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 9, 12, 15, 30, 0, TimeSpan.Zero);
    private static readonly DateOnly From = new(2026, 9, 1);
    private static readonly DateOnly To = new(2026, 9, 12);

    private static readonly QuotationCustomerRef DefaultCustomer = new(
        ClientId, TenantId, "CUC-001", IsActive: true, "Ferretería El Tornillo",
        "3001234567", "Calle 1 # 2-3", WithRetention: false, VatSurplus: false,
        Email: "cliente@ejemplo.co", CityName: "Bogotá", IdentificationNumber: "900123456");

    private static readonly QuotationVariantRef DefaultProduct = new(
        ProductId, ProductId, "Tornillo hexagonal", "TOR-001", ImageUrl: null, Scales: []);

    // Las partes del pedido son completas por dominio (`order.*.party_incomplete`), así que las
    // pruebas que sólo miran un campo las arman enteras.
    private static QuotationPartyDetails CompleteBillingParty(string name) => new()
    {
        Name = name,
        IdentificationNumber = "901555444-1",
        IdentificationType = PartyIdentificationType.Nit,
        Phone = "6015550000",
        Email = "facturas@ejemplo.co",
        Address = "Cra 7 # 1-2",
        DepartmentId = Guid.CreateVersion7(),
        CityId = Guid.CreateVersion7(),
    };

    private static QuotationPartyDetails CompleteShippingParty(
        string name, Guid? cityId, string address = "Zona Franca, Bodega 14") => new()
        {
            Name = name,
            Phone = "6015550000",
            Email = "bodega@ejemplo.co",
            Address = address,
            DepartmentId = Guid.CreateVersion7(),
            CityId = cityId ?? Guid.CreateVersion7(),
        };

    [Fact]
    public async Task WritesTheErpColumnsInOrder()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001")), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("Pedidos", writer.SheetName);
        Assert.Equal(
            [
                "EMPRESA", "Cod. Producto",
                "Cantidad", "Valor Unit", "IVA", "Descuento", "Nota Detalle",
                "Fecha Pago 1", "Fecha Pago 2", "Fecha Pago 3", "Fecha Pago 4", "Fecha Pago 5",
                "Ciudad", "Documento", "Pedido", "Direccion", "Observaciones", "Telefono", "Email",
                "Cod. Asesor", "Banco", "Cuenta",
                "V. Comprobante 1", "URL Comprobante 1", "V. Comprobante 2", "URL Comprobante 2",
                "V. Comprobante 3", "URL Comprobante 3", "V. Comprobante 4", "URL Comprobante 4",
                "V. Comprobante 5", "URL Comprobante 5",
                "Valor Unit sin IVA", "Fecha Pedido",
                "Banco y cuenta", "Total consignado", "Tasa IVA", "NIT Empresa", "Total facturado",
                "Retencion", "Valor Flete", "Cliente", "Documento de identidad",
            ],
            writer.Columns.Select(column => column.Header));
    }

    // Spec 2026-10-05, D7: la hoja se llama como diga el layout del tenant. Su importador la busca
    // por nombre ("MIGRACION 1") y antes había que renombrarla a mano en cada exportación.
    [Fact]
    public async Task TheSheetIsNamedAfterTheTenantsLayout()
    {
        var writer = new RecordingExportWorkbookWriter();
        var layouts = new InMemoryOrdersExportLayoutRepository();
        var layout = OrdersExportLayout.CreateDefault(TenantId, Now);
        Assert.True(layout.Replace(OrdersExportLayout.Effective(stored: null), "MIGRACION 1", Now));
        layouts.Add(layout);

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001")), writer, layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("MIGRACION 1", writer.SheetName);
    }

    // 2026-09-24: "Valor Unit sin IVA" va al final, por la misma razón que "Cod. Asesor". Es el
    // precio unitario bruto con el IVA que trae adentro quitado, antes del descuento — distinto de
    // "Valor Unit", que desde 2026-10-03 lleva el neto (con descuento y sin IVA).
    [Fact]
    public async Task ValorUnitSinIvaFollowsTheProofsWithTheVatRemovedFromTheUnitPrice()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow("PED-2026-0001", items: [(ProductId, 3m, 119_000m, 10m, 19)]);

        await NewProcessor(new StubOrderListRepository(row), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("Valor Unit sin IVA", writer.Columns[ValorUnitSinIvaIndex].Header);
        var cells = Assert.Single(writer.Rows);
        Assert.Equal(writer.Columns.Count, cells.Count);
        Assert.Equal(100_000m, cells[ValorUnitSinIvaIndex].Number);
        Assert.Null(cells[ValorUnitSinIvaIndex].Text);
    }

    // 2026-10-03: "Valor Unit" es lo que el ERP cobra por unidad: con el descuento ya aplicado y sin
    // IVA, para que Cantidad × Valor Unit cuadre con el IVA y los totales del pedido. 3 × 119.000
    // con 10% de descuento cobra 321.300, que sin el 19% de IVA son 270.000: 90.000 por unidad.
    // "Descuento" sigue siendo el monto de la línea, informativo.
    [Fact]
    public async Task ValorUnitIsTheUnitPriceWithTheDiscountAppliedAndWithoutVat()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow("PED-2026-0001", items: [(ProductId, 3m, 119_000m, 10m, 19)]);

        await NewProcessor(new StubOrderListRepository(row), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("Valor Unit", writer.Columns[ValorUnitIndex].Header);
        Assert.Equal("Descuento", writer.Columns[DescuentoIndex].Header);
        var cells = Assert.Single(writer.Rows);
        Assert.Equal(90_000m, cells[ValorUnitIndex].Number);
        Assert.Null(cells[ValorUnitIndex].Text);
        Assert.Equal(30_000m, cells[DescuentoIndex].Number);
        // La celda se lee junto a la base sin IVA: Cantidad × Valor Unit + Descuento = bruto sin IVA.
        Assert.Equal(300_000m, 3m * cells[ValorUnitIndex].Number!.Value + cells[DescuentoIndex].Number!.Value);
    }

    private const int ValorUnitIndex = 3;

    private const int DescuentoIndex = 5;

    private const int ValorUnitSinIvaIndex = 32;

    private const int FechaPedidoIndex = 33;

    private const int ClienteIndex = 41;

    private const int DocumentoIdentidadIndex = 42;

    // Ajuste 2026-09-25: "Fecha Pedido" es texto, como "Fecha Pago N", porque el ERP lo importa tal cual. Desde el spec
    // 2026-11-16 §5 es Order.OrderDate, que ya es un día del tenant: creado a las 22:00 del 11 en Bogotá (12 en UTC), el
    // pedido nace con fecha 11 y el archivo dice 11, sin pasar por el calendario.
    [Fact]
    public async Task FechaPedidoIsTheOrderDate()
    {
        var writer = new RecordingExportWorkbookWriter();
        var createdAt = new DateTimeOffset(2026, 9, 12, 3, 0, 0, TimeSpan.Zero); // 22:00 del 11 en Bogotá.

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", at: createdAt, orderDate: new DateOnly(2026, 9, 11))),
                writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(new ExportColumn("Fecha Pedido", 14), writer.Columns[FechaPedidoIndex]);
        var cell = Assert.Single(writer.Rows)[FechaPedidoIndex];
        Assert.Equal(ExportCell.OfText("2026-09-11"), cell);
    }

    // Ajuste 2026-10-28: "Cliente" es el nombre de la ficha del cliente, sin importar a nombre de quién
    // salga la factura; ese nombre lo dice "Nombre facturación" (billing_name), con la precedencia del PDF:
    // consumidor final, la parte de facturación propia, la razón social si el pedido factura a ella, y si
    // no el nombre de la ficha.
    [Fact]
    public async Task ClienteIsTheCustomersNameWithoutABillingParty()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001")), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(new ExportColumn("Cliente", 30), writer.Columns[ClienteIndex]);
        Assert.Equal(ExportCell.OfText("Ferretería El Tornillo"), Assert.Single(writer.Rows)[ClienteIndex]);
    }

    [Fact]
    public async Task ClienteStaysTheCustomersNameWhenTheQuotationHasABillingParty()
    {
        var writer = new RecordingExportWorkbookWriter();
        var parties = new QuotationParties(
            Billing: CompleteBillingParty("Distribuciones Andinas S.A.S."),
            Shipping: null,
            BillingVatSurplus: false);

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001", parties: parties)), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("Ferretería El Tornillo", Assert.Single(writer.Rows)[ClienteIndex].Text);
    }

    [Fact]
    public async Task ClienteStaysTheCustomersNameWhenTheQuotationBillsToTheBusinessName()
    {
        var writer = new RecordingExportWorkbookWriter();
        var customers = new StubQuotationCustomerLookup(DefaultCustomer with { BusinessName = "Tornillos del Valle S.A.S." });
        var parties = QuotationParties.Empty with { BillingUsesBusinessName = true };

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", parties: parties)),
                writer,
                customers: customers)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("Ferretería El Tornillo", Assert.Single(writer.Rows)[ClienteIndex].Text);
    }

    [Fact]
    public async Task ClienteStaysTheCustomersNameWhenTheQuotationBillsToTheFinalConsumer()
    {
        var writer = new RecordingExportWorkbookWriter();
        var parties = QuotationParties.Empty with { BillsToFinalConsumer = true };

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001", parties: parties)), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("Ferretería El Tornillo", Assert.Single(writer.Rows)[ClienteIndex].Text);
    }

    // «Nombre facturación» (billing_name): a nombre de quién sale la factura. Va oculta por defecto.
    private static InMemoryOrdersExportLayoutRepository BillingNameVisibleFirst() =>
        StoredLayout(OrdersExportColumnSetting.Catalog("billing_name", "Nombre facturación", visible: true));

    private static async Task<string> BillingNameAsync(QuotationParties parties, QuotationCustomerRef? customer)
    {
        var writer = new RecordingExportWorkbookWriter();
        var customers = new StubQuotationCustomerLookup(customer ?? DefaultCustomer);
        if (customer is null)
        {
            customers.Refs.Clear();
        }

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", parties: parties)),
                writer,
                customers: customers,
                layouts: BillingNameVisibleFirst())
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(new ExportColumn("Nombre facturación", 30), writer.Columns[0]);
        return Assert.Single(writer.Rows)[0].Text ?? string.Empty;
    }

    [Fact]
    public async Task BillingNameIsFinalConsumerWhenTheQuotationBillsToIt()
    {
        var name = await BillingNameAsync(QuotationParties.Empty with { BillsToFinalConsumer = true }, DefaultCustomer);

        Assert.Equal(FinalConsumers.Name, name);
    }

    [Fact]
    public async Task BillingNameIsTheBillingPartysNameWhenTheQuotationHasOne()
    {
        var parties = new QuotationParties(
            Billing: CompleteBillingParty("Distribuciones Andinas S.A.S."),
            Shipping: null,
            BillingVatSurplus: false);

        Assert.Equal("Distribuciones Andinas S.A.S.", await BillingNameAsync(parties, DefaultCustomer));
    }

    [Fact]
    public async Task BillingNameIsTheCustomersBusinessNameWhenTheQuotationBillsToIt()
    {
        var customer = DefaultCustomer with { BusinessName = "Tornillos del Valle S.A.S." };

        Assert.Equal(
            "Tornillos del Valle S.A.S.",
            await BillingNameAsync(QuotationParties.Empty with { BillingUsesBusinessName = true }, customer));
    }

    // Una razón social pedida pero vacía en la ficha no deja la celda en blanco: cae al contacto.
    [Fact]
    public async Task BillingNameFallsBackToTheContactNameWhenTheBusinessNameIsMissing()
    {
        Assert.Equal(
            "Ferretería El Tornillo",
            await BillingNameAsync(QuotationParties.Empty with { BillingUsesBusinessName = true }, DefaultCustomer));
    }

    [Fact]
    public async Task BillingNameIsTheCustomersNameWithoutABillingParty()
    {
        Assert.Equal("Ferretería El Tornillo", await BillingNameAsync(QuotationParties.Empty, DefaultCustomer));
    }

    [Fact]
    public async Task BillingNameIsEmptyWhenTheCustomerDoesNotResolve()
    {
        Assert.Equal(string.Empty, await BillingNameAsync(QuotationParties.Empty, customer: null));
    }

    [Fact]
    public async Task WithoutALayoutThatShowsItBillingNameIsNotWritten()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001")), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.DoesNotContain(writer.Columns, column => column.Header == "Nombre facturación");
        Assert.Equal(writer.Columns.Count, Assert.Single(writer.Rows).Count);
    }

    // Un cliente que el lookup no devuelve deja la celda vacía, sin correr las columnas.
    [Fact]
    public async Task ClienteIsEmptyWhenTheCustomerDoesNotResolve()
    {
        var writer = new RecordingExportWorkbookWriter();
        var customers = new StubQuotationCustomerLookup(DefaultCustomer);
        customers.Refs.Clear();

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001")),
                writer,
                customers: customers)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        var row = Assert.Single(writer.Rows);
        Assert.Equal(writer.Columns.Count, row.Count);
        Assert.Equal(ExportCell.OfText(string.Empty), row[ClienteIndex]);
    }

    // Ajuste 2026-09-26, reorganizado el 2026-10-28: "Documento de identidad" (customer_identification) es el número de
    // la ficha del cliente, la misma persona que nombra "Cliente", aunque el pedido facture a otra. El de quien se
    // factura es «Identificación facturación». "Documento" sigue siendo el CUC.
    [Fact]
    public async Task DocumentoIdentidadIsTheCustomersIdentificationNumberWithoutABillingParty()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001")), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(new ExportColumn("Documento de identidad", 18), writer.Columns[DocumentoIdentidadIndex]);
        var row = Assert.Single(writer.Rows);
        Assert.Equal(ExportCell.OfText("900123456"), row[DocumentoIdentidadIndex]);
        Assert.Equal("CUC-001", row[13].Text);
    }

    // La razón social es del mismo cliente: su NIT es el de la ficha.
    [Fact]
    public async Task DocumentoIdentidadIsTheCustomersNumberWhenTheQuotationBillsToTheBusinessName()
    {
        var writer = new RecordingExportWorkbookWriter();
        var customers = new StubQuotationCustomerLookup(DefaultCustomer with { BusinessName = "Tornillos del Valle S.A.S." });
        var parties = QuotationParties.Empty with { BillingUsesBusinessName = true };

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", parties: parties)),
                writer,
                customers: customers)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("900123456", Assert.Single(writer.Rows)[DocumentoIdentidadIndex].Text);
    }

    [Fact]
    public async Task DocumentoIdentidadStaysTheCustomersWhenTheQuotationBillsToTheFinalConsumer()
    {
        var writer = new RecordingExportWorkbookWriter();
        var parties = QuotationParties.Empty with { BillsToFinalConsumer = true };

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001", parties: parties)), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        // La ficha, no el genérico: el del consumidor final es «billing_identification_number».
        Assert.Equal("900123456", Assert.Single(writer.Rows)[DocumentoIdentidadIndex].Text);
    }

    // Una parte de facturación con nombre propio es otra persona, y desde 2026-09-26 trae su propio documento: sale en
    // «Identificación facturación». «Documento de identidad» sigue siendo el de la ficha.
    [Fact]
    public async Task DocumentoIdentidadStaysTheCustomersWhenTheBillingPartyHasItsOwnNumber()
    {
        var writer = new RecordingExportWorkbookWriter();
        var parties = new QuotationParties(
            Billing: CompleteBillingParty("Distribuciones Andinas S.A.S."),
            Shipping: null,
            BillingVatSurplus: false);

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001", parties: parties)), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(ExportCell.OfText("900123456"), Assert.Single(writer.Rows)[DocumentoIdentidadIndex]);
        Assert.Equal("901555444-1", await BillingNumberAsync(parties));
    }

    // Una parte guardada antes de que existiera el número tiene nombre y no documento: «Identificación facturación»
    // queda vacía en vez de ponerle el del cliente, que es otra persona.
    [Fact]
    public async Task BillingNumberIsEmptyWhenALegacyBillingPartyNamesSomeoneElseWithoutANumber()
    {
        var parties = new QuotationParties(
            Billing: CompleteBillingParty("Distribuciones Andinas S.A.S."),
            Shipping: null,
            BillingVatSurplus: false);

        Assert.Equal(string.Empty, await BillingNumberAsync(parties, legacy: row => typeof(OrderParty)
            .GetProperty(nameof(OrderParty.IdentificationNumber))!
            .SetValue(row.Billing, null)));
    }

    // «Identificación facturación» (billing_identification_number): consumidor final => su número genérico, parte
    // de facturación => el suyo (o vacío), ficha => el de la ficha.
    private static async Task<string> BillingNumberAsync(QuotationParties parties, Action<Order>? legacy = null)
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow("PED-2026-0001", parties: parties);
        legacy?.Invoke(row);

        await NewProcessor(
                new StubOrderListRepository(row),
                writer,
                layouts: StoredLayout(OrdersExportColumnSetting.Catalog(
                    "billing_identification_number", "Identificación facturación", visible: true)))
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(new ExportColumn("Identificación facturación", 18), writer.Columns[0]);
        return Assert.Single(writer.Rows)[0].Text ?? string.Empty;
    }

    [Fact]
    public async Task BillingNumberIsTheFinalConsumersGenericNumber()
    {
        Assert.Equal(
            "222222222222",
            await BillingNumberAsync(QuotationParties.Empty with { BillsToFinalConsumer = true }));
    }

    [Fact]
    public async Task BillingNumberIsTheCustomersWithoutABillingParty()
    {
        Assert.Equal("900123456", await BillingNumberAsync(QuotationParties.Empty));
    }

    [Fact]
    public async Task DocumentoIdentidadIsEmptyWhenTheCustomerDoesNotResolve()
    {
        var writer = new RecordingExportWorkbookWriter();
        var customers = new StubQuotationCustomerLookup(DefaultCustomer);
        customers.Refs.Clear();

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001")),
                writer,
                customers: customers)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(ExportCell.OfText(string.Empty), Assert.Single(writer.Rows)[DocumentoIdentidadIndex]);
    }

    [Fact]
    public async Task AnOrderWithTwoLinesWritesTwoRowsSharingTheOrderLevelData()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow(
            "PED-2026-0001",
            paymentMethod: "Transferencia",
            items:
            [
                (ProductId, 2m, 1000m, 0m, 19),
                (OtherProductId, 5m, 500m, 0m, 19),
            ]);

        await NewProcessor(new StubOrderListRepository(row), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(2, writer.Rows.Count);
        // Los campos del pedido se repiten igual en las dos filas.
        foreach (var cells in writer.Rows)
        {
            // Sin forma de pago ni valor a consignar: el pedido la trae y el Excel no.
            Assert.DoesNotContain(cells, cell => cell.Text == "Transferencia");
            Assert.Equal("PED-2026-0001", cells[14].Text);
        }

        // Cada fila trae su propia línea.
        Assert.Equal(2m, writer.Rows[0][2].Number);
        Assert.Equal(5m, writer.Rows[1][2].Number);
    }

    [Fact]
    public async Task EmpresaComesFromTheBillingAccountsCompany()
    {
        var writer = new RecordingExportWorkbookWriter();
        var billingAccount = new QuotationBillingAccount
        {
            CompanyId = CompanyId,
            BankName = "Bancolombia",
            AccountNumber = "123",
            Currency = "COP",
        };
        var companies = new StubQuotationCompanyLookup(new Dictionary<Guid, QuotationCompanyRef>
        {
            [CompanyId] = new(CompanyId, "Raíces Orgánicas", "901.846.471-5", DocumentType: "NIT", Country: "CO", IsActive: true, Address: null, Phone: null, BankAccounts: []),
        });

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", billingAccount: billingAccount)),
                writer,
                companies: companies)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("Raíces Orgánicas", Assert.Single(writer.Rows)[0].Text);
    }

    [Fact]
    public async Task NotaDetalleIsAlwaysEmpty()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001")), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(string.Empty, Assert.Single(writer.Rows)[6].Text);
    }

    // "Observaciones" es Order.Notes: la que se escribe al convertir o al editar el pedido, y la que
    // la pantalla del pedido rotula igual. Hasta el hotfix 2026-10-15 salía Quotation.Notes, y un
    // pedido con observaciones pero sin nota en la cotización (POB145) exportaba la celda vacía.
    // Desde el spec 2026-10-15 la fila ya no tiene cotización al lado: al convertir, el pedido
    // hereda sus notas (OrderTests), y el Excel sólo lee las del pedido.
    [Fact]
    public async Task ObservacionesIsTheOrdersNotes()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001", orderNotes: "Frágil")), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("Frágil", Assert.Single(writer.Rows)[16].Text);
    }

    // Spec 2026-11-14: «Notas del cliente» es la nota del comprador (Order.BuyerNotes); «Observaciones» sigue con Order.Notes.
    [Fact]
    public async Task BuyerNotesColumnReadsBuyerNotesAndObservacionesKeepsNotes()
    {
        var writer = new RecordingExportWorkbookWriter();
        var order = ShopifyOrder(QuotationParties.Empty, buyerNotes: "Sin cebolla");
        var layouts = StoredLayout(
            OrdersExportColumnSetting.Catalog("notes", "Observaciones", visible: true),
            OrdersExportColumnSetting.Catalog("buyer_notes", "Notas del cliente", visible: true));

        await NewProcessor(new StubOrderListRepository(order), writer, layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(["Observaciones", "Notas del cliente"], writer.Columns.Take(2).Select(column => column.Header));
        var row = Assert.Single(writer.Rows);
        Assert.Equal(("Shopify #1001", "Sin cebolla"), (row[0].Text, row[1].Text));
    }

    [Fact]
    public async Task DocumentoIsTheCustomersCuc()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001")), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("CUC-001", Assert.Single(writer.Rows)[13].Text);
    }

    // Sin parte de entrega propia: "los mismos datos del cliente" (el caso normal) resuelve
    // contra la ficha del cliente.
    [Fact]
    public async Task FallsBackToTheCustomersDataWithoutAShippingParty()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001", parties: QuotationParties.Empty)), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        var row = Assert.Single(writer.Rows);
        Assert.Equal("Bogotá", row[12].Text);
        Assert.Equal("Calle 1 # 2-3", row[15].Text);
        Assert.Equal("3001234567", row[17].Text);
        Assert.Equal("cliente@ejemplo.co", row[18].Text);
    }

    // Con parte de entrega propia, ésta gana sobre el cliente, incluida su ciudad (que se
    // resuelve aparte: la parte sólo guarda el id).
    [Fact]
    public async Task AShippingPartyWinsOverTheCustomersData()
    {
        var writer = new RecordingExportWorkbookWriter();
        var parties = new QuotationParties(
            Billing: null,
            Shipping: new QuotationPartyDetails
            {
                Name = "Bodega Norte",
                Phone = "6015550000",
                Email = "bodega@ejemplo.co",
                Address = "Zona Franca, Bodega 14",
                DepartmentId = Guid.CreateVersion7(),
                CityId = CityId,
            });
        var geography = new StubQuotationGeographyLookup(
            new Dictionary<Guid, string> { [CityId] = "Rionegro" });

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", parties: parties)),
                writer,
                geography: geography)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        var row = Assert.Single(writer.Rows);
        Assert.Equal("Rionegro", row[12].Text);
        Assert.Equal("Zona Franca, Bodega 14", row[15].Text);
        Assert.Equal("6015550000", row[17].Text);
        Assert.Equal("bodega@ejemplo.co", row[18].Text);
    }

    // Ajuste 2026-10-02: "Ciudad Coordinadora" sigue la misma precedencia que "Ciudad" (ContactFor):
    // con parte de entrega, la ciudad de la parte; sin ella, la del cliente. Pero el nombre es el de
    // Coordinadora, nunca el del DANE.
    [Fact]
    public async Task CiudadCoordinadoraIsTheShippingPartysCityAsCoordinadoraNamesIt()
    {
        var writer = new RecordingExportWorkbookWriter();
        var parties = new QuotationParties(
            Billing: null,
            Shipping: CompleteShippingParty("Bodega Norte", CityId));
        var customers = new StubQuotationCustomerLookup(DefaultCustomer with { CityId = CustomerCityId });
        var geography = new StubQuotationGeographyLookup(
            new Dictionary<Guid, string> { [CityId] = "Rionegro", [CustomerCityId] = "Abejorral" },
            new Dictionary<Guid, string> { [CityId] = "RIONEGRO (ANT)", [CustomerCityId] = "ABEJORRAL (ANT)" });

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", parties: parties)),
                writer,
                customers: customers,
                geography: geography,
                layouts: CoordinadoraCityVisibleFirst())
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("Ciudad Coordinadora", writer.Columns[0].Header);
        Assert.Equal("RIONEGRO (ANT)", Assert.Single(writer.Rows)[0].Text);
    }

    [Fact]
    public async Task CiudadCoordinadoraFallsBackToTheCustomersCityWithoutAShippingParty()
    {
        var writer = new RecordingExportWorkbookWriter();
        var customers = new StubQuotationCustomerLookup(DefaultCustomer with { CityId = CustomerCityId });
        var geography = new StubQuotationGeographyLookup(
            new Dictionary<Guid, string>(),
            new Dictionary<Guid, string> { [CustomerCityId] = "ABEJORRAL (ANT)" });

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", parties: QuotationParties.Empty)),
                writer,
                customers: customers,
                geography: geography,
                layouts: CoordinadoraCityVisibleFirst())
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("ABEJORRAL (ANT)", Assert.Single(writer.Rows)[0].Text);
    }

    // Un municipio que Coordinadora no lista, o un cliente sin ciudad (extranjero): vacía. Nunca el
    // nombre del DANE, que la transportadora no reconoce.
    [Fact]
    public async Task CiudadCoordinadoraIsEmptyWhenTheCityHasNoCoordinadoraName()
    {
        var writer = new RecordingExportWorkbookWriter();
        var customers = new StubQuotationCustomerLookup(DefaultCustomer with { CityId = CustomerCityId });
        var geography = new StubQuotationGeographyLookup(
            new Dictionary<Guid, string> { [CustomerCityId] = "Altos del Rosario" });

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", parties: QuotationParties.Empty)),
                writer,
                customers: customers,
                geography: geography,
                layouts: CoordinadoraCityVisibleFirst())
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(string.Empty, Assert.Single(writer.Rows)[0].Text);
    }

    // La parte de entrega manda aunque no tenga ciudad: igual que "Ciudad", no cae a la del cliente.
    [Fact]
    public async Task CiudadCoordinadoraIsEmptyWhenTheShippingPartyHasNoCity()
    {
        var writer = new RecordingExportWorkbookWriter();
        var parties = new QuotationParties(
            Billing: null,
            Shipping: CompleteShippingParty("Bodega Norte", null, "Zona Franca"));
        // Una parte guardada antes de que existiera la ciudad: el dominio ya no deja crearla, pero
        // las copiadas por la migración pueden venir así.
        var row = NewRow("PED-2026-0001", parties: parties);
        typeof(OrderParty).GetProperty(nameof(OrderParty.CityId))!.SetValue(row.Shipping, null);
        var customers = new StubQuotationCustomerLookup(DefaultCustomer with { CityId = CustomerCityId });
        var geography = new StubQuotationGeographyLookup(
            new Dictionary<Guid, string>(),
            new Dictionary<Guid, string> { [CustomerCityId] = "ABEJORRAL (ANT)" });

        await NewProcessor(
                new StubOrderListRepository(row),
                writer,
                customers: customers,
                geography: geography,
                layouts: CoordinadoraCityVisibleFirst())
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(string.Empty, Assert.Single(writer.Rows)[0].Text);
    }

    // Las ciudades de entrega y las de los clientes del lote en una sola consulta.
    [Fact]
    public async Task ResolvesTheCoordinadoraNamesOncePerBatchWithShippingAndCustomerCities()
    {
        var parties = new QuotationParties(
            Billing: null,
            Shipping: CompleteShippingParty("Bodega Norte", CityId));
        var customers = new StubQuotationCustomerLookup(DefaultCustomer with { CityId = CustomerCityId });
        var geography = new StubQuotationGeographyLookup(new Dictionary<Guid, string>());

        await NewProcessor(
                new StubOrderListRepository(
                    NewRow("PED-2026-0001", parties: parties),
                    NewRow("PED-2026-0002", parties: QuotationParties.Empty)),
                customers: customers,
                geography: geography)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(1, geography.FindCoordinadoraCityNamesCalls);
        Assert.Equal(
            new[] { CityId, CustomerCityId }.Order(),
            geography.LastCoordinadoraRequestedIds.Order());
    }

    // Oculta por defecto: el Excel de un tenant que no la prende no cambia.
    [Fact]
    public async Task WithoutALayoutThatShowsItCiudadCoordinadoraIsNotWritten()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001")), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.DoesNotContain(writer.Columns, column => column.Header == "Ciudad Coordinadora");
        Assert.Equal(writer.Columns.Count, Assert.Single(writer.Rows).Count);
    }

    // La columna nueva va oculta al final del efectivo: un layout que la pide visible la pone donde
    // la guarda, acá de primera, para leerla en la celda 0.
    private static InMemoryOrdersExportLayoutRepository CoordinadoraCityVisibleFirst() =>
        StoredLayout(OrdersExportColumnSetting.Catalog("coordinadora_city", "Ciudad Coordinadora", visible: true));

    // Spec 2026-10-26 tipo de persona, reubicada el 2026-10-28: «Tipo de persona facturación» describe a quien se
    // factura (OrderBilledParty.SourceFor), con el valor de contrato «Natural» / «Juridica».
    private static InMemoryOrdersExportLayoutRepository PersonTypeVisibleFirst() =>
        StoredLayout(OrdersExportColumnSetting.Catalog("billing_person_type", "Tipo de persona facturación", visible: true));

    private static QuotationParties BillingPartyOf(PartyPersonType? personType) =>
        new(
            Billing: CompleteBillingParty("Distribuciones Andinas S.A.S.") with { PersonType = personType },
            Shipping: null,
            BillingVatSurplus: false);

    [Fact]
    public async Task PersonTypeIsTheCustomersWhenThereIsNoBillingRow()
    {
        var writer = new RecordingExportWorkbookWriter();
        var customers = new StubQuotationCustomerLookup(DefaultCustomer with { PersonType = "Juridica" });

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", parties: QuotationParties.Empty)),
                writer,
                customers: customers,
                layouts: PersonTypeVisibleFirst())
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("Tipo de persona facturación", writer.Columns[0].Header);
        Assert.Equal(ExportCell.OfText("Juridica"), Assert.Single(writer.Rows)[0]);
    }

    [Fact]
    public async Task PersonTypeIsTheBillingRowsWhenItHasAName()
    {
        var writer = new RecordingExportWorkbookWriter();
        var customers = new StubQuotationCustomerLookup(DefaultCustomer with { PersonType = "Natural" });

        await NewProcessor(
                new StubOrderListRepository(
                    NewRow("PED-2026-0001", parties: BillingPartyOf(PartyPersonType.Juridica))),
                writer,
                customers: customers,
                layouts: PersonTypeVisibleFirst())
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(ExportCell.OfText("Juridica"), Assert.Single(writer.Rows)[0]);
    }

    // La fila de facturación es otra persona: si no trae tipo, la celda queda vacía y no toma el del cliente.
    [Fact]
    public async Task ABillingRowWithoutPersonTypeIsEmptyEvenIfTheCustomerHasOne()
    {
        var writer = new RecordingExportWorkbookWriter();
        var customers = new StubQuotationCustomerLookup(DefaultCustomer with { PersonType = "Juridica" });

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", parties: BillingPartyOf(null))),
                writer,
                customers: customers,
                layouts: PersonTypeVisibleFirst())
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(ExportCell.OfText(string.Empty), Assert.Single(writer.Rows)[0]);
    }

    [Fact]
    public async Task AFinalConsumerHasNoBillingPersonType()
    {
        var writer = new RecordingExportWorkbookWriter();
        var customers = new StubQuotationCustomerLookup(DefaultCustomer with { PersonType = "Juridica" });
        var parties = QuotationParties.Empty with { BillsToFinalConsumer = true };

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", parties: parties)),
                writer,
                customers: customers,
                layouts: PersonTypeVisibleFirst())
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        // Ajuste 2026-10-28: el consumidor final sólo lleva su número genérico; el tipo de persona queda vacío.
        Assert.Equal(ExportCell.OfText(string.Empty), Assert.Single(writer.Rows)[0]);
    }

    [Fact]
    public async Task PersonTypeIsRepeatedOnEveryLine()
    {
        var writer = new RecordingExportWorkbookWriter();
        var customers = new StubQuotationCustomerLookup(DefaultCustomer with { PersonType = "Natural" });
        var row = NewRow(
            "PED-2026-0001",
            parties: QuotationParties.Empty,
            items:
            [
                (ProductId, 2m, 1000m, 0m, 19),
                (OtherProductId, 5m, 500m, 0m, 19),
            ]);

        await NewProcessor(
                new StubOrderListRepository(row),
                writer,
                customers: customers,
                layouts: PersonTypeVisibleFirst())
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(2, writer.Rows.Count);
        Assert.All(writer.Rows, cells => Assert.Equal(ExportCell.OfText("Natural"), cells[0]));
    }

    // Oculta por defecto: el Excel de un tenant que no la prende no cambia.
    [Fact]
    public async Task WithoutALayoutThatShowsItPersonTypeIsNotWritten()
    {
        var writer = new RecordingExportWorkbookWriter();
        var customers = new StubQuotationCustomerLookup(DefaultCustomer with { PersonType = "Natural" });

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001")), writer, customers: customers)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.DoesNotContain(writer.Columns, column => column.Header is "Tipo de persona facturación" or "Tipo de persona cliente");
        Assert.Equal(writer.Columns.Count, Assert.Single(writer.Rows).Count);
    }

    // Ajuste 2026-10-28: dos grupos limpios. «customer_*» es siempre la ficha del cliente, aunque el pedido
    // facture a una parte propia o al consumidor final; «billing_*» siguen a OrderBilledParty.SourceFor:
    // consumidor final, la parte de facturación o la ficha.
    private static readonly Guid BillingCityId = Guid.CreateVersion7();
    private static readonly Guid BillingDepartmentId = Guid.CreateVersion7();

    private static readonly string[] CustomerKeys =
    [
        "customer_identification_type", "customer_identification", "customer_person_type", "customer_address",
        "customer_city", "customer_department", "customer_phone", "customer_email",
    ];

    private static readonly string[] BillingKeys =
    [
        "billing_identification_type", "billing_identification_number", "billing_person_type", "billing_address",
        "billing_city", "billing_department", "billing_phone", "billing_email",
    ];

    private static readonly string[] CustomerAndBillingKeys = [.. CustomerKeys, .. BillingKeys];

    private static readonly QuotationCustomerRef CustomerWithFullData = DefaultCustomer with
    {
        IdentificationType = "CC",
        PersonType = "Natural",
        CityName = "Bogotá",
        DepartmentName = "Cundinamarca",
    };

    private static InMemoryOrdersExportLayoutRepository CustomerAndBillingVisibleFirst() =>
        StoredLayout(CustomerAndBillingKeys
            .Select(key => OrdersExportColumnSetting.Catalog(
                key,
                OrdersExportColumnCatalog.Columns[OrdersExportColumnCatalog.IndexOf(key)].DefaultHeader,
                visible: true))
            .ToArray());

    private static StubQuotationGeographyLookup BillingGeography() =>
        new(
            new Dictionary<Guid, string> { [BillingCityId] = "Medellín" },
            departmentNames: new Dictionary<Guid, string> { [BillingDepartmentId] = "Antioquia" });

    private static QuotationParties BillingPartyNamed(string name) =>
        new(
            Billing: CompleteBillingParty(name) with
            {
                CityId = BillingCityId,
                DepartmentId = BillingDepartmentId,
            },
            Shipping: null,
            BillingVatSurplus: false);

    private static async Task<IReadOnlyList<ExportCell>> CustomerAndBillingCellsAsync(
        QuotationParties parties,
        QuotationCustomerRef? customer,
        StubQuotationGeographyLookup? geography = null,
        Action<Order>? legacy = null)
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow("PED-2026-0001", parties: parties);
        legacy?.Invoke(row);
        var customers = new StubQuotationCustomerLookup(customer ?? DefaultCustomer);
        if (customer is null)
        {
            customers.Refs.Clear();
        }

        await NewProcessor(
                new StubOrderListRepository(row),
                writer,
                customers: customers,
                geography: geography ?? BillingGeography(),
                layouts: CustomerAndBillingVisibleFirst())
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(
            CustomerAndBillingKeys.Select(key => OrdersExportColumnCatalog.Columns[OrdersExportColumnCatalog.IndexOf(key)].DefaultHeader),
            writer.Columns.Take(CustomerAndBillingKeys.Length).Select(column => column.Header));
        return Assert.Single(writer.Rows).Take(CustomerAndBillingKeys.Length).ToArray();
    }

    private static ExportCell[] Texts(IEnumerable<string> values) => values.Select(ExportCell.OfText).ToArray();

    private static readonly string[] FullCustomerTexts =
        ["CC", "900123456", "Natural", "Calle 1 # 2-3", "Bogotá", "Cundinamarca", "3001234567", "cliente@ejemplo.co"];

    private static readonly string[] EmptyTexts = Enumerable.Repeat(string.Empty, 8).ToArray();

    [Fact]
    public async Task CustomerColumnsAreTheCustomersAndBillingColumnsAreTheBillingPartysWhenTheyDiffer()
    {
        var cells = await CustomerAndBillingCellsAsync(
            BillingPartyNamed("Distribuciones Andinas S.A.S."), CustomerWithFullData);

        // El tipo de persona de la parte queda vacío (no trae) aunque la ficha sea «Natural»: nunca el del cliente.
        Assert.Equal(
            Texts([.. FullCustomerTexts, "NIT", "901555444-1", string.Empty, "Cra 7 # 1-2", "Medellín", "Antioquia", "6015550000", "facturas@ejemplo.co"]),
            cells);
    }

    [Fact]
    public async Task ABillingPartysPersonTypeIsItsOwn()
    {
        var parties = new QuotationParties(
            Billing: CompleteBillingParty("Distribuciones Andinas S.A.S.") with { PersonType = PartyPersonType.Juridica },
            Shipping: null,
            BillingVatSurplus: false);

        var cells = await CustomerAndBillingCellsAsync(parties, CustomerWithFullData);

        Assert.Equal("Natural", cells[2].Text);
        Assert.Equal("Juridica", cells[10].Text);
    }

    [Fact]
    public async Task WithoutABillingPartyTheBillingColumnsFallBackToTheCustomer()
    {
        var cells = await CustomerAndBillingCellsAsync(QuotationParties.Empty, CustomerWithFullData);

        Assert.Equal(Texts([.. FullCustomerTexts, .. FullCustomerTexts]), cells);
    }

    // La parte de facturación es otra persona: lo que no trae queda vacío, nunca con lo del cliente. Hoy el dominio
    // exige el tipo de documento, así que la que no lo trae es una guardada antes de la columna.
    [Fact]
    public async Task ABillingPartyWithAMissingFieldLeavesItEmptyInsteadOfTheCustomers()
    {
        var cells = await CustomerAndBillingCellsAsync(
            BillingPartyNamed("Distribuciones Andinas S.A.S."),
            CustomerWithFullData,
            // Ni su ciudad ni su departamento resuelven en Geography.
            new StubQuotationGeographyLookup(new Dictionary<Guid, string>()),
            legacy: row => typeof(OrderParty)
                .GetProperty(nameof(OrderParty.IdentificationType))!
                .SetValue(row.Billing, null));

        Assert.Equal(
            Texts([.. FullCustomerTexts, string.Empty, "901555444-1", string.Empty, "Cra 7 # 1-2", string.Empty, string.Empty, "6015550000", "facturas@ejemplo.co"]),
            cells);
    }

    // El consumidor final sólo tiene su número genérico: las de facturación quedan vacías salvo el número
    // («222222222222»), y las del cliente siguen siendo las de su ficha.
    [Fact]
    public async Task AFinalConsumerOnlyKeepsTheGenericBillingNumberAndTheCustomersStayTheFichas()
    {
        var parties = QuotationParties.Empty with { BillsToFinalConsumer = true };

        var cells = await CustomerAndBillingCellsAsync(parties, CustomerWithFullData);

        Assert.Equal(
            Texts([.. FullCustomerTexts, string.Empty, FinalConsumers.ColombianIdentificationNumber, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty]),
            cells);
        Assert.Equal("222222222222", FinalConsumers.ColombianIdentificationNumber);
    }

    // Con el nombre incluido: para el consumidor final todo «billing_*» queda vacío salvo el número y el nombre.
    [Fact]
    public async Task AFinalConsumerLeavesEveryBillingCellEmptyExceptTheNumberAndTheName()
    {
        var writer = new RecordingExportWorkbookWriter();
        string[] keys = ["billing_name", .. BillingKeys];
        var layouts = StoredLayout(keys
            .Select(key => OrdersExportColumnSetting.Catalog(
                key,
                OrdersExportColumnCatalog.Columns[OrdersExportColumnCatalog.IndexOf(key)].DefaultHeader,
                visible: true))
            .ToArray());
        var parties = QuotationParties.Empty with { BillsToFinalConsumer = true };

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", parties: parties)),
                writer,
                customers: new StubQuotationCustomerLookup(CustomerWithFullData),
                geography: BillingGeography(),
                layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        var cells = Assert.Single(writer.Rows).Take(keys.Length).ToArray();
        for (var index = 0; index < keys.Length; index++)
        {
            var expected = keys[index] switch
            {
                "billing_name" => FinalConsumers.Name,
                "billing_identification_number" => FinalConsumers.ColombianIdentificationNumber,
                _ => string.Empty,
            };
            Assert.Equal(ExportCell.OfText(expected), cells[index]);
        }
    }

    // Spec 2026-12-12 B2: el documento del consumidor final sale del país de la empresa facturadora; sin NIF genérico
    // en España ni en otro país, la celda queda vacía.
    [Fact]
    public async Task ASpanishFinalConsumerLeavesTheBillingIdentificationEmpty()
    {
        var (name, identification) = await FinalConsumerBillingCellsAsync("ES");

        Assert.Equal("Consumidor final", name.Text);
        Assert.Equal(string.Empty, identification.Text);
    }

    [Fact]
    public async Task AnotherCountryFinalConsumerLeavesTheBillingIdentificationEmpty()
    {
        var (name, identification) = await FinalConsumerBillingCellsAsync("CR");

        Assert.Equal("Consumidor final", name.Text);
        Assert.Equal(string.Empty, identification.Text);
    }

    private static async Task<(ExportCell Name, ExportCell Identification)> FinalConsumerBillingCellsAsync(string country)
    {
        var writer = new RecordingExportWorkbookWriter();
        string[] keys = ["billing_name", "billing_identification_number"];
        var layouts = StoredLayout(
            keys
                .Select(key => OrdersExportColumnSetting.Catalog(
                    key,
                    OrdersExportColumnCatalog.Columns[OrdersExportColumnCatalog.IndexOf(key)].DefaultHeader,
                    visible: true))
                .ToArray());

        await NewProcessor(
                new StubOrderListRepository(NewRow(
                    "PED-2026-0001",
                    parties: QuotationParties.Empty with { BillsToFinalConsumer = true },
                    billingAccount: DefaultBillingAccount with { Country = country })),
                writer,
                customers: new StubQuotationCustomerLookup(CustomerWithFullData),
                geography: BillingGeography(),
                layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        var cells = Assert.Single(writer.Rows).Take(2).ToArray();
        return (cells[0], cells[1]);
    }

    [Fact]
    public async Task CustomerColumnsAreEmptyWhenTheCustomerDoesNotResolve()
    {
        var cells = await CustomerAndBillingCellsAsync(
            BillingPartyNamed("Distribuciones Andinas S.A.S."), customer: null);

        Assert.Equal(
            Texts([.. EmptyTexts, "NIT", "901555444-1", string.Empty, "Cra 7 # 1-2", "Medellín", "Antioquia", "6015550000", "facturas@ejemplo.co"]),
            cells);
    }

    // Spec 2026-11-27: la facturación guarda CO literal, y una colombiana sigue leyendo ciudad y departamento de Geography.
    [Fact]
    public async Task ABillingPartyWithTheLiteralColombiaCodeKeepsItsCityAndDepartmentFromGeography()
    {
        var parties = new QuotationParties(
            Billing: CompleteBillingParty("Distribuciones Andinas S.A.S.") with
            {
                Country = "CO",
                CityId = BillingCityId,
                DepartmentId = BillingDepartmentId,
            },
            Shipping: null,
            BillingVatSurplus: false);

        var cells = await CustomerAndBillingCellsAsync(
            parties,
            CustomerWithFullData,
            legacy: row => Assert.Equal("CO", row.Billing!.Country));

        Assert.Equal("Medellín", cells[12].Text);
        Assert.Equal("Antioquia", cells[13].Text);
    }

    // Una facturación vieja (país null con ciudad de DIVIPOLA) es Colombia y se lee igual que antes.
    [Fact]
    public async Task ALegacyBillingPartyWithoutCountryButWithACityIsStillColombian()
    {
        var cells = await CustomerAndBillingCellsAsync(
            BillingPartyNamed("Distribuciones Andinas S.A.S."),
            CustomerWithFullData,
            legacy: row => Assert.Null(row.Billing!.Country));

        Assert.Equal("Medellín", cells[12].Text);
        Assert.Equal("Antioquia", cells[13].Text);
    }

    // Una facturación fuera de Colombia escribe el texto de su ciudad y no consulta ids de DIVIPOLA.
    [Fact]
    public async Task AForeignBillingPartyWritesItsCityText()
    {
        var parties = new QuotationParties(
            Billing: CompleteBillingParty("Andean Supplies") with
            {
                Country = "US",
                CityName = "Miami",
                DepartmentId = null,
                CityId = null,
                IdentificationType = PartyIdentificationType.TaxId,
            },
            Shipping: null,
            BillingVatSurplus: false);

        var cells = await CustomerAndBillingCellsAsync(parties, CustomerWithFullData);

        Assert.Equal("Miami", cells[12].Text);
        Assert.Equal(string.Empty, cells[13].Text);
    }

    // Una consulta de departamentos por lote, con los de las partes de facturación (spec 2026-09-15, E6).
    [Fact]
    public async Task ResolvesTheBillingDepartmentsOncePerBatch()
    {
        var geography = BillingGeography();
        var parties = BillingPartyNamed("Distribuciones Andinas S.A.S.");

        await NewProcessor(
                new StubOrderListRepository(
                    NewRow("PED-2026-0001", parties: parties), NewRow("PED-2026-0002", parties: parties)),
                geography: geography,
                layouts: CustomerAndBillingVisibleFirst())
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(1, geography.FindDepartmentNamesCalls);
        Assert.Equal([BillingDepartmentId], geography.LastDepartmentRequestedIds.Distinct());
    }

    // Ajuste 2026-10-28: «shipping_*» es a quién se despacha. Con parte de envío salen sus datos (lo que no trae
    // queda vacío, nunca con lo del cliente); sin parte —recoger en tienda incluido— caen a la ficha del cliente,
    // como las columnas de entrega de siempre.
    private static readonly Guid ShippingCityId = Guid.CreateVersion7();
    private static readonly Guid ShippingDepartmentId = Guid.CreateVersion7();

    private static readonly string[] ShippingKeys =
    [
        "shipping_name", "shipping_identification_type", "shipping_identification_number", "shipping_person_type",
        "shipping_address", "shipping_city", "shipping_city_coordinadora", "shipping_department", "shipping_phone", "shipping_email",
    ];

    private static StubQuotationGeographyLookup ShippingGeography() =>
        new(
            new Dictionary<Guid, string> { [ShippingCityId] = "Cali" },
            departmentNames: new Dictionary<Guid, string> { [ShippingDepartmentId] = "Valle del Cauca" },
            coordinadoraNames: new Dictionary<Guid, string> { [ShippingCityId] = "CALI (VALLE)" });

    private static QuotationParties ShippingPartyOf() =>
        new(
            Billing: null,
            Shipping: CompleteShippingParty("Bodega Sur", ShippingCityId) with { DepartmentId = ShippingDepartmentId },
            BillingVatSurplus: false);

    private static async Task<IReadOnlyList<ExportCell>> ShippingCellsAsync(
        QuotationParties parties, QuotationCustomerRef? customer, Action<Order>? legacy = null, Order? order = null)
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = order ?? NewRow("PED-2026-0001", parties: parties);
        legacy?.Invoke(row);
        var customers = new StubQuotationCustomerLookup(customer ?? DefaultCustomer);
        if (customer is null)
        {
            customers.Refs.Clear();
        }

        await NewProcessor(
                new StubOrderListRepository(row),
                writer,
                customers: customers,
                geography: ShippingGeography(),
                layouts: StoredLayout(ShippingKeys
                    .Select(key => OrdersExportColumnSetting.Catalog(
                        key,
                        OrdersExportColumnCatalog.Columns[OrdersExportColumnCatalog.IndexOf(key)].DefaultHeader,
                        visible: true))
                    .ToArray()))
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(
            ShippingKeys.Select(key => OrdersExportColumnCatalog.Columns[OrdersExportColumnCatalog.IndexOf(key)].DefaultHeader),
            writer.Columns.Take(ShippingKeys.Length).Select(column => column.Header));
        return Assert.Single(writer.Rows).Take(ShippingKeys.Length).ToArray();
    }

    // La parte de entrega no guarda documento ni tipo de persona (OrderParty.IdentificationNumber/PersonType/
    // IdentificationType son siempre null en ella): esas tres salen vacías, nunca las de la ficha.
    [Fact]
    public async Task ShippingColumnsAreTheShippingPartysWhenTheOrderHasOne()
    {
        var cells = await ShippingCellsAsync(ShippingPartyOf(), CustomerWithFullData);

        Assert.Equal(
            Texts(["Bodega Sur", string.Empty, string.Empty, string.Empty, "Zona Franca, Bodega 14", "Cali", "CALI (VALLE)", "Valle del Cauca", "6015550000", "bodega@ejemplo.co"]),
            cells);
    }

    // La parte de envío es otra persona: lo que no trae queda vacío, nunca con lo del cliente.
    [Fact]
    public async Task AShippingPartyWithMissingFieldsLeavesThemEmptyInsteadOfTheCustomers()
    {
        var cells = await ShippingCellsAsync(
            ShippingPartyOf(),
            CustomerWithFullData,
            legacy: row =>
            {
                var shipping = row.Parties.Single(party => party.Role == QuotationPartyRole.Shipping);
                foreach (var name in new[] { nameof(OrderParty.DepartmentId), nameof(OrderParty.Name) })
                {
                    typeof(OrderParty).GetProperty(name)!.SetValue(shipping, null);
                }
            });

        Assert.Equal(
            Texts([string.Empty, string.Empty, string.Empty, string.Empty, "Zona Franca, Bodega 14", "Cali", "CALI (VALLE)", string.Empty, "6015550000", "bodega@ejemplo.co"]),
            cells);
    }

    [Fact]
    public async Task WithoutAShippingPartyTheShippingColumnsFallBackToTheCustomer()
    {
        var cells = await ShippingCellsAsync(QuotationParties.Empty, CustomerWithFullData with { CityId = ShippingCityId });

        Assert.Equal(
            Texts(["Ferretería El Tornillo", "CC", "900123456", "Natural", "Calle 1 # 2-3", "Bogotá", "CALI (VALLE)", "Cundinamarca", "3001234567", "cliente@ejemplo.co"]),
            cells);
    }

    // Un pedido de Shopify sin parte de envío es uno cuya dirección no llegó o no se resolvió: el Excel no puede decir que
    // se despacha al domicilio del cliente. Ciudad y departamento son de esa misma dirección, así que quedan vacíos.
    [Fact]
    public async Task AShopifyOrderWithoutAShippingPartyLeavesTheDeliveryToBeConfirmed()
    {
        var cells = await ShippingCellsAsync(
            QuotationParties.Empty,
            CustomerWithFullData with { CityId = ShippingCityId },
            order: ShopifyOrder(QuotationParties.Empty));

        Assert.Equal(
            Texts(["Ferretería El Tornillo", "CC", "900123456", "Natural", "Dirección por confirmar", string.Empty, string.Empty, string.Empty, "3001234567", "cliente@ejemplo.co"]),
            cells);
    }

    [Fact]
    public async Task AShopifyOrderWithoutAShippingPartyLeavesDireccionToBeConfirmed()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(new StubOrderListRepository(ShopifyOrder(QuotationParties.Empty)), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        var row = Assert.Single(writer.Rows);
        Assert.Equal(
            (string.Empty, "Dirección por confirmar", "3001234567", "cliente@ejemplo.co"),
            (row[12].Text, row[15].Text, row[17].Text, row[18].Text));
    }

    [Fact]
    public async Task AShopifyOrderWithAShippingPartyWritesItsAddress()
    {
        var cells = await ShippingCellsAsync(
            ShippingPartyOf(), CustomerWithFullData, order: ShopifyOrder(ShippingPartyOf()));

        Assert.Equal(
            Texts(["Zona Franca, Bodega 14", "Cali", "CALI (VALLE)", "Valle del Cauca"]),
            cells.Skip(4).Take(4));
    }

    [Fact]
    public async Task AShopifyStorePickupKeepsTheCustomersAddress()
    {
        var cells = await ShippingCellsAsync(StorePickup, CustomerWithFullData, order: ShopifyOrder(StorePickup));

        Assert.Equal(ExportCell.OfText("Calle 1 # 2-3"), cells[4]);
    }

    [Fact]
    public async Task ShippingColumnsAreEmptyWithoutShippingPartyWhenTheCustomerDoesNotResolve()
    {
        var cells = await ShippingCellsAsync(QuotationParties.Empty, customer: null);

        Assert.Equal(Texts(Enumerable.Repeat(string.Empty, 10)), cells);
    }

    // Una consulta de departamentos por lote, con los de facturación y los de envío.
    [Fact]
    public async Task ResolvesTheShippingDepartmentsInTheSameBatchQuery()
    {
        var geography = ShippingGeography();

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", parties: ShippingPartyOf())),
                geography: geography)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(1, geography.FindDepartmentNamesCalls);
        Assert.Contains(ShippingDepartmentId, geography.LastDepartmentRequestedIds);
    }

    // Ocultas por defecto: el Excel de un tenant que no las prende no cambia.
    [Fact]
    public async Task WithoutALayoutThatShowsThemShippingColumnsAreNotWritten()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001", parties: ShippingPartyOf())), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.DoesNotContain(writer.Columns, column => column.Header.EndsWith(" envío", StringComparison.Ordinal));
        Assert.Equal(writer.Columns.Count, Assert.Single(writer.Rows).Count);
    }

    // Ocultas por defecto: el Excel de un tenant que no las prende no cambia.
    [Fact]
    public async Task WithoutALayoutThatShowsThemCustomerAndBillingColumnsAreNotWritten()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001")), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        // «Cliente» y «Documento de identidad» (customer_name, customer_identification) sí nacen visibles.
        Assert.DoesNotContain(writer.Columns, column => column.Header.EndsWith("facturación", StringComparison.Ordinal));
        Assert.DoesNotContain(writer.Columns, column => column.Header.EndsWith(" cliente", StringComparison.Ordinal));
        Assert.Equal(writer.Columns.Count, Assert.Single(writer.Rows).Count);
    }

    // Spec 2026-10-05 (recoger en tienda): "Transportadora" sale por pedido desde la cotización.
    // Hasta entonces la hoja del tenant la tenía fija en "Coordinadora", así que quien despachaba no
    // se enteraba de que el cliente pasaba a recoger. Los dos textos son contrato del ERP del tenant
    // y se fijan literales: cambiar la constante tiene que romper estas pruebas.
    [Fact]
    public async Task TransportadoraIsRecogerEnTiendaWhenTheQuotationIsAStorePickup()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", parties: StorePickup)),
                writer,
                layouts: CarrierVisibleFirst())
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(new ExportColumn("Transportadora", 20), writer.Columns[0]);
        Assert.Equal(ExportCell.OfText("Recoger en tienda"), Assert.Single(writer.Rows)[0]);
    }

    [Fact]
    public async Task TransportadoraIsCoordinadoraWhenTheQuotationIsNotAStorePickup()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", parties: QuotationParties.Empty)),
                writer,
                layouts: CarrierVisibleFirst())
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(ExportCell.OfText("Coordinadora"), Assert.Single(writer.Rows)[0]);
    }

    // Review Focus 1: es un dato del pedido, como "Pedido" o "Direccion", así que se repite en cada
    // una de sus líneas.
    [Fact]
    public async Task TransportadoraRepeatsOnEveryLineOfAStorePickupOrder()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow(
            "PED-2026-0001",
            parties: StorePickup,
            items:
            [
                (ProductId, 2m, 1000m, 0m, 19),
                (OtherProductId, 5m, 500m, 0m, 19),
            ]);

        await NewProcessor(new StubOrderListRepository(row), writer, layouts: CarrierVisibleFirst())
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(2, writer.Rows.Count);
        Assert.All(writer.Rows, cells => Assert.Equal(ExportCell.OfText("Recoger en tienda"), cells[0]));
    }

    // Review Focus 2: un pedido de recogida y uno con envío en el mismo lote. Cada fila con lo suyo:
    // un valor calculado una vez por lote arrastraría "Recoger en tienda" al otro pedido.
    [Fact]
    public async Task TransportadoraIsDecidedPerOrderWithinTheSameBatch()
    {
        var writer = new RecordingExportWorkbookWriter();
        var layouts = StoredLayout(
            OrdersExportColumnSetting.Catalog("carrier", "Transportadora", visible: true),
            OrdersExportColumnSetting.Catalog("order_number", "Pedido", visible: true));

        await NewProcessor(
                new StubOrderListRepository(
                    NewRow("PED-2026-0001", parties: StorePickup),
                    NewRow("PED-2026-0002", parties: QuotationParties.Empty)),
                writer,
                layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(
            new Dictionary<string, string>
            {
                ["PED-2026-0001"] = "Recoger en tienda",
                ["PED-2026-0002"] = "Coordinadora",
            },
            writer.Rows.ToDictionary(cells => cells[1].Text!, cells => cells[0].Text!));
    }

    // Review Focus 3, decisión del owner (2026-10-05): la recogida sólo cambia "Transportadora". El
    // dominio descarta la parte de entrega que llegue con la recogida, así que "Direccion" cae a la
    // del cliente, como en cualquier pedido sin parte de entrega propia. No se vacía.
    [Fact]
    public async Task RecogerEnTiendaKeepsTheCustomersAddressInDireccion()
    {
        var writer = new RecordingExportWorkbookWriter();
        var parties = new QuotationParties(
            Billing: null,
            Shipping: new QuotationPartyDetails { Name = "Bodega Norte", Address = "Zona Franca, Bodega 14" },
            IsStorePickup: true);
        var layouts = StoredLayout(
            OrdersExportColumnSetting.Catalog("carrier", "Transportadora", visible: true),
            OrdersExportColumnSetting.Catalog("address", "Direccion", visible: true));

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001", parties: parties)), writer, layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        var cells = Assert.Single(writer.Rows);
        Assert.Equal(ExportCell.OfText("Recoger en tienda"), cells[0]);
        Assert.Equal(ExportCell.OfText("Calle 1 # 2-3"), cells[1]);
    }

    // Review Focus 4: oculta por defecto. El Excel de un tenant que no la prende no cambia: ni
    // encabezado nuevo ni celda de más.
    [Fact]
    public async Task WithoutALayoutThatShowsItTransportadoraIsNotWritten()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001", parties: StorePickup)), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(OrdersExportProcessor.Columns, writer.Columns);
        Assert.DoesNotContain(writer.Columns, column => column.Header == "Transportadora");
        Assert.Equal(writer.Columns.Count, Assert.Single(writer.Rows).Count);
    }

    // Spec 2026-10-17 flete §7 (D-F8): la transportadora sale del pedido; sin ella, "Coordinadora".
    [Fact]
    public async Task CarrierColumnUsesTheOrdersCarrier()
    {
        var writer = new RecordingExportWorkbookWriter();
        var shipping = new ShippingDetails(null, "Servientrega", FreightChargeMode.Charged, 15_000m, 19);

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", shipping: shipping)),
                writer,
                layouts: CarrierVisibleFirst())
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(ExportCell.OfText("Servientrega"), Assert.Single(writer.Rows)[0]);
    }

    [Fact]
    public async Task CarrierColumnFallsBackToCoordinadoraWithoutCarrier()
    {
        var writer = new RecordingExportWorkbookWriter();
        var shipping = new ShippingDetails(null, null, FreightChargeMode.Free, 0m, 0);

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", shipping: shipping)),
                writer,
                layouts: CarrierVisibleFirst())
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(ExportCell.OfText("Coordinadora"), Assert.Single(writer.Rows)[0]);
    }

    private static readonly string[] FreightKeys =
        ["freight_amount", "freight_without_tax", "freight_tax", "freight_charge_mode", "cash_on_delivery"];

    private static async Task<IReadOnlyList<ExportCell>> FreightCellsAsync(Order order)
    {
        var writer = new RecordingExportWorkbookWriter();
        var layouts = StoredLayout(
            [.. FreightKeys.Select(key => OrdersExportColumnSetting.Catalog(key, key, visible: true))]);

        await NewProcessor(new StubOrderListRepository(order), writer, layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        return Assert.Single(writer.Rows).Take(5).ToArray();
    }

    [Fact]
    public async Task FreightColumnsForAChargedFreight()
    {
        var cells = await FreightCellsAsync(NewRow(
            "PED-2026-0001",
            shipping: new ShippingDetails(null, "Servientrega", FreightChargeMode.Charged, 15_000m, 19)));

        Assert.Equal(
            [ExportCell.OfNumber(15_000m), ExportCell.OfNumber(12_605.04m), ExportCell.OfNumber(2_394.96m),
                ExportCell.OfText("Cobrado"), ExportCell.OfText("No")],
            cells);
    }

    [Fact]
    public async Task FreightColumnsForAFreeFreight()
    {
        var cells = await FreightCellsAsync(NewRow(
            "PED-2026-0001",
            shipping: new ShippingDetails(null, "Servientrega", FreightChargeMode.Free, 0m, 0)));

        Assert.Equal(
            [ExportCell.OfNumber(0m), ExportCell.OfNumber(0m), ExportCell.OfNumber(0m),
                ExportCell.OfText("Gratis"), ExportCell.OfText("No")],
            cells);
    }

    [Fact]
    public async Task FreightColumnsForAnOnDeliveryFreight()
    {
        var cells = await FreightCellsAsync(NewRow(
            "PED-2026-0001",
            shipping: new ShippingDetails(null, "Servientrega", FreightChargeMode.OnDelivery, 0m, 0)));

        Assert.Equal(
            [ExportCell.OfText(string.Empty), ExportCell.OfNumber(0m), ExportCell.OfNumber(0m),
                ExportCell.OfText("Al cobro"), ExportCell.OfText("No")],
            cells);
    }

    // Recogida: el dominio no deja que un pedido de recogida lleve flete, transportadora ni contraentrega
    // (spec §5.2, lo rechaza), así que el pedido llega sin envío: valor y modo vacíos, desglose en 0 y
    // sin contraentrega.
    [Fact]
    public async Task FreightColumnsAreEmptyForAStorePickup()
    {
        var cells = await FreightCellsAsync(NewRow(
            "PED-2026-0001",
            parties: StorePickup));

        Assert.Equal(
            [ExportCell.OfText(string.Empty), ExportCell.OfNumber(0m), ExportCell.OfNumber(0m),
                ExportCell.OfText(string.Empty), ExportCell.OfText("No")],
            cells);
    }

    [Fact]
    public async Task CashOnDeliveryColumnSaysSi()
    {
        var cells = await FreightCellsAsync(NewRow(
            "PED-2026-0001",
            shipping: new ShippingDetails(null, "Servientrega", FreightChargeMode.Free, 0m, 0),
            paymentMode: PaymentMode.CashOnDelivery));

        Assert.Equal(ExportCell.OfText("Sí"), cells[4]);
    }

    private static readonly QuotationParties StorePickup = new(Billing: null, Shipping: null, IsStorePickup: true);

    // La columna nueva va oculta al final del efectivo: un layout que la pide visible la pone donde
    // la guarda, acá de primera, para leerla en la celda 0.
    private static InMemoryOrdersExportLayoutRepository CarrierVisibleFirst() =>
        StoredLayout(OrdersExportColumnSetting.Catalog("carrier", "Transportadora", visible: true));

    [Fact]
    public async Task PaymentDatesFillFromTheProofsUploadedAtInTheTenantsLocalTime()
    {
        var writer = new RecordingExportWorkbookWriter();
        var convertedAt = new DateTimeOffset(2026, 9, 12, 15, 0, 0, TimeSpan.Zero); // 10:00 en Bogotá.

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001", publicKeys: ["a.pdf"], at: convertedAt)), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        var row = Assert.Single(writer.Rows);
        Assert.Equal("2026-09-12 10:00", row[7].Text);
        Assert.Equal(string.Empty, row[8].Text);
    }

    // A pedido (2026-10-08): si el comprobante trae su fecha de pago, «Fecha Pago N» es esa fecha
    // —la del soporte, sin hora, porque es lo que escribió quien lo adjuntó— y no el instante en
    // que se subió. Sin ella (comprobantes anteriores al campo) sigue cayendo a la fecha de subida.
    [Fact]
    public async Task PaymentDatesPreferTheProofsPaidOnDateOverTheUploadInstant()
    {
        var writer = new RecordingExportWorkbookWriter();
        var convertedAt = new DateTimeOffset(2026, 9, 12, 15, 0, 0, TimeSpan.Zero); // 10:00 en Bogotá.

        await NewProcessor(
                new StubOrderListRepository(NewRow(
                    "PED-2026-0001",
                    proofs: [(10_000m, null), (5_000m, null)],
                    paidOn: [new DateOnly(2026, 9, 10), null],
                    at: convertedAt)),
                writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        var row = Assert.Single(writer.Rows);
        Assert.Equal("2026-09-10", row[7].Text);
        Assert.Equal("2026-09-12 10:00", row[8].Text);
    }

    [Fact]
    public async Task AnOrderWithoutProofsLeavesEveryPaymentDateCellEmpty()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001")), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        var row = Assert.Single(writer.Rows);
        Assert.Equal(
            [string.Empty, string.Empty, string.Empty, string.Empty, string.Empty],
            Enumerable.Range(7, 5).Select(index => row[index].Text));
    }

    [Fact]
    public async Task ReadsInBatchesOfAThousandUntilAShortBatch()
    {
        var rows = Enumerable.Range(1, ExportJobLimits.BatchSize + 1)
            .Select(number => NewRow($"PED-2026-{number:0000}"))
            .ToArray();
        var repository = new StubOrderListRepository(rows);

        var result = await NewProcessor(repository).ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(2, repository.ExportCalls);
        // Un producto por pedido en esta siembra: filas de archivo y pedidos leídos coinciden.
        Assert.Equal(ExportJobLimits.BatchSize + 1, result.RowCount);
    }

    // E6: los comprobantes se piden una vez por lote, con los pedidos de ese lote.
    [Fact]
    public async Task ReadsThePaymentProofsOncePerBatchWithTheOrdersOfThatBatch()
    {
        var rows = Enumerable.Range(1, ExportJobLimits.BatchSize + 1)
            .Select(number => NewRow($"PED-2026-{number:0000}"))
            .ToArray();
        var repository = new StubOrderListRepository(rows);

        await NewProcessor(repository).ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(2, repository.PaymentProofRequests.Count);
        Assert.Equal(ExportJobLimits.BatchSize, repository.PaymentProofRequests[0].Count);
        // El lote corto trae el de número más bajo: el listado va de mayor a menor.
        Assert.Equal(
            rows.Single(row => row.OrderNumber == "PED-2026-0001").Id,
            Assert.Single(repository.PaymentProofRequests[1]));
    }

    // Keyset (D8): el lote siguiente arranca después del último pedido del anterior.
    [Fact]
    public async Task EachBatchStartsAfterTheLastRowOfThePreviousOne()
    {
        var rows = Enumerable.Range(1, ExportJobLimits.BatchSize + 1)
            .Select(number => NewRow($"PED-2026-{number:0000}"))
            .ToArray();
        var repository = new StubOrderListRepository(rows);

        await NewProcessor(repository).ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(
            new OrderExportCursor?[] { null, new OrderExportCursor(DateOnly.FromDateTime(Now.UtcDateTime), Now, "PED-2026-0002") },
            repository.ExportCursors);
    }

    [Fact]
    public async Task UploadsAsPedidosWithItsOwnFileId()
    {
        var storage = new RecordingExportFileStorage();
        var job = NewJob();

        var result = await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001")), storage: storage)
            .ProcessAsync(job, TestContext.Current.CancellationToken);

        Assert.Equal("pedidos-2026-09-12-1030.xlsx", result.FileName);
        var upload = storage.Upload!;
        Assert.Equal(ExportJobKind.Orders, upload.Kind);
        Assert.NotEqual(Guid.Empty, upload.FileId);
        Assert.NotEqual(job.Id, upload.FileId);
        Assert.Equal(upload.FileId, result.FileId);
    }

    // Spec 2026-09-17, punto 8a: convertido y exportado el 31 de diciembre a las 23:00 en Bogotá, el
    // nombre del archivo no dice 2027.
    [Fact]
    public async Task WritesTheFileNameInTheTenantsLocalTime()
    {
        var newYearsEveInBogota = new DateTimeOffset(2027, 1, 1, 4, 0, 0, TimeSpan.Zero);

        var result = await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", at: newYearsEveInBogota)),
                tenantClock: new FixedTenantClock(newYearsEveInBogota))
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("pedidos-2026-12-31-2300.xlsx", result.FileName);
    }

    [Fact]
    public async Task FiltersWithWhatTheRequestStored()
    {
        var repository = new StubOrderListRepository(NewRow("PED-2026-0001"));
        var job = NewJob(new OrdersExportFilters(
            ClientId, AdvisorId.Value, "open", "fullpaymentreceived", From, To, null, "PED",
            FulfillmentStatus: "notprepared", Invoiced: "true"));

        await NewProcessor(repository).ProcessAsync(job, TestContext.Current.CancellationToken);

        Assert.Equal(
            new RecordedOrderExportSearch(
                ClientId, null, AdvisorId, OrderStatus.Open, OrderPaymentStatus.FullPaymentReceived, From, To, "PED",
                FulfillmentStatus: OrderFulfillmentStatus.NotPrepared, Invoiced: true),
            repository.LastExportSearch);
    }

    // Spec 934: el trabajo guarda el texto y los ids se vuelven a resolver al correr, cruzados con los del CUC.
    [Fact]
    public async Task FiltersByTheStoredClientNameAndCuc()
    {
        var repository = new StubOrderListRepository(NewRow("PED-2026-0001"));
        var customers = new StubQuotationCustomerLookup(DefaultCustomer);
        customers.IdsByCuc.UnionWith([Guid.CreateVersion7(), ClientId]);
        customers.IdsByNameOrBusinessName.UnionWith([ClientId, Guid.CreateVersion7()]);
        var job = NewJob(new OrdersExportFilters(null, null, null, null, null, null, "CUC-001", null, ClientName: "perez"));

        await NewProcessor(repository, customers: customers).ProcessAsync(job, TestContext.Current.CancellationToken);

        Assert.Equal("perez", customers.LastNameOrBusinessNameTerm);
        Assert.Equal([ClientId], repository.LastExportSearch!.ClientIds!);
    }

    [Fact]
    public async Task AJobStoredBeforeTheClientNameRunsWithoutThatFilter()
    {
        var repository = new StubOrderListRepository(NewRow("PED-2026-0001"));
        var job = ExportJob.Enqueue(
            Guid.CreateVersion7(),
            TenantId,
            Guid.CreateVersion7(),
            ExportJobKind.Orders,
            $$"""{"ConvertedFrom":"{{From:yyyy-MM-dd}}","ConvertedTo":"{{To:yyyy-MM-dd}}","ClientCuc":null}""",
            Now);

        var result = await NewProcessor(repository).ProcessAsync(job, TestContext.Current.CancellationToken);

        Assert.Null(repository.LastExportSearch!.ClientIds);
        Assert.Equal(1, result.RowCount);
    }

    // Spec 2026-11-16 §4: el rango corta por la fecha del pedido, que ya es un día del tenant; la zona guardada en el
    // trabajo (o su ausencia, en uno viejo) no lo mueve.
    [Theory]
    [InlineData("Europe/Madrid")]
    [InlineData(null)]
    public async Task FiltersByTheStoredDaysWhateverTheStoredTimeZone(string? timeZone)
    {
        var repository = new StubOrderListRepository(NewRow("PED-2026-0001"));
        var job = NewJob(new OrdersExportFilters(null, null, null, null, From, To, null, null, TimeZone: timeZone));

        await NewProcessor(repository).ProcessAsync(job, TestContext.Current.CancellationToken);

        Assert.Equal(
            ((DateOnly?)From, (DateOnly?)To),
            (repository.LastExportSearch!.OrderDateFrom, repository.LastExportSearch.OrderDateTo));
    }

    [Fact]
    public async Task NoOrdersWhenItRunsIsDefinitive()
    {
        await Assert.ThrowsAsync<ExportJobDefinitiveException>(() =>
            NewProcessor(new StubOrderListRepository()).ProcessAsync(NewJob(), TestContext.Current.CancellationToken));
    }

    // Spec 2026-12-24 (756): el filtro `kind` se retiró; un trabajo encolado antes, con cualquier valor guardado, sale igual.
    [Theory]
    [InlineData("All")]
    [InlineData("Project")]
    [InlineData("Other")]
    public async Task AnOldJobWithAStoredKindStillRuns(string kind)
    {
        var job = ExportJob.Enqueue(
            Guid.CreateVersion7(),
            TenantId,
            Guid.CreateVersion7(),
            ExportJobKind.Orders,
            $$"""{"ConvertedFrom":"{{From:yyyy-MM-dd}}","ConvertedTo":"{{To:yyyy-MM-dd}}","Kind":"{{kind}}"}""",
            Now);

        var result = await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001")))
            .ProcessAsync(job, TestContext.Current.CancellationToken);

        Assert.Equal(1, result.RowCount);
    }

    [Fact]
    public async Task AStoredPaymentStatusThatNoLongerExistsIsDefinitive()
    {
        var job = NewJob(new OrdersExportFilters(null, null, null, "Refunded", From, To, null, null));

        await Assert.ThrowsAsync<ExportJobDefinitiveException>(() =>
            NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001")))
                .ProcessAsync(job, TestContext.Current.CancellationToken));
    }

    // Spec 2026-09-24, D9: la columna nueva va después de Email, para no mover nada de lo que el
    // ERP ya importa. Banco, Cuenta y los comprobantes (2026-09-24) van después de ella.
    [Fact]
    public async Task CodAsesorFollowsEmailAndEveryRowFillsEveryColumn()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001")), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("Email", writer.Columns[18].Header);
        Assert.Equal("Cod. Asesor", writer.Columns[19].Header);
        Assert.Equal(writer.Columns.Count, Assert.Single(writer.Rows).Count);
    }

    // 2026-09-24: Banco y Cuenta salen de la cuenta de facturación congelada en la cotización, la
    // misma para todos los comprobantes del pedido, y se repiten en cada línea.
    [Fact]
    public async Task BancoAndCuentaComeFromTheBillingAccountOnEveryLine()
    {
        var writer = new RecordingExportWorkbookWriter();
        var billingAccount = new QuotationBillingAccount
        {
            CompanyId = CompanyId,
            BankName = "Bancolombia",
            AccountNumber = "123456789",
            Currency = "COP",
        };
        var row = NewRow(
            "PED-2026-0001",
            billingAccount: billingAccount,
            items:
            [
                (ProductId, 2m, 1000m, 0m, 19),
                (OtherProductId, 5m, 500m, 0m, 19),
            ]);

        await NewProcessor(new StubOrderListRepository(row), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(2, writer.Rows.Count);
        foreach (var cells in writer.Rows)
        {
            Assert.Equal("Bancolombia", cells[BancoIndex].Text);
            Assert.Equal("123456789", cells[BancoIndex + 1].Text);
        }
    }

    // 2026-09-24: por comprobante, su monto como número y su enlace público clicable, con la URL
    // misma como texto para que se lea sin abrirla. Mismo orden que "Fecha Pago N".
    [Fact]
    public async Task EachProofWritesItsAmountAndItsPublicLink()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow("PED-2026-0001", proofs: [(60_000m, "payment-proofs/a.pdf"), (40_000m, "payment-proofs/b.png")]);

        await NewProcessor(new StubOrderListRepository(row), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        var cells = Assert.Single(writer.Rows);
        Assert.Equal(60_000m, cells[ProofIndex(1)].Number);
        Assert.Null(cells[ProofIndex(1)].Text);
        var firstUrl = $"{RecordingPaymentProofPublisher.BaseUrl}/payment-proofs/a.pdf";
        Assert.Equal(ExportCell.OfLink(firstUrl, firstUrl), cells[ProofIndex(1) + 1]);
        Assert.Equal(40_000m, cells[ProofIndex(2)].Number);
        var secondUrl = $"{RecordingPaymentProofPublisher.BaseUrl}/payment-proofs/b.png";
        Assert.Equal(ExportCell.OfLink(secondUrl, secondUrl), cells[ProofIndex(2) + 1]);
    }

    // Un comprobante privado (sin copia pública) sí existe: su monto sale igual, y el enlace dice
    // «Sin enlace» para no confundirse con la celda vacía de un comprobante que no hay.
    [Fact]
    public async Task APrivateProofKeepsItsAmountAndSaysSinEnlace()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow("PED-2026-0001", proofs: [(25_000m, null)]);

        await NewProcessor(new StubOrderListRepository(row), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        var cells = Assert.Single(writer.Rows);
        Assert.Equal(25_000m, cells[ProofIndex(1)].Number);
        Assert.Equal(ExportCell.OfText("Sin enlace"), cells[ProofIndex(1) + 1]);
    }

    // Con la opción de enlaces públicos apagada, UrlFor no da URL aunque la clave exista.
    [Fact]
    public async Task APublicProofSaysSinEnlaceWhenPublicLinksAreOff()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow("PED-2026-0001", proofs: [(25_000m, "payment-proofs/a.pdf")]);

        await NewProcessor(
                new StubOrderListRepository(row), writer, publisher: new RecordingPaymentProofPublisher(enabled: false))
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(ExportCell.OfText("Sin enlace"), Assert.Single(writer.Rows)[ProofIndex(1) + 1]);
    }

    [Fact]
    public async Task ProofColumnsBeyondTheProofCountAreEmpty()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow("PED-2026-0001", proofs: [(10_000m, "payment-proofs/a.pdf")]);

        await NewProcessor(new StubOrderListRepository(row), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        var cells = Assert.Single(writer.Rows);
        foreach (var number in Enumerable.Range(2, OrdersExportProcessor.PaymentDateColumns - 1))
        {
            Assert.Equal(ExportCell.OfText(string.Empty), cells[ProofIndex(number)]);
            Assert.Equal(ExportCell.OfText(string.Empty), cells[ProofIndex(number) + 1]);
        }
    }

    // Ajuste 2026-09-26: "Banco y cuenta" junta en una celda lo que "Banco" y "Cuenta" llevan por
    // separado, con un solo espacio en medio, en cada línea del pedido.
    [Fact]
    public async Task BancoYCuentaJoinsTheBankAndTheAccountNumberWithASpace()
    {
        var writer = new RecordingExportWorkbookWriter();
        var billingAccount = new QuotationBillingAccount
        {
            CompanyId = CompanyId,
            BankName = "BANCOLOMBIA",
            AccountNumber = "7542",
            Currency = "COP",
        };
        var row = NewRow(
            "PED-2026-0001",
            billingAccount: billingAccount,
            items:
            [
                (ProductId, 2m, 1000m, 0m, 19),
                (OtherProductId, 5m, 500m, 0m, 19),
            ]);

        await NewProcessor(new StubOrderListRepository(row), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(new ExportColumn("Banco y cuenta", 36), writer.Columns[BancoYCuentaIndex]);
        Assert.Equal(2, writer.Rows.Count);
        foreach (var cells in writer.Rows)
        {
            Assert.Equal(ExportCell.OfText("BANCOLOMBIA 7542"), cells[BancoYCuentaIndex]);
            // "Banco" y "Cuenta" no cambian: otros ERP las leen por separado.
            Assert.Equal("BANCOLOMBIA", cells[BancoIndex].Text);
            Assert.Equal("7542", cells[BancoIndex + 1].Text);
        }
    }

    // Ajuste 2026-09-26: "Total consignado" suma TODOS los comprobantes del pedido, no sólo los cinco
    // que tienen columna propia, como número —el ERP lo suma—, y se repite en cada línea.
    [Fact]
    public async Task TotalConsignadoSumsEveryProofOfTheOrderBeyondTheFiveWithTheirOwnColumn()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow(
            "PED-2026-0001",
            proofs:
            [
                (10_000m, "payment-proofs/a.pdf"),
                (20_000m, null),
                (30_000m, "payment-proofs/c.pdf"),
                (40_000m, null),
                (50_000m, "payment-proofs/e.pdf"),
                (60_000m, null),
            ],
            items:
            [
                (ProductId, 2m, 1000m, 0m, 19),
                (OtherProductId, 5m, 500m, 0m, 19),
            ]);

        await NewProcessor(new StubOrderListRepository(row), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(new ExportColumn("Total consignado", 18), writer.Columns[TotalConsignadoIndex]);
        Assert.Equal(2, writer.Rows.Count);
        foreach (var cells in writer.Rows)
        {
            Assert.Equal(ExportCell.OfNumber(210_000m), cells[TotalConsignadoIndex]);
            // "V. Comprobante 1" sigue siendo sólo el primero.
            Assert.Equal(10_000m, cells[ProofIndex(1)].Number);
        }
    }

    // Ajuste 2026-10-05: "Total facturado" es Quotation.Total —Subtotal + IVA, con el descuento de
    // cada línea ya adentro—, el mismo en cada línea del pedido. Visible por defecto; desde el ajuste
    // 2026-10-06 la sigue "Retencion".
    private const int TotalFacturadoIndex = 38;

    [Fact]
    public async Task TotalFacturadoIsTheOrdersTotalRepeatedOnEveryLine()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow(
            "PED-2026-0001",
            items:
            [
                (ProductId, 2m, 1000m, 10m, 19),
                (OtherProductId, 5m, 500m, 0m, 19),
            ]);

        await NewProcessor(new StubOrderListRepository(row), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        // 2 × 1.000 con 10 % de descuento son 1.800, más 5 × 500: 4.300 con el IVA adentro. Ya neto
        // del descuento de la línea: restarle DiscountAmount lo descontaría dos veces.
        Assert.Equal(4_300m, row.Total);
        Assert.Equal(new ExportColumn("Total facturado", 18), writer.Columns[TotalFacturadoIndex]);
        Assert.Equal(2, writer.Rows.Count);
        Assert.All(writer.Rows, cells => Assert.Equal(ExportCell.OfNumber(4_300m), cells[TotalFacturadoIndex]));
    }

    // Spec impuestos por tipo (P12): una columna por tipo, ocultas por defecto. La celda suma el monto de las
    // retenciones aplicadas de ese tipo y es 0 si ninguna; «Retencion» sigue siendo la suma de todas.
    [Fact]
    public async Task ExportHasAmountPerWithholdingType()
    {
        var writer = new RecordingExportWorkbookWriter();
        var reteIca = new WithholdingRate(
            Guid.Parse("0193b6a2-0000-7000-8000-000000000026"), "ReteICA 0,966 %", "ReteICA", "CO", 0.966m, null, null, null);
        var both = NewRow("PED-2026-0001", withholdings: [TestWithholdings.RetefuenteCo, reteIca]);
        var onlyRetefuente = NewRow("PED-2026-0002", customerWithRetention: true);
        var none = NewRow("PED-2026-0003");
        var retefuente = both.AppliedWithholdings.Single(w => w.Rate.Type == "Retefuente").Amount;
        var ica = both.AppliedWithholdings.Single(w => w.Rate.Type == "ReteICA").Amount;
        Assert.True(retefuente > 0m && ica > 0m);
        var layouts = StoredLayout(
            OrdersExportColumnSetting.Catalog("order_number", "Pedido", visible: true),
            OrdersExportColumnSetting.Catalog("withholding_retefuente", "Retefuente", visible: true),
            OrdersExportColumnSetting.Catalog("withholding_reteica", "ReteICA", visible: true),
            OrdersExportColumnSetting.Catalog("retention_amount", "Retencion", visible: true));

        await NewProcessor(new StubOrderListRepository(both, onlyRetefuente, none), writer, layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(["Pedido", "Retefuente", "ReteICA", "Retencion"], writer.Columns.Take(4).Select(c => c.Header));
        var rows = writer.Rows.ToDictionary(cells => cells[0].Text!);
        Assert.Equal(ExportCell.OfNumber(retefuente), rows["PED-2026-0001"][1]);
        Assert.Equal(ExportCell.OfNumber(ica), rows["PED-2026-0001"][2]);
        Assert.Equal(ExportCell.OfNumber(both.RetentionAmount), rows["PED-2026-0001"][3]);
        Assert.Equal(ExportCell.OfNumber(onlyRetefuente.RetentionAmount), rows["PED-2026-0002"][1]);
        Assert.Equal(ExportCell.OfNumber(0m), rows["PED-2026-0002"][2]);
        Assert.Equal(ExportCell.OfNumber(0m), rows["PED-2026-0003"][1]);
        Assert.Equal(ExportCell.OfNumber(0m), rows["PED-2026-0003"][2]);
    }

    // Spec 2026-11-16 (tarifa de retención): el import de facturación busca el impuesto por su tarifa. Las dos en
    // porcentaje tal cual, sin escala (owner, 2026-11-16: la ReteICA ya no sale por mil). Sin retención aplicada del
    // tipo, 0.
    [Fact]
    public async Task ExportHasRatePerWithholdingType()
    {
        var writer = new RecordingExportWorkbookWriter();
        var bogota = new WithholdingRate(
            Guid.Parse("0193b6a2-0000-7000-8000-000000000027"), "ReteICA Bogotá 11,04 ‰", "ReteICA", "CO", 1.104m, null, null, null);
        // Base mínima en UVT sin valor de UVT congelado: nunca aplica.
        var notApplied = new WithholdingRate(
            Guid.Parse("0193b6a2-0000-7000-8000-000000000028"), "ReteICA con base", "ReteICA", "CO", 0.966m, 100m, "UVT", null);
        var both = NewRow("PED-2026-0001", withholdings: [TestWithholdings.RetefuenteCo, bogota]);
        var none = NewRow("PED-2026-0002");
        var belowBase = NewRow("PED-2026-0003", withholdings: [notApplied]);
        var layouts = StoredLayout(
            OrdersExportColumnSetting.Catalog("order_number", "Pedido", visible: true),
            OrdersExportColumnSetting.Catalog("withholding_retefuente_rate", "Retefuente", visible: true),
            OrdersExportColumnSetting.Catalog("withholding_reteica_rate", "ReteICA", visible: true));

        await NewProcessor(new StubOrderListRepository(both, none, belowBase), writer, layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(["Pedido", "Retefuente", "ReteICA"], writer.Columns.Take(3).Select(c => c.Header));
        var rows = writer.Rows.ToDictionary(cells => cells[0].Text!);
        Assert.Equal(ExportCell.OfNumber(2.5m), rows["PED-2026-0001"][1]);
        Assert.Equal(ExportCell.OfNumber(1.104m), rows["PED-2026-0001"][2]);
        Assert.Equal(ExportCell.OfNumber(0m), rows["PED-2026-0002"][1]);
        Assert.Equal(ExportCell.OfNumber(0m), rows["PED-2026-0002"][2]);
        Assert.Equal(ExportCell.OfNumber(0m), rows["PED-2026-0003"][2]);
    }

    // Límite conocido del spec 2026-11-16: con dos aplicadas del mismo tipo sale la primera por orden del pedido.
    [Fact]
    public async Task RateUsesTheFirstAppliedWithholdingOfTheType()
    {
        var writer = new RecordingExportWorkbookWriter();
        var first = new WithholdingRate(
            Guid.Parse("0193b6a2-0000-7000-8000-000000000029"), "ReteICA Bogotá", "ReteICA", "CO", 1.104m, null, null, null);
        var second = new WithholdingRate(
            Guid.Parse("0193b6a2-0000-7000-8000-000000000030"), "ReteICA Medellín", "ReteICA", "CO", 0.966m, null, null, null);
        var order = NewRow("PED-2026-0001", withholdings: [first, second]);
        Assert.Equal(2, order.AppliedWithholdings.Count());
        var layouts = StoredLayout(
            OrdersExportColumnSetting.Catalog("order_number", "Pedido", visible: true),
            OrdersExportColumnSetting.Catalog("withholding_reteica_rate", "ReteICA", visible: true));

        await NewProcessor(new StubOrderListRepository(order), writer, layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.All(writer.Rows, cells => Assert.Equal(ExportCell.OfNumber(1.104m), cells[1]));
    }

    // Spec 2026-11-18 §4: con tasas por alcance (Retefuente de bienes y de servicios) el monto del tipo es la suma y su base
    // no es el subtotal; la tarifa que sale es la efectiva sobre el subtotal del pedido, para que el ERP que la multiplique
    // por el subtotal llegue al mismo monto. 1.000.000 de bienes al 2,5 % (25.000) y 500.000 de servicios al 4 % (20.000):
    // 45.000 sobre 1.500.000 es 3 %.
    [Fact]
    public async Task RateOfAScopedTypeIsTheEffectiveRateOnTheOrderSubtotal()
    {
        var writer = new RecordingExportWorkbookWriter();
        var goods = new WithholdingRate(
            Guid.Parse("0193b6a2-0000-7000-8000-000000000031"), "Retefuente compras", "Retefuente", "CO", 2.5m, null, null, null)
        { AppliesTo = WithholdingScope.Goods };
        var services = new WithholdingRate(
            Guid.Parse("0193b6a2-0000-7000-8000-000000000032"), "Retefuente servicios", "Retefuente", "CO", 4m, null, null, null)
        { AppliesTo = WithholdingScope.Services };
        var order = NewRow(
            "PED-2026-0001",
            items: [(ProductId, 1m, 1_000_000m, 0m, 0), (OtherProductId, 1m, 500_000m, 0m, 0)],
            kinds: [ProductKind.Physical, ProductKind.Service],
            withholdings: [goods, services]);
        Assert.Equal(45_000m, order.AppliedWithholdings.Sum(withholding => withholding.Amount));
        var layouts = StoredLayout(
            OrdersExportColumnSetting.Catalog("order_number", "Pedido", visible: true),
            OrdersExportColumnSetting.Catalog("withholding_retefuente", "Retefuente", visible: true),
            OrdersExportColumnSetting.Catalog("withholding_retefuente_rate", "Tasa Retefuente", visible: true));

        await NewProcessor(new StubOrderListRepository(order), writer, layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.All(writer.Rows, cells =>
        {
            Assert.Equal(ExportCell.OfNumber(45_000m), cells[1]);
            Assert.Equal(ExportCell.OfNumber(3m), cells[2]);
        });
    }

    // La tarifa es la efectiva, la que dio el monto: si el asesor la editó, sale la editada y no la del catálogo.
    [Fact]
    public async Task RateUsesTheOverriddenPercentage()
    {
        var writer = new RecordingExportWorkbookWriter();
        var order = NewRow("PED-2026-0001", withholdings: [TestWithholdings.RetefuenteCo with { Percentage = 3.5m }]);
        Assert.True(order.AppliedWithholdings.Single().Overridden);
        var layouts = StoredLayout(
            OrdersExportColumnSetting.Catalog("order_number", "Pedido", visible: true),
            OrdersExportColumnSetting.Catalog("withholding_retefuente_rate", "Retefuente", visible: true));

        await NewProcessor(new StubOrderListRepository(order), writer, layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.All(writer.Rows, cells => Assert.Equal(ExportCell.OfNumber(3.5m), cells[1]));
    }

    // Con retención en la fuente el cliente paga NetTotal, pero lo facturado sigue siendo Total: la
    // retención no es un descuento de la factura.
    [Fact]
    public async Task TotalFacturadoIsTheTotalAndNotTheNetTotalWhenTheOrderHasRetention()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow("PED-2026-0001", customerWithRetention: true);
        Assert.True(row.RetentionAmount > 0m);
        Assert.NotEqual(row.Total, row.NetTotal);

        await NewProcessor(new StubOrderListRepository(row), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(ExportCell.OfNumber(row.Total), Assert.Single(writer.Rows)[TotalFacturadoIndex]);
    }

    // Hotfix 2026-10-14, el caso que lo destapó: 100 kits de keratina 7703 a 35.000 con IVA y la
    // escala de 33,33%. El unitario de 23.334,50 se cobra 23.335, y la facturación masiva —que
    // redondea "Valor Unit" × 1,19 a pesos y lo multiplica por la cantidad— llega al mismo "Total
    // facturado" que consigna el cliente. Antes salían 19.608,82 y 2.333.450, y la masiva mandaba
    // 23.334 × 100 = 2.333.400 a Siigo.
    [Fact]
    public async Task TheBulkInvoicingRuleOverValorUnitAddsUpToTotalFacturado()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow("PED-2026-0001", items: [(ProductId, 100m, 35_000m, 33.33m, 19)]);

        await NewProcessor(new StubOrderListRepository(row), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        var cells = Assert.Single(writer.Rows);
        var valorUnit = cells[ValorUnitIndex].Number!.Value;
        var totalFacturado = cells[TotalFacturadoIndex].Number!.Value;
        Assert.Equal(19_609.24m, valorUnit);
        Assert.Equal(2_333_500m, totalFacturado);
        Assert.Equal(totalFacturado, (decimal)Math.Round((double)(valorUnit * 1.19m)) * 100m);
    }

    // Visible por defecto (decisión del owner, 2026-10-05): también la gana un layout guardado que
    // no la nombra, al final, detrás de todo lo que el tenant ya tenía. Desde el ajuste 2026-10-06,
    // penúltima: "Retencion" va detrás.
    [Fact]
    public async Task AStoredLayoutThatDoesNotNameItGetsTotalFacturadoAtTheEnd()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow("PED-2026-0001");
        var layouts = StoredLayout(OrdersExportColumnSetting.Fixed("Tipo Doc", "FV", visible: true));

        await NewProcessor(new StubOrderListRepository(row), writer, layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(new ExportColumn("Total facturado", 18), writer.Columns[^5]);
        Assert.Equal(ExportCell.OfNumber(row.Total), Assert.Single(writer.Rows)[^5]);
    }

    // Ajuste 2026-10-06: "Retencion" es Quotation.RetentionAmount, la misma en cada línea del pedido,
    // detrás de "Total facturado". Con las dos el ERP cuadra lo facturado contra lo que de verdad se
    // cobra: NetTotal = Total − RetentionAmount. Visible por defecto, penúltima del archivo sin
    // layout guardado.
    private const int RetencionIndex = 39;

    [Fact]
    public async Task RetencionIsTheOrdersRetentionRepeatedOnEveryLine()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow(
            "PED-2026-0001",
            items:
            [
                (ProductId, 2m, 1000m, 10m, 19),
                (OtherProductId, 5m, 500m, 0m, 19),
            ],
            customerWithRetention: true);
        Assert.True(row.RetentionAmount > 0m);
        Assert.Equal(row.Total - row.RetentionAmount, row.NetTotal);

        await NewProcessor(new StubOrderListRepository(row), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(new ExportColumn("Retencion", 16), writer.Columns[RetencionIndex]);
        Assert.Equal(RetencionIndex, writer.Columns.Count - 4); // "Valor Flete", "Cliente" y "Documento de identidad" van detrás.
        Assert.Equal(2, writer.Rows.Count);
        Assert.All(writer.Rows, cells =>
        {
            Assert.Equal(ExportCell.OfNumber(row.RetentionAmount), cells[RetencionIndex]);
            Assert.Equal(ExportCell.OfNumber(row.Total), cells[TotalFacturadoIndex]);
        });
    }

    // Sin retención la celda es 0, un número y no vacía: a diferencia de "Total consignado", donde
    // vacío dice "no hay comprobante", acá 0 dice la verdad —no se retiene nada— y el ERP lo resta
    // igual.
    [Fact]
    public async Task RetencionIsZeroWhenTheOrderHasNoRetention()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow("PED-2026-0001");
        Assert.Equal(0m, row.RetentionAmount);

        await NewProcessor(new StubOrderListRepository(row), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(ExportCell.OfNumber(0m), Assert.Single(writer.Rows)[RetencionIndex]);
    }

    // Visible por defecto, como "Total facturado": también la gana un layout guardado que no la
    // nombra, al final, detrás de todo lo que el tenant ya tenía.
    [Fact]
    public async Task AStoredLayoutThatDoesNotNameItGetsRetencionAtTheEnd()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow("PED-2026-0001", customerWithRetention: true);
        var layouts = StoredLayout(OrdersExportColumnSetting.Fixed("Tipo Doc", "FV", visible: true));

        await NewProcessor(new StubOrderListRepository(row), writer, layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(new ExportColumn("Retencion", 16), writer.Columns[^4]);
        Assert.Equal(ExportCell.OfNumber(row.RetentionAmount), Assert.Single(writer.Rows)[^4]);
    }

    // Sin comprobantes la celda queda vacía, igual que "V. Comprobante N" sin comprobante: vacío
    // dice "no hay comprobante", y un 0 diría que hubo una consignación de cero pesos.
    [Fact]
    public async Task TotalConsignadoIsEmptyWhenTheOrderHasNoProofs()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001")), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        var cells = Assert.Single(writer.Rows);
        Assert.Equal(ExportCell.OfText(string.Empty), cells[TotalConsignadoIndex]);
        Assert.Equal(cells[ProofIndex(1)], cells[TotalConsignadoIndex]);
    }

    private const int BancoYCuentaIndex = 34;

    private const int TotalConsignadoIndex = 35;

    private const int TasaIvaIndex = 36;

    // Ajuste 2026-09-26: la tasa de IVA de cada línea como fracción —19 % sale 0,19—, número y no
    // texto, y la de la línea: es la foto que QuotationItem tomó del producto al agregarla.
    [Fact]
    public async Task TasaIvaIsEachLinesTaxRateSnapshotAsAFraction()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow(
            "PED-2026-0001",
            items:
            [
                (ProductId, 2m, 1000m, 0m, 19),
                (OtherProductId, 5m, 500m, 0m, 0),
            ]);

        await NewProcessor(new StubOrderListRepository(row), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(new ExportColumn("Tasa IVA", 12), writer.Columns[TasaIvaIndex]);
        Assert.Equal(2, writer.Rows.Count);
        Assert.Equal(ExportCell.OfNumber(0.19m), writer.Rows[0][TasaIvaIndex]);
        Assert.Equal(ExportCell.OfNumber(0m), writer.Rows[1][TasaIvaIndex]);
    }

    private const int NitEmpresaIndex = 37;

    // Ajuste 2026-09-26: "NIT Empresa" es el NIT de la empresa por la que se factura, la misma que
    // nombra "EMPRESA". Un NIT sólo de dígitos sale como número, igual que una fija numérica.
    [Fact]
    public async Task NitEmpresaIsTheBillingCompanysTaxIdAsANumberWhenItIsOnlyDigits()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", billingAccount: BillingAccountOfCompany())),
                writer,
                companies: CompanyWithTaxId("901851609"))
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(new ExportColumn("NIT Empresa", 18), writer.Columns[NitEmpresaIndex]);
        Assert.Equal(ExportCell.OfNumber(901851609m), Assert.Single(writer.Rows)[NitEmpresaIndex]);
    }

    // Decisión del dueño (D11): el ERP acepta el guion, así que el documento sale sin puntos ni
    // espacios pero con el guion y el dígito de verificación. Se limpia sólo al exportar; la
    // empresa conserva el valor como se escribió. Con guion deja de ser número y sale como texto.
    [Theory]
    [InlineData("901851609-1")]
    [InlineData("901.851.609-1")]
    [InlineData(" 901.851 609 - 1 ")]
    public async Task NitEmpresaDropsDotsAndSpacesAndKeepsTheHyphen(string taxId)
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", billingAccount: BillingAccountOfCompany())),
                writer,
                companies: CompanyWithTaxId(taxId))
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(ExportCell.OfText("901851609-1"), Assert.Single(writer.Rows)[NitEmpresaIndex]);
    }

    // Sin guion el valor sigue siendo sólo dígitos, así que sigue saliendo como número.
    [Fact]
    public async Task NitEmpresaWithoutHyphenStaysANumber()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", billingAccount: BillingAccountOfCompany())),
                writer,
                companies: CompanyWithTaxId("901 851 609"))
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(ExportCell.OfNumber(901851609m), Assert.Single(writer.Rows)[NitEmpresaIndex]);
    }

    // Un documento de otro tipo (NIF, RUT...) con letras y guion también conserva el guion.
    [Fact]
    public async Task NitEmpresaKeepsTheHyphenOfAForeignDocument()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", billingAccount: BillingAccountOfCompany())),
                writer,
                companies: CompanyWithTaxId("B-12345678"))
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(ExportCell.OfText("B-12345678"), Assert.Single(writer.Rows)[NitEmpresaIndex]);
    }

    // Sin cuenta de facturación, o con una empresa que no resuelve, vacía — como "EMPRESA".
    [Fact]
    public async Task NitEmpresaIsEmptyWithoutABillingCompany()
    {
        var writer = new RecordingExportWorkbookWriter();
        var rows = new[]
        {
            NewRow("PED-2026-0001"),
            NewRow("PED-2026-0002", billingAccount: BillingAccountOfCompany()),
        };

        await NewProcessor(
                new StubOrderListRepository(rows),
                writer,
                companies: new StubQuotationCompanyLookup(new Dictionary<Guid, QuotationCompanyRef>()))
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(2, writer.Rows.Count);
        Assert.All(writer.Rows, cells => Assert.Equal(ExportCell.OfText(string.Empty), cells[NitEmpresaIndex]));
    }

    // Ajuste 2026-10-03: "Forma de pago N" lleva el banco con la cuenta sólo si el pedido tiene el
    // comprobante N. "bank_account" es del pedido, así que repetida bajo "Forma de pago 1" y
    // "Forma de pago 2" llenaba las dos aunque hubiera un solo comprobante. Las dos de primeras,
    // para leerlas en las celdas 0 y 1.
    private static InMemoryOrdersExportLayoutRepository PaymentMethodsVisibleFirst() =>
        StoredLayout(
            OrdersExportColumnSetting.Catalog("payment_method_1", "Forma de pago 1", visible: true),
            OrdersExportColumnSetting.Catalog("payment_method_2", "Forma de pago 2", visible: true));

    private static readonly QuotationBillingAccount Bancolombia7542 = new()
    {
        CompanyId = CompanyId,
        BankName = "BANCOLOMBIA",
        AccountNumber = "7542",
        Currency = "COP",
    };

    [Fact]
    public async Task FormaDePagoTwoIsEmptyWhenTheOrderHasASingleProof()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow(
            "PED-2026-0001",
            billingAccount: Bancolombia7542,
            proofs: [(10_000m, "payment-proofs/a.pdf")],
            items:
            [
                (ProductId, 2m, 1000m, 0m, 19),
                (OtherProductId, 5m, 500m, 0m, 19),
            ]);

        await NewProcessor(new StubOrderListRepository(row), writer, layouts: PaymentMethodsVisibleFirst())
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(
            new ExportColumn[] { new("Forma de pago 1", 36), new("Forma de pago 2", 36) },
            writer.Columns.Take(2));
        Assert.Equal(2, writer.Rows.Count);
        foreach (var cells in writer.Rows)
        {
            Assert.Equal(ExportCell.OfText("BANCOLOMBIA 7542"), cells[0]);
            Assert.Equal(ExportCell.OfText(string.Empty), cells[1]);
        }
    }

    [Fact]
    public async Task FormaDePagoIsEmptyEverywhereWhenTheOrderHasNoProofs()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", billingAccount: Bancolombia7542)),
                writer,
                layouts: PaymentMethodsVisibleFirst())
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        var cells = Assert.Single(writer.Rows);
        Assert.Equal(ExportCell.OfText(string.Empty), cells[0]);
        Assert.Equal(ExportCell.OfText(string.Empty), cells[1]);
    }

    [Fact]
    public async Task FormaDePagoFillsOnePerProofWhenTheOrderHasTwo()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow(
            "PED-2026-0001",
            billingAccount: Bancolombia7542,
            proofs: [(10_000m, "payment-proofs/a.pdf"), (20_000m, null)]);

        await NewProcessor(new StubOrderListRepository(row), writer, layouts: PaymentMethodsVisibleFirst())
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        var cells = Assert.Single(writer.Rows);
        Assert.Equal(ExportCell.OfText("BANCOLOMBIA 7542"), cells[0]);
        Assert.Equal(ExportCell.OfText("BANCOLOMBIA 7542"), cells[1]);
    }

    // Ocultas por defecto: el Excel de un tenant que no las prende no cambia.
    [Fact]
    public async Task WithoutALayoutThatShowsThemFormaDePagoColumnsAreNotWritten()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", proofs: [(10_000m, "payment-proofs/a.pdf")])),
                writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.DoesNotContain(writer.Columns, column => column.Header.StartsWith("Forma de pago", StringComparison.Ordinal));
        Assert.Equal(writer.Columns.Count, Assert.Single(writer.Rows).Count);
    }

    private static QuotationBillingAccount BillingAccountOfCompany() => new()
    {
        CompanyId = CompanyId,
        BankName = "Bancolombia",
        AccountNumber = "123",
        Currency = "COP",
    };

    private static StubQuotationCompanyLookup CompanyWithTaxId(string taxId) =>
        new(new Dictionary<Guid, QuotationCompanyRef>
        {
            [CompanyId] = new(CompanyId, "Raíces Orgánicas", taxId, DocumentType: "NIT", Country: "CO", IsActive: true, Address: null, Phone: null, BankAccounts: []),
        });

    // Banco va justo después de "Cod. Asesor"; Cuenta, después de Banco.
    private const int BancoIndex = 20;

    // "V. Comprobante N" (desde 1); su "URL Comprobante N" es la columna siguiente.
    private static int ProofIndex(int number) => BancoIndex + 2 + ((number - 1) * 2);

    // D9: celda numérica, repetida en cada línea del pedido como el resto de sus campos.
    [Fact]
    public async Task CodAsesorCarriesTheAdvisorsCodeOnEveryLine()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow(
            "PED-2026-0001",
            items:
            [
                (ProductId, 2m, 1000m, 0m, 19),
                (OtherProductId, 5m, 500m, 0m, 19),
            ]);

        await NewProcessor(
                new StubOrderListRepository(row),
                writer,
                advisors: new StubQuotationAdvisorLookup("asesora@qcode.co", "Asesora Uno", advisorCode: 12))
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(2, writer.Rows.Count);
        foreach (var cells in writer.Rows)
        {
            Assert.Equal(12m, cells[19].Number);
            Assert.Null(cells[19].Text);
        }
    }

    // D9: vacía si la membresía asesora no tiene código.
    [Fact]
    public async Task CodAsesorIsEmptyWhenTheAdvisorHasNoCode()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001")),
                writer,
                advisors: new StubQuotationAdvisorLookup("asesora@qcode.co", "Asesora Uno", advisorCode: null))
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        var cell = Assert.Single(writer.Rows)[19];
        Assert.Equal(string.Empty, cell.Text);
        Assert.Null(cell.Number);
    }

    // Review Focus 5: una asesora que el lookup no devuelve (otro tenant, fila borrada) deja la
    // celda vacía, sin romper el lote ni correr las columnas.
    [Fact]
    public async Task CodAsesorIsEmptyWhenTheAdvisorDoesNotResolve()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001")),
                writer,
                advisors: new StubQuotationAdvisorLookup(resolves: false))
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        var row = Assert.Single(writer.Rows);
        Assert.Equal(writer.Columns.Count, row.Count);
        Assert.Equal(string.Empty, row[19].Text);
        Assert.Null(row[19].Number);
    }

    // D9: una consulta por lote, con las asesoras distintas del lote — no una por pedido ni por
    // línea.
    [Fact]
    public async Task ResolvesTheAdvisorsOncePerBatchWithTheDistinctIds()
    {
        var rows = Enumerable.Range(1, ExportJobLimits.BatchSize + 1)
            .Select(number => NewRow($"PED-2026-{number:0000}"))
            .ToArray();
        var advisors = new StubQuotationAdvisorLookup("asesora@qcode.co", "Asesora Uno", advisorCode: 12);

        await NewProcessor(new StubOrderListRepository(rows), advisors: advisors)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(2, advisors.FindCalls);
        Assert.All(advisors.Requests, request => Assert.Equal([AdvisorId.Value], request));
    }

    // Spec 2026-09-24 (homologación de columnas): sin fila guardada, el archivo es el de siempre,
    // y WritesTheErpColumnsInOrder lo sigue fijando encabezado por encabezado. Acá queda dicho
    // explícito, y que el layout se preguntó igual.
    [Fact]
    public async Task WithoutAStoredLayoutTheFileIsTheCatalogAsToday()
    {
        var writer = new RecordingExportWorkbookWriter();
        var layouts = new InMemoryOrdersExportLayoutRepository();

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001")), writer, layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(OrdersExportProcessor.Columns, writer.Columns);
        Assert.Equal(1, layouts.FindCalls);
    }

    // D2 y D8: encabezados del tenant, su orden, sin las ocultas y con el resto del catálogo
    // detrás. Los anchos son los del catálogo, no importa el nombre.
    [Fact]
    public async Task AStoredLayoutRenamesReordersAndHidesColumns()
    {
        var writer = new RecordingExportWorkbookWriter();
        var layouts = StoredLayout(
            OrdersExportColumnSetting.Catalog("email", "Correo", visible: true),
            OrdersExportColumnSetting.Catalog("order_number", "Pedido", visible: true),
            OrdersExportColumnSetting.Catalog("company", "EMPRESA", visible: false));

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001")), writer, layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(42, writer.Columns.Count);
        Assert.Equal(new ExportColumn("Correo", 30), writer.Columns[0]);
        Assert.Equal(new ExportColumn("Pedido", 18), writer.Columns[1]);
        Assert.Equal(new ExportColumn("Cod. Producto", 18), writer.Columns[2]);
        Assert.Equal("Retencion", writer.Columns[^4].Header);
        Assert.DoesNotContain(writer.Columns, column => column.Header == "EMPRESA");
        var cells = Assert.Single(writer.Rows);
        Assert.Equal(writer.Columns.Count, cells.Count);
        Assert.Equal("cliente@ejemplo.co", cells[0].Text);
        Assert.Equal("PED-2026-0001", cells[1].Text);
        Assert.Equal("TOR-001", cells[2].Text);
        Assert.Equal(2m, cells[3].Number);
    }

    // D4 y Review Focus 3: la fija repite su texto en cada línea del pedido, también la vacía —una
    // celda vacía, no espacios—; ancho 18, en su posición.
    [Fact]
    public async Task FixedColumnsWriteTheirTextOnEveryRowIncludingAnEmptyOne()
    {
        var writer = new RecordingExportWorkbookWriter();
        var layouts = StoredLayout(
            OrdersExportColumnSetting.Fixed("Tipo Doc", "FV", visible: true),
            OrdersExportColumnSetting.Catalog("company", "EMPRESA", visible: true),
            OrdersExportColumnSetting.Fixed("Bodega", "   ", visible: true));
        var row = NewRow(
            "PED-2026-0001",
            items:
            [
                (ProductId, 2m, 1000m, 0m, 19),
                (OtherProductId, 5m, 500m, 0m, 19),
            ]);

        await NewProcessor(new StubOrderListRepository(row), writer, layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(45, writer.Columns.Count);
        Assert.Equal(new ExportColumn("Tipo Doc", OrdersExportLayoutProjection.FixedColumnWidth), writer.Columns[0]);
        Assert.Equal(new ExportColumn("EMPRESA", 30), writer.Columns[1]);
        Assert.Equal(new ExportColumn("Bodega", 18), writer.Columns[2]);
        Assert.Equal(2, writer.Rows.Count);
        foreach (var cells in writer.Rows)
        {
            Assert.Equal(writer.Columns.Count, cells.Count);
            Assert.Equal(ExportCell.OfText("FV"), cells[0]);
            Assert.Equal(ExportCell.OfText(string.Empty), cells[2]);
        }

        // Cantidad queda en la 5.ª: Tipo Doc, EMPRESA, Bodega, Cod. Producto, Cantidad.
        Assert.Equal(2m, writer.Rows[0][4].Number);
        Assert.Equal(5m, writer.Rows[1][4].Number);
    }

    // Una fija oculta no viaja: ni columna ni celda. Hay 43 columnas, como sin layout.
    [Fact]
    public async Task AHiddenFixedColumnIsNotWritten()
    {
        var writer = new RecordingExportWorkbookWriter();
        var layouts = StoredLayout(OrdersExportColumnSetting.Fixed("Tipo Doc", "FV", visible: false));

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001")), writer, layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(OrdersExportProcessor.Columns, writer.Columns);
        Assert.DoesNotContain(Assert.Single(writer.Rows), cell => cell.Text == "FV");
    }

    // Una fila con dos fijas seguidas y una columna del catálogo entre otras dos fijas: el orden
    // de las fijas es el del layout, no el de las llaves.
    [Fact]
    public async Task FixedColumnsComeOutInTheLayoutsOrderAmongTheCatalogOnes()
    {
        var writer = new RecordingExportWorkbookWriter();
        var layouts = StoredLayout(
            OrdersExportColumnSetting.Catalog("order_number", "Pedido", visible: true),
            OrdersExportColumnSetting.Fixed("A", "a", visible: true),
            OrdersExportColumnSetting.Fixed("B", "b", visible: true),
            OrdersExportColumnSetting.Catalog("email", "Email", visible: true),
            OrdersExportColumnSetting.Fixed("C", "c", visible: true));

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001")), writer, layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(["Pedido", "A", "B", "Email", "C", "EMPRESA"], writer.Columns.Take(6).Select(column => column.Header));
        var cells = Assert.Single(writer.Rows);
        Assert.Equal(["PED-2026-0001", "a", "b", "cliente@ejemplo.co", "c", string.Empty], cells.Take(6).Select(cell => cell.Text));
    }

    // Ajuste 2026-09-25: una llave repetida escribe la misma celda bajo cada uno de sus encabezados
    // — el ERP del tenant lee la fecha del pedido en FECHA, Bloq/act y Vencimiento.
    [Fact]
    public async Task ARepeatedKeyWritesTheSameCellUnderEachOfItsHeaders()
    {
        var writer = new RecordingExportWorkbookWriter();
        var layouts = StoredLayout(
            OrdersExportColumnSetting.Catalog("order_date", "FECHA", visible: true),
            OrdersExportColumnSetting.Catalog("order_number", "Pedido", visible: true),
            OrdersExportColumnSetting.Catalog("order_date", "Bloq/act", visible: true),
            OrdersExportColumnSetting.Catalog("order_date", "Vencimiento", visible: true));

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001")), writer, layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(
            new ExportColumn[] { new("FECHA", 14), new("Pedido", 18), new("Bloq/act", 14), new("Vencimiento", 14) },
            writer.Columns.Take(4));
        Assert.DoesNotContain(writer.Columns, column => column.Header == "Fecha Pedido");
        var cells = Assert.Single(writer.Rows);
        Assert.Equal(writer.Columns.Count, cells.Count);
        Assert.Equal(["2026-09-12", "PED-2026-0001", "2026-09-12", "2026-09-12"], cells.Take(4).Select(cell => cell.Text));
    }

    // Spec 2026-11-16 §5: la celda de fecha es la fecha del pedido, no el día en que se creó.
    [Fact]
    public async Task TheExportDateColumnIsTheOrderDate()
    {
        var writer = new RecordingExportWorkbookWriter();
        var layouts = StoredLayout(OrdersExportColumnSetting.Catalog("order_date", "FECHA", visible: true));

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", orderDate: new DateOnly(2026, 8, 31))), writer,
                layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("2026-08-31", Assert.Single(writer.Rows)[0].Text);
    }

    // El layout se resuelve una vez por job: no por lote ni por fila.
    [Fact]
    public async Task TheLayoutIsReadOnceForTheWholeJob()
    {
        var rows = Enumerable.Range(1, ExportJobLimits.BatchSize + 1)
            .Select(number => NewRow($"PED-2026-{number:0000}"))
            .ToArray();
        var layouts = StoredLayout(OrdersExportColumnSetting.Catalog("email", "Correo", visible: true));

        await NewProcessor(new StubOrderListRepository(rows), layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(1, layouts.FindCalls);
    }

    // Owner, 2026-09-26: la línea de un pedido lleva el código que tenía el producto cuando la
    // cotización salió del borrador. Que el catálogo lo cambie después no cambia lo que va al ERP.
    [Fact]
    public async Task CodProductoIsTheSnapshotEvenIfTheCatalogChanged()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow("PED-2026-0001");
        row.CaptureProductSnapshots(new Dictionary<Guid, QuotationProductSnapshot>
        {
            [ProductId] = new("TOR-VIEJO", "Tornillo viejo"),
        });

        await NewProcessor(new StubOrderListRepository(row), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(ExportCell.OfText("TOR-VIEJO"), Assert.Single(writer.Rows)[1]);
    }

    // Una línea sin snapshot —enviada antes de que existiera— se sigue leyendo en vivo.
    [Fact]
    public async Task CodProductoFallsBackToTheCatalogWithoutASnapshot()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(new StubOrderListRepository(NewRow("PED-2026-0001")), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(ExportCell.OfText("TOR-001"), Assert.Single(writer.Rows)[1]);
    }

    // Si todas las líneas del lote ya están congeladas, el catálogo no tiene nada que aportar.
    [Fact]
    public async Task ALotOfFrozenLinesDoesNotReadTheCatalog()
    {
        var row = NewRow("PED-2026-0001");
        row.CaptureProductSnapshots(new Dictionary<Guid, QuotationProductSnapshot>
        {
            [ProductId] = new("TOR-VIEJO", "Tornillo viejo"),
        });
        var products = new StubQuotationProductLookup(new Dictionary<Guid, QuotationVariantRef>
        {
            [ProductId] = DefaultProduct,
        });

        await NewProcessor(new StubOrderListRepository(row), products: products)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(0, products.FindManyCalls);
    }

    private static readonly Guid VariantMId = Guid.CreateVersion7();

    // La variante M del producto de DefaultProduct, tal como el catálogo la tenía cuando se vendió, y la
    // misma después de que alguien le cambiara el código y el nombre.
    private static readonly QuotationProductSnapshot VariantMPhoto = new("TOR-001-M", "Tornillo hexagonal – M");

    private static readonly QuotationVariantRef VariantMToday = new(
        VariantMId, ProductId, "Tornillo renombrado – M", "TOR-001-CAMBIADO", ImageUrl: null, Scales: []);

    private static Order NewVariantMRow()
    {
        var row = NewRow(
            "PED-2026-0001",
            items: [(VariantMId, 2m, 1000m, 0m, 19)],
            ownerProductId: ProductId);
        row.CaptureProductSnapshots(new Dictionary<Guid, QuotationProductSnapshot> { [VariantMId] = VariantMPhoto });
        return row;
    }

    // Spec 2026-10-20 variantes §7: «Cod. Producto» es el `Code` de la variante que vendió la línea, y sale
    // de la foto que la línea guardó. Ni el `Code` de hoy de la variante (`TOR-001-CAMBIADO`) ni el del
    // producto (`TOR-001`) entran en la celda, y con la línea congelada el catálogo ni se consulta.
    [Fact]
    public async Task OrdersExportProductCodeIsVariantCode()
    {
        var writer = new RecordingExportWorkbookWriter();
        var products = new StubQuotationProductLookup(new Dictionary<Guid, QuotationVariantRef>
        {
            [ProductId] = DefaultProduct,
            [VariantMId] = VariantMToday,
        });

        await NewProcessor(new StubOrderListRepository(NewVariantMRow()), writer, products: products)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("Cod. Producto", writer.Columns[1].Header);
        Assert.Equal(ExportCell.OfText("TOR-001-M"), Assert.Single(writer.Rows)[1]);
        Assert.Equal(0, products.FindManyCalls);
    }

    // Una línea sin foto cae al catálogo, pero por el id de la variante: el `Code` que sale es el de la
    // variante, no el del producto dueño.
    [Fact]
    public async Task OrdersExportProductCodeWithoutASnapshotReadsTheVariantNotTheProduct()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow("PED-2026-0001", items: [(VariantMId, 2m, 1000m, 0m, 19)], ownerProductId: ProductId);
        var products = new StubQuotationProductLookup(new Dictionary<Guid, QuotationVariantRef>
        {
            [ProductId] = DefaultProduct,
            [VariantMId] = VariantMToday,
        });

        await NewProcessor(new StubOrderListRepository(row), writer, products: products)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(ExportCell.OfText("TOR-001-CAMBIADO"), Assert.Single(writer.Rows)[1]);
    }

    // «Variante» lleva el nombre visible de la foto de la línea. En una variante por defecto (sin opciones) el
    // nombre visible es el del producto: la línea no la distingue sin consultar Catalog, así que se repite.
    [Fact]
    public async Task OrdersExportVariantColumnCarriesTheVisibleNameFromTheLinePhoto()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow(
            "PED-2026-0001",
            items: [(VariantMId, 2m, 1000m, 0m, 19), (ProductId, 1m, 1000m, 0m, 19)],
            ownerProductId: ProductId);
        row.CaptureProductSnapshots(new Dictionary<Guid, QuotationProductSnapshot>
        {
            [VariantMId] = VariantMPhoto,
            [ProductId] = new("TOR-001", "Tornillo hexagonal"),
        });
        var layouts = StoredLayout(OrdersExportColumnSetting.Catalog("variant", "Variante", visible: true));
        var products = new StubQuotationProductLookup(new Dictionary<Guid, QuotationVariantRef>
        {
            [VariantMId] = VariantMToday,
        });

        await NewProcessor(new StubOrderListRepository(row), writer, products: products, layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("Variante", writer.Columns[0].Header);
        Assert.Equal(
            [ExportCell.OfText("Tornillo hexagonal – M"), ExportCell.OfText("Tornillo hexagonal")],
            writer.Rows.Select(cells => cells[0]));
    }

    // Una línea sin foto muestra el nombre visible de hoy de su variante, igual que con el código.
    [Fact]
    public async Task OrdersExportVariantColumnWithoutASnapshotReadsTheVariantName()
    {
        var writer = new RecordingExportWorkbookWriter();
        var row = NewRow("PED-2026-0001", items: [(VariantMId, 2m, 1000m, 0m, 19)], ownerProductId: ProductId);
        var layouts = StoredLayout(OrdersExportColumnSetting.Catalog("variant", "Variante", visible: true));
        var products = new StubQuotationProductLookup(new Dictionary<Guid, QuotationVariantRef>
        {
            [VariantMId] = VariantMToday,
        });

        await NewProcessor(new StubOrderListRepository(row), writer, products: products, layouts: layouts)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(ExportCell.OfText("Tornillo renombrado – M"), Assert.Single(writer.Rows)[0]);
    }

    // Oculta por defecto: sin layout guardado el archivo no gana una columna, y las 43 de siempre siguen
    // en su sitio (WritesTheErpColumnsInOrder fija la lista entera).
    [Fact]
    public async Task OrdersExportVariantColumnIsNotInTheFileWithoutAStoredLayout()
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(new StubOrderListRepository(NewVariantMRow()), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.DoesNotContain(writer.Columns, column => column.Header == "Variante");
        Assert.Equal(43, writer.Columns.Count);
    }

    // Spec 2026-10-15 §6.4: un pedido sin cotización exporta igual, con todo leído del pedido:
    // su dirección de envío, sus observaciones, su cuenta de cobro, su número y su total.
    [Fact]
    public async Task ExportsAnOrderWithoutQuotationReadingEverythingFromTheOrder()
    {
        var writer = new RecordingExportWorkbookWriter();
        var parties = new QuotationParties(
            Billing: null,
            Shipping: new QuotationPartyDetails
            {
                Name = "Bodega",
                Phone = "3005550000",
                Email = "bodega@ejemplo.co",
                Address = "Cl 1",
                DepartmentId = Guid.CreateVersion7(),
                CityId = CityId,
            },
            BillingVatSurplus: false);
        var row = NewRow(
            "PED-2026-0007",
            parties: parties,
            billingAccount: new QuotationBillingAccount
            {
                CompanyId = CompanyId,
                BankName = "Bancolombia",
                AccountNumber = "7542",
                Currency = "COP",
            },
            orderNotes: "Entregar en portería");
        Assert.Equal((OrderSource.Manual, (QuotationId?)null), (row.Source, row.QuotationId));

        await NewProcessor(new StubOrderListRepository(row), writer)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        var cells = Assert.Single(writer.Rows);
        Assert.Equal("PED-2026-0007", cells[14].Text);
        Assert.Equal("Cl 1", cells[15].Text);
        Assert.Equal("Entregar en portería", cells[16].Text);
        Assert.Equal(ExportCell.OfText("Bancolombia 7542"), cells[BancoYCuentaIndex]);
        Assert.Equal(ExportCell.OfNumber(row.Total), cells[TotalFacturadoIndex]);
    }

    // Spec 2026-11-25 indicativo: las cuatro columnas de teléfono del catálogo y, al final, una fija que
    // parece un teléfono, para ver que el interruptor no la toca.
    private static InMemoryOrdersExportLayoutRepository PhoneColumnsLayout(bool includePhoneDialCode)
    {
        var layouts = new InMemoryOrdersExportLayoutRepository();
        var layout = OrdersExportLayout.CreateDefault(TenantId, Now);
        Assert.True(layout.Replace(
            [
                OrdersExportColumnSetting.Catalog("phone", "Telefono", visible: true),
                OrdersExportColumnSetting.Catalog("customer_phone", "Telefono cliente", visible: true),
                OrdersExportColumnSetting.Catalog("billing_phone", "Telefono facturación", visible: true),
                OrdersExportColumnSetting.Catalog("shipping_phone", "Telefono envío", visible: true),
                OrdersExportColumnSetting.Fixed("Linea ERP", "+573001234567", visible: true),
            ],
            layout.SheetName,
            includePhoneDialCode,
            Now));
        layouts.Add(layout);
        return layouts;
    }

    private static Order NewPhoneRow(string billingPhone, string shippingPhone) =>
        NewRow(
            "PED-2026-0001",
            parties: new QuotationParties(
                Billing: CompleteBillingParty("Facturas SL") with { Phone = billingPhone },
                Shipping: CompleteShippingParty("Bodega Norte", CityId) with { Phone = shippingPhone },
                BillingVatSurplus: false));

    private static StubQuotationPhoneNumbers SplittablePhones() =>
        new(new Dictionary<string, string>
        {
            ["+573001234567"] = "3001234567",
            ["+34612345678"] = "612345678",
            ["+573009998877"] = "3009998877",
        });

    private static StubQuotationCustomerLookup CustomerWithPhone(string phone) =>
        new(DefaultCustomer with { Phone = phone });

    private static async Task<IReadOnlyList<ExportCell>> ExportPhoneRowAsync(
        Order row,
        InMemoryOrdersExportLayoutRepository layouts,
        StubQuotationPhoneNumbers phones,
        string customerPhone = "+573009998877")
    {
        var writer = new RecordingExportWorkbookWriter();

        await NewProcessor(
                new StubOrderListRepository(row),
                writer,
                customers: CustomerWithPhone(customerPhone),
                layouts: layouts,
                phoneNumbers: phones)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        return Assert.Single(writer.Rows).Take(5).ToArray();
    }

    [Fact]
    public async Task WithTheDialCodeSwitchOnThePhonesAreWrittenAsStored()
    {
        var phones = SplittablePhones();

        var cells = await ExportPhoneRowAsync(
            NewPhoneRow("+34612345678", "+573001234567"), PhoneColumnsLayout(includePhoneDialCode: true), phones);

        Assert.Equal(
            [
                ExportCell.OfText("+573001234567"),
                ExportCell.OfText("+573009998877"),
                ExportCell.OfText("+34612345678"),
                ExportCell.OfText("+573001234567"),
                ExportCell.OfText("+573001234567"),
            ],
            cells);
        Assert.Empty(phones.Calls);
    }

    // Sin layout guardado el interruptor está encendido: el archivo de siempre.
    [Fact]
    public async Task WithoutAStoredLayoutThePhoneKeepsItsDialCode()
    {
        var writer = new RecordingExportWorkbookWriter();
        var phones = SplittablePhones();

        await NewProcessor(
                new StubOrderListRepository(NewRow("PED-2026-0001", parties: QuotationParties.Empty)),
                writer,
                customers: CustomerWithPhone("+573009998877"),
                phoneNumbers: phones)
            .ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(ExportCell.OfText("+573009998877"), Assert.Single(writer.Rows)[17]);
        Assert.Empty(phones.Calls);
    }

    // Cada columna parte su propio valor; la fija sale como la escribió el tenant.
    [Fact]
    public async Task WithTheDialCodeSwitchOffTheFourPhoneColumnsCarryTheNationalNumber()
    {
        var cells = await ExportPhoneRowAsync(
            NewPhoneRow("+34612345678", "+573001234567"),
            PhoneColumnsLayout(includePhoneDialCode: false),
            SplittablePhones());

        Assert.Equal(
            [
                ExportCell.OfText("3001234567"),
                ExportCell.OfText("3009998877"),
                ExportCell.OfText("612345678"),
                ExportCell.OfText("3001234567"),
                ExportCell.OfText("+573001234567"),
            ],
            cells);
    }

    // Sin parte de envío, «Telefono» y el de envío caen al cliente, y se parten igual.
    [Fact]
    public async Task WithTheDialCodeSwitchOffTheCustomerFallbackAlsoLosesItsDialCode()
    {
        var cells = await ExportPhoneRowAsync(
            NewRow("PED-2026-0001", parties: QuotationParties.Empty),
            PhoneColumnsLayout(includePhoneDialCode: false),
            SplittablePhones());

        Assert.Equal(
            [
                ExportCell.OfText("3009998877"),
                ExportCell.OfText("3009998877"),
                ExportCell.OfText("3009998877"),
                ExportCell.OfText("3009998877"),
                ExportCell.OfText("+573001234567"),
            ],
            cells);
    }

    // Sin «+» no se parte —aunque empiece por el código del país—, así que ni se pregunta.
    [Fact]
    public async Task WithTheDialCodeSwitchOffAPhoneWithoutPlusIsWrittenAsStored()
    {
        var phones = new StubQuotationPhoneNumbers(
            new Dictionary<string, string> { ["573001234567"] = "3001234567" });

        var cells = await ExportPhoneRowAsync(
            NewPhoneRow("573001234567", "601 555 0000"),
            PhoneColumnsLayout(includePhoneDialCode: false),
            phones,
            customerPhone: "3001234567");

        Assert.Equal(
            [
                ExportCell.OfText("601 555 0000"),
                ExportCell.OfText("3001234567"),
                ExportCell.OfText("573001234567"),
                ExportCell.OfText("601 555 0000"),
                ExportCell.OfText("+573001234567"),
            ],
            cells);
        Assert.Empty(phones.Calls);
    }

    [Fact]
    public async Task WithTheDialCodeSwitchOffAPhoneThatCannotBeSplitIsWrittenAsStored()
    {
        var phones = new StubQuotationPhoneNumbers();

        var cells = await ExportPhoneRowAsync(
            NewPhoneRow("+99912", "+57573001234567"),
            PhoneColumnsLayout(includePhoneDialCode: false),
            phones,
            customerPhone: "+1");

        Assert.Equal(
            [
                ExportCell.OfText("+57573001234567"),
                ExportCell.OfText("+1"),
                ExportCell.OfText("+99912"),
                ExportCell.OfText("+57573001234567"),
                ExportCell.OfText("+573001234567"),
            ],
            cells);
        Assert.Contains("+99912", phones.Calls);
    }

    private static ExportJob NewJob(OrdersExportFilters? filters = null) =>
        ExportJob.Enqueue(
            Guid.CreateVersion7(),
            TenantId,
            Guid.CreateVersion7(),
            ExportJobKind.Orders,
            ExportJobFilters.Serialize(filters ?? new OrdersExportFilters(null, null, null, null, From, To, null, null)),
            Now);

    private static readonly (Guid ProductId, decimal Quantity, decimal UnitPrice, decimal DiscountPercentage, int TaxPercentage)[]
        DefaultItems = [(ProductId, 2m, 1000m, 0m, 19)];

    private static readonly QuotationBillingAccount DefaultBillingAccount = new()
    {
        CompanyId = Guid.CreateVersion7(),
        BankName = "Bancolombia",
        AccountNumber = "7542",
        Currency = "COP",
        Country = "CO",
    };

    // Un pedido manual (spec 2026-10-15 §6.4): todo lo que el Excel lee vive en el pedido, así que
    // las pruebas ya no arman una cotización al lado. La cuenta de cobro es obligatoria en el pedido.
    private static Order ShopifyOrder(QuotationParties parties, string? buyerNotes = null) =>
        Order.CreateExternal(
            OrderId.New(), TenantId, "PED-2026-0001",
            new OrderHeader(ClientId, AdvisorId, "COP", null, IsRetail: false, null, false, TestWithholdings.Customer(false)),
            parties, DefaultBillingAccount,
            [.. DefaultItems.Select(item => new OrderLineInput(
                item.ProductId, item.ProductId, item.Quantity, item.UnitPrice, item.DiscountPercentage, item.TaxPercentage))],
            OrderPaymentStatus.PaymentPending, "Shopify #1001", AdvisorId, [], Now,
            orderDate: DateOnly.FromDateTime(Now.UtcDateTime), OrderSource.Shopify, "#1001",
            ShippingDetails.None, null, null, OrderLineCosts.None, buyerNotes: buyerNotes);

    private static Order NewRow(
        string orderNumber,
        string? paymentMethod = null,
        IReadOnlyList<string?>? publicKeys = null,
        DateTimeOffset? at = null,
        QuotationParties? parties = null,
        QuotationBillingAccount? billingAccount = null,
        IReadOnlyList<(Guid ProductId, decimal Quantity, decimal UnitPrice, decimal DiscountPercentage, int TaxPercentage)>? items = null,
        IReadOnlyList<(decimal Amount, string? PublicKey)>? proofs = null,
        bool customerWithRetention = false,
        IReadOnlyList<WithholdingRate>? withholdings = null,
        // La fecha de pago de cada comprobante, por índice contra `proofs`; null o ausente deja el
        // comprobante sin fecha, como uno anterior al campo (2026-10-08).
        IReadOnlyList<DateOnly?>? paidOn = null,
        string? orderNotes = null,
        ShippingDetails? shipping = null,
        // Spec 2026-10-20 variantes: el producto dueño de las variantes de `items`. Ausente, cada línea se
        // arma como una variante por defecto (variante y producto con el mismo id), como hasta ahora.
        Guid? ownerProductId = null,
        // Spec 2026-11-16: la fecha del pedido, si no es el día de `at`.
        DateOnly? orderDate = null,
        // Spec 2026-11-18: el tipo de cada línea de `items`, por índice; ausente, físico.
        IReadOnlyList<ProductKind>? kinds = null,
        // Spec 2026-12-05: la contraentrega es el medio de pago, no un dato del envío.
        PaymentMode paymentMode = PaymentMode.Prepaid)
    {
        var occurredAt = at ?? Now;
        var proofInputs = (proofs ?? [.. (publicKeys ?? []).Select(publicKey => (10_000m, publicKey))])
            .Select((proof, index) => new OrderPaymentProofInput(
                Guid.CreateVersion7(), proof.Amount, proof.PublicKey, paidOn?.ElementAtOrDefault(index)))
            .ToArray();
        return Order.CreateManual(
            OrderId.New(),
            TenantId,
            orderNumber,
            new OrderHeader(ClientId, AdvisorId, "COP", paymentMethod, IsRetail: false, null, false, withholdings ?? TestWithholdings.Customer(customerWithRetention)),
            parties ?? QuotationParties.Empty,
            billingAccount ?? DefaultBillingAccount,
            shipping ?? ShippingDetails.None,
            (items ?? DefaultItems)
                .Select((item, index) => new OrderLineInput(
                    item.ProductId, ownerProductId ?? item.ProductId, item.Quantity, item.UnitPrice, item.DiscountPercentage, item.TaxPercentage,
                    Kind: kinds?.ElementAtOrDefault(index) ?? ProductKind.Physical))
                .ToArray(),
            orderNotes,
            AdvisorId,
            proofInputs,
            occurredAt,
            orderDate: orderDate ?? DateOnly.FromDateTime(occurredAt.UtcDateTime),
            paymentMode: paymentMode);
    }

    private static OrdersExportProcessor NewProcessor(
        StubOrderListRepository repository,
        RecordingExportWorkbookWriter? writer = null,
        RecordingExportFileStorage? storage = null,
        FixedTenantClock? tenantClock = null,
        StubQuotationCustomerLookup? customers = null,
        StubQuotationProductLookup? products = null,
        StubQuotationCompanyLookup? companies = null,
        StubQuotationGeographyLookup? geography = null,
        StubQuotationAdvisorLookup? advisors = null,
        RecordingPaymentProofPublisher? publisher = null,
        InMemoryOrdersExportLayoutRepository? layouts = null,
        StubQuotationPhoneNumbers? phoneNumbers = null) =>
        new(repository,
            // Sin layout guardado por defecto: el archivo de siempre (spec 2026-09-24, D8).
            layouts ?? new InMemoryOrdersExportLayoutRepository(),
            customers ?? new StubQuotationCustomerLookup(DefaultCustomer),
            products ?? new StubQuotationProductLookup(
                new Dictionary<Guid, QuotationVariantRef>
                {
                    [ProductId] = DefaultProduct,
                    [OtherProductId] = DefaultProduct with { VariantId = OtherProductId, ProductId = OtherProductId, Code = "OTR-002" },
                }),
            companies ?? new StubQuotationCompanyLookup(new Dictionary<Guid, QuotationCompanyRef>()),
            geography ?? new StubQuotationGeographyLookup(new Dictionary<Guid, string>()),
            advisors ?? new StubQuotationAdvisorLookup("asesora@qcode.co", "Asesora Uno"),
            publisher ?? new RecordingPaymentProofPublisher(),
            writer ?? new RecordingExportWorkbookWriter(),
            storage ?? new RecordingExportFileStorage(),
            tenantClock ?? new FixedTenantClock(Now),
            phoneNumbers ?? new StubQuotationPhoneNumbers());

    /// <summary>Un layout guardado para el tenant de las pruebas (spec 2026-09-24): lo que se
    /// pasa se completa con el catálogo, como hace Replace.</summary>
    private static InMemoryOrdersExportLayoutRepository StoredLayout(params OrdersExportColumnSetting[] columns)
    {
        var layouts = new InMemoryOrdersExportLayoutRepository();
        var layout = OrdersExportLayout.CreateDefault(TenantId, Now);
        Assert.True(layout.Replace(columns, Now));
        layouts.Add(layout);
        return layouts;
    }
}

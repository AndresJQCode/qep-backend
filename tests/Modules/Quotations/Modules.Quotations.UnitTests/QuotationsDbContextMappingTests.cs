using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Persistence;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// La columna de consumidor final, contra el modelo de EF y no contra una base. El nombre en
/// snake_case lo fija el mapeo a mano —por convencion EF la llamaria "BillsToFinalConsumer"— y un
/// nombre equivocado no lo ve el compilador: lo ve la migracion, que crearia otra columna.
/// </summary>
public sealed class QuotationsDbContextMappingTests
{
    /// <summary>Spec 796 (CA-3): <c>follow_up</c> nace en <c>false</c> en la base, así los enlaces que ya existen y los que
    /// inserte un pod viejo no entran al seguimiento; las fechas admiten nulo y el barrido tiene su índice filtrado.</summary>
    [Fact]
    public void TheFollowUpColumnsOfALinkDefaultToOff()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;
        var link = model.GetEntityTypes().Single(type => type.GetTableName() == "project_approval_links");

        var followUp = link.FindProperty("FollowUp")!;
        Assert.Equal("follow_up", followUp.GetColumnName());
        Assert.False(followUp.IsNullable);
        Assert.Equal(false, followUp.GetDefaultValue());

        string[] instants = ["FirstViewedAt", "LastViewedAt", "AwaitingReplyNotifiedAt", "ExpiringNotifiedAt"];
        Assert.Equal(
            ["first_viewed_at", "last_viewed_at", "awaiting_reply_notified_at", "expiring_notified_at"],
            instants.Select(name => link.FindProperty(name)!.GetColumnName()));
        Assert.All(instants, name => Assert.True(link.FindProperty(name)!.IsNullable, name));

        var index = Assert.Single(
            link.GetIndexes(), candidate => candidate.GetDatabaseName() == "IX_project_approval_links_follow_up");
        Assert.Equal(["TenantId", "Id"], index.Properties.Select(property => property.Name));
        Assert.Equal("follow_up AND revoked_at IS NULL AND approved_at IS NULL", index.GetFilter());
    }

    [Fact]
    public void BillsToFinalConsumerMapsToItsSnakeCaseColumn()
    {
        // El factory de diseño arma el contexto sin abrir conexion: construir el modelo no la
        // necesita.
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        // El modelo de diseño y no `context.Model`: el de runtime puede recortar anotaciones que
        // solo usan las migraciones.
        var model = context.GetService<IDesignTimeModel>().Model;

        var property = model.FindEntityType(typeof(Quotation))!
            .FindProperty(nameof(Quotation.BillsToFinalConsumer))!;

        Assert.Equal("bills_to_final_consumer", property.GetColumnName());
        Assert.False(property.IsNullable);
    }

    /// <summary>
    /// Mismo riesgo que arriba: por convencion EF llamaria "IsRetail" a la columna, y el mapeo a
    /// mano es lo unico que la deja en snake_case. NOT NULL ademas — una cotizacion anterior al
    /// campo es "no detal", no "no se sabe".
    /// </summary>
    [Fact]
    public void IsRetailMapsToItsSnakeCaseColumn()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;

        var property = model.FindEntityType(typeof(Quotation))!
            .FindProperty(nameof(Quotation.IsRetail))!;

        Assert.Equal("is_retail", property.GetColumnName());
        Assert.False(property.IsNullable);
    }

    /// <summary>Tarjeta 555: si el PDF oculta las líneas se calcula del plan y del precio guardado; no es columna ni va en el
    /// <c>jsonb</c>. Guardarla congelaría una decisión que cambia cuando el asesor cambia la vista del cliente.</summary>
    [Fact]
    public void PdfHidesItemsIsDerivedAndNeverPersisted()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;

        var quotation = model.FindEntityType(typeof(Quotation))!;

        Assert.Null(quotation.FindProperty(nameof(Quotation.PdfHidesItems)));
    }

    /// <summary>
    /// El unitario con descuento se deriva de cantidad, precio y descuento cada vez que se lee:
    /// no hay columna, no hay migracion, y una linea guardada antes de que el campo existiera lo
    /// reporta igual. Convertirlo en una propiedad con setter lo volveria persistido sin que el
    /// compilador diga nada, y ahi si haria falta una migracion.
    /// </summary>
    [Fact]
    public void TheDiscountedUnitPriceIsDerivedAndNeverPersisted()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;

        var item = model.FindEntityType(typeof(QuotationItem))!;

        Assert.Null(item.FindProperty("DiscountedUnitPrice"));
        Assert.Null(item.FindProperty("DiscountedUnitPriceUnder"));
        Assert.Null(item.FindProperty(nameof(QuotationItem.DiscountedUnitPriceWithoutTax)));
        Assert.NotNull(item.FindProperty(nameof(QuotationItem.DiscountAmount)));
    }

    /// <summary>
    /// La regla de redondeo con que se preció el documento son dos columnas nulas, en cotizaciones y
    /// en pedidos: nulas porque un documento anterior no la guardó y se lee con la de siempre. El
    /// modo viaja por nombre, no por número.
    /// </summary>
    [Fact]
    public void ThePriceRoundingIsTwoNullableColumns()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;

        foreach (var entity in new[] { typeof(Quotation), typeof(Order) })
        {
            var type = model.FindEntityType(entity)!;
            var decimals = type.FindProperty("_priceRoundingDecimals")!;
            var mode = type.FindProperty("_priceRoundingMode")!;

            Assert.Equal("price_rounding_decimals", decimals.GetColumnName());
            Assert.True(decimals.IsNullable);
            Assert.Equal("price_rounding_mode", mode.GetColumnName());
            Assert.True(mode.IsNullable);
            Assert.Equal(16, mode.GetMaxLength());
        }
    }

    /// <summary>
    /// El SQL crudo de la toma (ExportJobQueue) nombra las columnas a mano, así que un nombre que
    /// EF pusiera por convención rompería la toma sin que el compilador lo vea. Y `attempts` es
    /// token de concurrencia: es lo que impide que un worker con el lease vencido cierre un job
    /// que ya retomó otro.
    /// </summary>
    [Fact]
    public void ExportJobMapsToItsTableWithAttemptsAsConcurrencyToken()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;

        var job = model.FindEntityType(typeof(ExportJob));

        Assert.NotNull(job);
        Assert.Equal("export_jobs", job.GetTableName());
        Assert.Equal("quotations", job.GetSchema());
        Assert.Equal(
            ["attempts", "completed_at", "file_name", "filters", "id", "kind", "last_error",
             "locked_until", "next_attempt_at", "requested_at", "requested_by", "row_count",
             "status", "tenant_id"],
            job.GetProperties().Select(property => property.GetColumnName()).Order(StringComparer.Ordinal));
        Assert.Equal("jsonb", job.FindProperty(nameof(ExportJob.Filters))!.GetColumnType());
        Assert.True(job.FindProperty(nameof(ExportJob.Attempts))!.IsConcurrencyToken);

        var claim = job.GetIndexes().Single(index => index.GetDatabaseName() == "IX_export_jobs_claim");
        Assert.Equal(["Status", "NextAttemptAt"], claim.Properties.Select(property => property.Name));
        Assert.Equal("status IN ('Pending', 'Processing')", claim.GetFilter());

        var requester = job.GetIndexes().Single(index => index.GetDatabaseName() == "IX_export_jobs_requester");
        Assert.Equal(
            ["TenantId", "RequestedBy", "Status"],
            requester.Properties.Select(property => property.Name));
        Assert.Equal("status IN ('Pending', 'Processing')", requester.GetFilter());
    }

    /// <summary>
    /// Las exportaciones leen por keyset (spec 2026-09-12, D8): cada lote pide lo que viene
    /// después de la última fila, en el orden del listado. Sin un índice que arranque por el
    /// tenant y siga por la clave de orden, cada lote recorre todas las filas del tenant.
    /// </summary>
    [Fact]
    public void QuotationsAndOrdersHaveAnIndexForTheExportKeyset()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;

        var quotations = model.FindEntityType(typeof(Quotation))!.GetIndexes()
            .Single(index => index.GetDatabaseName() == "IX_quotations_tenant_created_at_number");
        Assert.Equal(
            ["TenantId", "CreatedAt", "QuotationNumber"],
            quotations.Properties.Select(property => property.Name));

        var orders = model.FindEntityType(typeof(Order))!.GetIndexes()
            .Single(index => index.GetDatabaseName() == "IX_orders_tenant_converted_at_number");
        Assert.Equal(
            ["TenantId", "ConvertedAt", "OrderNumber"],
            orders.Properties.Select(property => property.Name));

        // Spec 2026-11-16 §5 y §6: la lista y el cursor de la exportación pasan a ordenar por la fecha del pedido; el índice
        // de arriba se queda para la ventana de sincronización.
        var byOrderDate = model.FindEntityType(typeof(Order))!.GetIndexes()
            .Single(index => index.GetDatabaseName() == "IX_orders_tenant_order_date_converted_at_number");
        Assert.Equal(
            ["TenantId", "OrderDate", "ConvertedAt", "OrderNumber"],
            byOrderDate.Properties.Select(property => property.Name));
    }

    // Spec 2026-12-05 §3.1 y §4: la IP del navegador es nullable de 45 y el conteo de la lista se sirve por un índice parcial
    // que arranca por el tenant y la IP y sigue por el rango de fechas.
    [Fact]
    public void TheBrowserIpIsANullableColumnWithAPartialIndexForTheCount()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;
        var order = model.FindEntityType(typeof(Order))!;

        var column = order.FindProperty(nameof(Order.BrowserIp))!;
        Assert.Equal(("browser_ip", true, 45), (column.GetColumnName(), column.IsNullable, column.GetMaxLength()));

        var index = order.GetIndexes().Single(index => index.GetDatabaseName() == "IX_orders_tenant_browser_ip_order_date");
        Assert.Equal(["TenantId", "BrowserIp", "OrderDate"], index.Properties.Select(property => property.Name));
        Assert.Equal("browser_ip IS NOT NULL", index.GetFilter());
        Assert.False(index.IsUnique);
    }

    // Spec 2026-11-16 §6: «Fecha del pedido» es un día sin hora y obligatorio.
    [Fact]
    public void TheOrderDateIsARequiredDateColumn()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;

        var column = model.FindEntityType(typeof(Order))!.FindProperty(nameof(Order.OrderDate))!;
        Assert.Equal(("order_date", "date", false), (column.GetColumnName(), column.GetColumnType(), column.IsNullable));
    }

    /// <summary>
    /// Los nombres de base de los pedidos (spec 2026-09-14). Van a mano en el mapeo y la migración
    /// que los renombra se escribió a mano: un nombre que no coincida no lo ve el compilador, lo ve
    /// la próxima migración generada, que intentaría recrear la tabla. La FK y la PK salen por
    /// convención del nombre de la tabla, así que también se fijan acá.
    /// </summary>
    [Fact]
    public void OrdersMapToTheirRenamedTablesColumnsIndexesAndConstraints()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;

        var order = model.FindEntityType(typeof(Order))!;
        Assert.Equal("orders", order.GetTableName());
        Assert.Equal("quotations", order.GetSchema());
        Assert.Equal("order_number", order.FindProperty(nameof(Order.OrderNumber))!.GetColumnName());
        Assert.Equal("PK_orders", order.FindPrimaryKey()!.GetName());
        Assert.Equal(
            ["IX_orders_quotation", "IX_orders_tenant", "IX_orders_tenant_advisor", "IX_orders_tenant_browser_ip_order_date",
             "IX_orders_tenant_buyer_created",
             "IX_orders_tenant_client",
             "IX_orders_tenant_converted_at_number", "IX_orders_tenant_external_key", "IX_orders_tenant_number",
             "IX_orders_tenant_order_date_converted_at_number", "IX_orders_tenant_paid_at", "IX_orders_tenant_source"],
            order.GetIndexes().Select(index => index.GetDatabaseName()!).Order(StringComparer.Ordinal));
        Assert.Equal(
            "FK_orders_quotations_quotation_id",
            Assert.Single(order.GetForeignKeys()).GetConstraintName());

        var proof = model.FindEntityType(typeof(OrderPaymentProof))!;
        Assert.Equal("order_payment_proofs", proof.GetTableName());
        Assert.Equal("order_id", proof.FindProperty(nameof(OrderPaymentProof.OrderId))!.GetColumnName());
        Assert.Equal("PK_order_payment_proofs", proof.FindPrimaryKey()!.GetName());
        Assert.Equal(
            ["IX_order_payment_proofs_file", "IX_order_payment_proofs_order", "IX_order_payment_proofs_public_key"],
            proof.GetIndexes().Select(index => index.GetDatabaseName()!).Order(StringComparer.Ordinal));
        Assert.Equal(
            "FK_order_payment_proofs_orders_order_id",
            Assert.Single(proof.GetForeignKeys()).GetConstraintName());

        var counter = model.FindEntityType(typeof(OrderNumberCounter))!;
        Assert.Equal("order_number_counters", counter.GetTableName());
        Assert.Equal("PK_order_number_counters", counter.FindPrimaryKey()!.GetName());
    }

    /// <summary>
    /// Spec 2026-10-15 §4 y §9: el pedido tiene cabecera, líneas, partes e historial propios;
    /// `quotation_id` es opcional con índice único parcial, y la cuenta de cobro es un owned
    /// obligatorio. Contra el modelo de diseño, por el mismo motivo que los casos de arriba.
    /// </summary>
    [Fact]
    public void OrdersOwnTheirHeaderLinesPartiesAndHistory()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;
        var order = model.FindEntityType(typeof(Order))!;

        Assert.Equal("client_id", order.FindProperty(nameof(Order.ClientId))!.GetColumnName());
        Assert.Equal("source", order.FindProperty(nameof(Order.Source))!.GetColumnName());
        Assert.True(order.FindProperty(nameof(Order.QuotationId))!.IsNullable);
        Assert.Equal("net_total", order.FindProperty(nameof(Order.NetTotal))!.GetColumnName());
        Assert.Equal("text", order.FindProperty(nameof(Order.Notes))!.GetColumnType());
        var quotationIndex = order.GetIndexes().Single(index => index.GetDatabaseName() == "IX_orders_quotation");
        Assert.True(quotationIndex.IsUnique);
        Assert.Equal("quotation_id IS NOT NULL", quotationIndex.GetFilter());

        Assert.Equal("order_items", model.FindEntityType(typeof(OrderItem))!.GetTableName());
        Assert.Equal("order_parties", model.FindEntityType(typeof(OrderParty))!.GetTableName());
        Assert.Equal("order_history", model.FindEntityType(typeof(OrderHistoryEntry))!.GetTableName());
        var billing = order.FindNavigation(nameof(Order.BillingAccount))!;
        Assert.True(billing.ForeignKey.IsOwnership);
        Assert.True(billing.ForeignKey.IsRequiredDependent);
    }

    /// <summary>Spec costo de producto §4.2 y §4.4: el costo congelado de la línea y el instante en que el pedido quedó
    /// pagado, todos nulos para lo anterior. (18,2) como el costo del catálogo, no (14,2) como el precio.</summary>
    [Fact]
    public void OrderLineCostAndPaidAtMapToNullableColumns()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;
        var order = model.FindEntityType(typeof(Order))!;
        var item = model.FindEntityType(typeof(OrderItem))!;

        var paidAt = order.FindProperty(nameof(Order.PaidAt))!;
        Assert.Equal(("paid_at", true), (paidAt.GetColumnName(), paidAt.IsNullable));
        var unitCost = item.FindProperty(nameof(OrderItem.UnitCost))!;
        Assert.Equal(("unit_cost", true, 18, 2), (unitCost.GetColumnName(), unitCost.IsNullable, unitCost.GetPrecision(), unitCost.GetScale()));
        var source = item.FindProperty(nameof(OrderItem.CostSource))!;
        Assert.Equal(("cost_source", true, 20), (source.GetColumnName(), source.IsNullable, source.GetMaxLength()));
        Assert.Equal(typeof(string), source.GetProviderClrType());
        var capturedAt = item.FindProperty(nameof(OrderItem.CostCapturedAt))!;
        Assert.Equal(("cost_captured_at", true), (capturedAt.GetColumnName(), capturedAt.IsNullable));
        var index = order.GetIndexes().Single(index => index.GetDatabaseName() == "IX_orders_tenant_paid_at");
        Assert.Equal(["TenantId", "PaidAt"], index.Properties.Select(property => property.Name));
    }

    /// <summary>
    /// La clave de la copia pública de un comprobante (spec 2026-09-15, P5). Nullable, porque los
    /// privados no tienen. Sin el mapeo a mano EF la llamaría "PublicStorageKey", y el error lo vería
    /// recién la migración.
    /// </summary>
    [Fact]
    public void OrderPaymentProofPublicStorageKeyMapsToANullableColumn()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;

        var proof = model.FindEntityType(typeof(OrderPaymentProof))!;
        var property = proof.FindProperty(nameof(OrderPaymentProof.PublicStorageKey))!;

        Assert.Equal("public_storage_key", property.GetColumnName());
        Assert.True(property.IsNullable);
        Assert.Equal(200, property.GetMaxLength());
    }

    /// <summary>
    /// La fecha de pago de un comprobante (a pedido, 2026-10-08): `date` y no `timestamp`, porque
    /// es la fecha del soporte y no un instante; nullable, porque los comprobantes anteriores al
    /// campo no la tienen.
    /// </summary>
    [Fact]
    public void OrderPaymentProofPaidOnMapsToANullableDateColumn()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;

        var proof = model.FindEntityType(typeof(OrderPaymentProof))!;
        var property = proof.FindProperty(nameof(OrderPaymentProof.PaidOn))!;

        Assert.Equal("paid_on", property.GetColumnName());
        Assert.True(property.IsNullable);
        Assert.Equal("date", property.GetColumnType());
    }

    /// <summary>
    /// Spec 2026-09-16, D17: Storage consulta esta tabla en cada barrido, por archivo
    /// (IFileReferenceProbe) y por clave pública (IPublicObjectReferenceProbe). Un índice por columna,
    /// con nombre fijo: un nombre por convención no lo ve el compilador, lo ve la próxima migración.
    /// </summary>
    [Fact]
    public void OrderPaymentProofsHaveAnIndexForEachReferenceProbe()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;

        var indexes = model.FindEntityType(typeof(OrderPaymentProof))!.GetIndexes().ToArray();

        var byFile = Assert.Single(indexes, index => index.GetDatabaseName() == "IX_order_payment_proofs_file");
        Assert.Equal([nameof(OrderPaymentProof.FileId)], byFile.Properties.Select(property => property.Name));
        Assert.False(byFile.IsUnique);

        var byPublicKey = Assert.Single(
            indexes, index => index.GetDatabaseName() == "IX_order_payment_proofs_public_key");
        Assert.Equal(
            [nameof(OrderPaymentProof.PublicStorageKey)], byPublicKey.Properties.Select(property => property.Name));
        Assert.False(byPublicKey.IsUnique);
    }

    /// <summary>
    /// Spec 2026-09-16: las tres columnas de la anulación, nullable (un pedido vivo no las tiene)
    /// y con el nombre en snake_case que fija el mapeo a mano. `cancelled_by` necesita la
    /// conversión de <see cref="MemberId"/>: sin ella EF no puede mapear el struct.
    /// </summary>
    [Fact]
    public void OrderCancellationMapsToNullableSnakeCaseColumns()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;
        var order = model.FindEntityType(typeof(Order))!;

        var cancelledAt = order.FindProperty(nameof(Order.CancelledAt))!;
        var cancelledBy = order.FindProperty(nameof(Order.CancelledBy))!;
        var reason = order.FindProperty(nameof(Order.CancellationReason))!;

        Assert.Equal("cancelled_at", cancelledAt.GetColumnName());
        Assert.Equal("cancelled_by", cancelledBy.GetColumnName());
        Assert.Equal("cancellation_reason", reason.GetColumnName());
        Assert.True(cancelledAt.IsNullable);
        Assert.True(cancelledBy.IsNullable);
        Assert.True(reason.IsNullable);
        Assert.Equal(Order.CancellationReasonMaxLength, reason.GetMaxLength());
    }

    /// <summary>
    /// Spec 2026-10-05: las dos columnas de la facturación, nullable (un pedido sin facturar no las
    /// tiene, y revertir las vuelve a null) y con el nombre en snake_case que fija el mapeo a mano.
    /// `invoiced_by` necesita la conversión de <see cref="MemberId"/>: sin ella EF no puede mapear
    /// el struct.
    /// </summary>
    [Fact]
    public void OrderInvoicingMapsToNullableSnakeCaseColumns()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;
        var order = model.FindEntityType(typeof(Order))!;

        var invoicedAt = order.FindProperty(nameof(Order.InvoicedAt))!;
        var invoicedBy = order.FindProperty(nameof(Order.InvoicedBy))!;

        Assert.Equal("invoiced_at", invoicedAt.GetColumnName());
        Assert.Equal("invoiced_by", invoicedBy.GetColumnName());
        Assert.True(invoicedAt.IsNullable);
        Assert.True(invoicedBy.IsNullable);
    }

    /// <summary>
    /// La tabla de formatos de numeración (spec 2026-09-17). La PK es (tenant, tipo de documento) y
    /// los tres rangos del spec van como CHECK: es configuración que se escribe a mano con SQL, y el
    /// CHECK es la única red que no depende de quién corra ese SQL. Los nombres van a mano, así que
    /// un typo no lo ve el compilador: lo vería la próxima migración, creando otra columna.
    /// </summary>
    [Fact]
    public void DocumentNumberingFormatsMapToTheirTableColumnsAndCheckConstraints()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;

        var format = model.FindEntityType(typeof(DocumentNumberingFormat));

        Assert.NotNull(format);
        Assert.Equal("document_numbering_formats", format.GetTableName());
        Assert.Equal("quotations", format.GetSchema());
        Assert.Equal(
            ["document_type", "include_year", "min_digits", "prefix", "tenant_id", "year_separator"],
            format.GetProperties().Select(property => property.GetColumnName()).Order(StringComparer.Ordinal));
        Assert.Equal("PK_document_numbering_formats", format.FindPrimaryKey()!.GetName());
        Assert.Equal(
            ["TenantId", "DocumentType"],
            format.FindPrimaryKey()!.Properties.Select(property => property.Name));
        Assert.Equal(10, format.FindProperty(nameof(DocumentNumberingFormat.Prefix))!.GetMaxLength());
        Assert.Equal(1, format.FindProperty(nameof(DocumentNumberingFormat.YearSeparator))!.GetMaxLength());
        Assert.Equal(
            ["CK_document_numbering_formats_document_type",
             "CK_document_numbering_formats_min_digits",
             "CK_document_numbering_formats_prefix",
             "CK_document_numbering_formats_year_separator"],
            format.GetCheckConstraints().Select(constraint => constraint.Name).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// El layout de columnas del Excel de pedidos (spec 2026-09-24, D6 y D7): la PK es el tenant y
    /// las columnas van en una sola jsonb, con los nombres del JSON fijados a mano. Es el primer
    /// OwnsMany().ToJson() del repo: un nombre por convención ("Kind", "Header") no lo ve el
    /// compilador, lo ve quien lea la fila a mano y el frontend que no la lee.
    /// </summary>
    [Fact]
    public void OrdersExportLayoutMapsToItsTableWithTheColumnsInOneJsonColumn()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;

        var layout = model.FindEntityType(typeof(OrdersExportLayout));
        Assert.NotNull(layout);
        Assert.Equal("orders_export_layouts", layout.GetTableName());
        Assert.Equal("quotations", layout.GetSchema());
        Assert.Equal("PK_orders_export_layouts", layout.FindPrimaryKey()!.GetName());
        Assert.Equal(["TenantId"], layout.FindPrimaryKey()!.Properties.Select(property => property.Name));
        Assert.Equal(
            ["include_phone_dial_code", "sheet_name", "tenant_id", "updated_at", "version"],
            layout.GetProperties().Select(property => property.GetColumnName()).Order(StringComparer.Ordinal));
        Assert.True(layout.FindProperty(nameof(OrdersExportLayout.Version))!.IsConcurrencyToken);

        // Spec 2026-10-05, D2 y D3: columna propia y no dentro del jsonb, con el tope de Excel y el
        // default que conserva el nombre de toda fila que ya existía.
        var sheetName = layout.FindProperty(nameof(OrdersExportLayout.SheetName))!;
        Assert.False(sheetName.IsNullable);
        Assert.Equal(OrdersExportLayout.SheetNameMaxLength, sheetName.GetMaxLength());
        Assert.Equal(OrdersExportLayout.DefaultSheetName, sheetName.GetDefaultValue());

        // Spec 2026-11-25 indicativo: toda fila que ya existía sigue exportando el indicativo. EF tiene que
        // escribir siempre el valor: con un default `true` en la base, omitir un `false` al insertar lo
        // convertiría en `true`.
        var includeDialCode = layout.FindProperty(nameof(OrdersExportLayout.IncludePhoneDialCode))!;
        Assert.False(includeDialCode.IsNullable);
        Assert.Equal(true, includeDialCode.GetDefaultValue());
        Assert.Equal(ValueGenerated.Never, includeDialCode.ValueGenerated);

        var setting = model.FindEntityType(typeof(OrdersExportColumnSetting));
        Assert.NotNull(setting);
        Assert.True(setting.IsOwned());
        Assert.Equal("columns", setting.GetContainerColumnName());
        // Sin las de sombra: el ordinal sintetizado y la FK al layout no viajan en el JSON.
        Assert.Equal(
            ["header", "key", "kind", "value", "visible"],
            setting.GetProperties()
                .Where(property => !property.IsShadowProperty())
                .Select(property => property.GetJsonPropertyName()!)
                .Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// El código y el nombre del producto congelados al enviar (owner, 2026-09-26). Nulos: las
    /// líneas de un borrador y las enviadas antes de la columna no los tienen y se leen en vivo.
    /// Los largos espejan los de <c>Catalog.Product</c>: más cortos, un producto válido allá no
    /// cabría acá al enviarlo.
    /// </summary>
    [Fact]
    public void TheProductSnapshotMapsToNullableColumnsSizedLikeTheCatalog()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;
        var item = model.FindEntityType(typeof(QuotationItem))!;

        var code = item.FindProperty(nameof(QuotationItem.ProductCode))!;
        var name = item.FindProperty(nameof(QuotationItem.ProductName))!;

        Assert.Equal(("product_code", true, 60), (code.GetColumnName(), code.IsNullable, code.GetMaxLength()));
        Assert.Equal(("product_name", true, 200), (name.GetColumnName(), name.IsNullable, name.GetMaxLength()));
    }

    /// <summary>
    /// Spec 2026-10-17 (flete): las transportadoras del tenant y sus nombres. El índice único de
    /// `carrier_names` es el que QuotationsUnitOfWork traduce a `quotations.carrier.name_taken`, así
    /// que su nombre es contrato; `version` es el token de concurrencia.
    /// </summary>
    [Fact]
    public void CarriersMapToTheirTablesColumnsConstraintsAndIndexes()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;

        var carrier = model.FindEntityType(typeof(Carrier))!;
        Assert.Equal("carriers", carrier.GetTableName());
        Assert.Equal("quotations", carrier.GetSchema());
        Assert.Equal("PK_carriers", carrier.FindPrimaryKey()!.GetName());
        Assert.Equal("tenant_id", carrier.FindProperty(nameof(Carrier.TenantId))!.GetColumnName());
        var name = carrier.FindProperty(nameof(Carrier.Name))!;
        Assert.Equal("name", name.GetColumnName());
        Assert.Equal(60, name.GetMaxLength());
        Assert.Equal(
            "supports_cash_on_delivery",
            carrier.FindProperty(nameof(Carrier.SupportsCashOnDelivery))!.GetColumnName());
        Assert.Equal("sort_order", carrier.FindProperty(nameof(Carrier.SortOrder))!.GetColumnName());
        Assert.Equal("is_active", carrier.FindProperty(nameof(Carrier.IsActive))!.GetColumnName());
        var version = carrier.FindProperty(nameof(Carrier.Version))!;
        Assert.Equal("version", version.GetColumnName());
        Assert.True(version.IsConcurrencyToken);
        Assert.Equal("created_at", carrier.FindProperty(nameof(Carrier.CreatedAt))!.GetColumnName());
        Assert.Equal("updated_at", carrier.FindProperty(nameof(Carrier.UpdatedAt))!.GetColumnName());
        var sortIndex = Assert.Single(carrier.GetIndexes());
        Assert.Equal("IX_carriers_tenant_sort", sortIndex.GetDatabaseName());
        Assert.False(sortIndex.IsUnique);
        Assert.Equal(["TenantId", "SortOrder"], sortIndex.Properties.Select(property => property.Name));

        var entry = model.FindEntityType(typeof(CarrierNameEntry))!;
        Assert.Equal("carrier_names", entry.GetTableName());
        Assert.Equal("quotations", entry.GetSchema());
        Assert.Equal(["carrier_id", "normalized_name"], entry.FindPrimaryKey()!.Properties.Select(p => p.GetColumnName()));
        var kind = entry.FindProperty(nameof(CarrierNameEntry.Kind))!;
        Assert.Equal("kind", kind.GetColumnName());
        Assert.Equal(16, kind.GetMaxLength());
        Assert.Equal(120, entry.FindProperty(nameof(CarrierNameEntry.Value))!.GetMaxLength());
        Assert.Equal("value", entry.FindProperty(nameof(CarrierNameEntry.Value))!.GetColumnName());
        Assert.Equal(120, entry.FindProperty(nameof(CarrierNameEntry.NormalizedName))!.GetMaxLength());
        Assert.Equal("tenant_id", entry.FindProperty(nameof(CarrierNameEntry.TenantId))!.GetColumnName());
        var unique = Assert.Single(entry.GetIndexes());
        Assert.Equal("IX_carrier_names_tenant_name", unique.GetDatabaseName());
        Assert.True(unique.IsUnique);
        var foreignKey = Assert.Single(entry.GetForeignKeys());
        Assert.Equal(DeleteBehavior.Cascade, foreignKey.DeleteBehavior);
        Assert.Contains(
            entry.GetCheckConstraints(),
            check => check.Name == "CK_carrier_names_kind" && check.Sql.Contains("'Name'") && check.Sql.Contains("'External'"));
    }

    /// <summary>
    /// Spec 2026-10-17: el envío vive en columnas propias de cotización y pedido. Los montos y el
    /// porcentaje son NOT NULL con default 0 (las filas anteriores quedan sin envío); modo y
    /// transportadora son nulos, y la transportadora no tiene FK. Lo derivado no se persiste.
    /// </summary>
    [Theory]
    [InlineData(typeof(Quotation), "CK_quotations_freight_charge_mode")]
    [InlineData(typeof(Order), "CK_orders_freight_charge_mode")]
    public void DocumentsMapTheirFreightColumns(Type documentType, string checkName)
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;
        var document = model.FindEntityType(documentType)!;

        var carrierId = document.FindProperty("CarrierId")!;
        Assert.Equal("carrier_id", carrierId.GetColumnName());
        Assert.True(carrierId.IsNullable);
        var carrierName = document.FindProperty("CarrierName")!;
        Assert.Equal("carrier_name", carrierName.GetColumnName());
        Assert.Equal(60, carrierName.GetMaxLength());
        Assert.True(carrierName.IsNullable);
        var mode = document.FindProperty("FreightChargeMode")!;
        Assert.Equal("freight_charge_mode", mode.GetColumnName());
        Assert.Equal(16, mode.GetMaxLength());
        Assert.True(mode.IsNullable);
        Assert.Equal(typeof(string), mode.GetProviderClrType());
        foreach (var (property, column) in new[]
                 {
                     ("FreightAmount", "freight_amount"),
                     ("FreightSubtotal", "freight_subtotal"),
                     ("FreightTaxAmount", "freight_tax_amount"),
                 })
        {
            var money = document.FindProperty(property)!;
            Assert.Equal(column, money.GetColumnName());
            Assert.Equal(14, money.GetPrecision());
            Assert.Equal(2, money.GetScale());
            Assert.False(money.IsNullable);
            Assert.Equal(0m, money.GetDefaultValue());
        }

        var percentage = document.FindProperty("FreightTaxPercentage")!;
        Assert.Equal("freight_tax_percentage", percentage.GetColumnName());
        Assert.Equal(0, percentage.GetDefaultValue());
        var cashOnDelivery = document.FindProperty("CashOnDelivery")!;
        Assert.Equal("cash_on_delivery", cashOnDelivery.GetColumnName());
        Assert.Equal(false, cashOnDelivery.GetDefaultValue());

        Assert.Null(document.FindProperty("ProductsTotal"));
        Assert.Null(document.FindProperty("ShippingDetails"));
        Assert.DoesNotContain(document.GetForeignKeys(), key => key.Properties.Any(p => p.Name == "CarrierId"));
        Assert.Contains(
            document.GetCheckConstraints(),
            check => check.Name == checkName
                && check.Sql.Contains("'Charged'") && check.Sql.Contains("'OnDelivery'") && check.Sql.Contains("'Free'"));
    }

    [Fact]
    public void TheSettingsRowMapsTheFreightTaxRateAsANullableColumn()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;

        var property = model.FindEntityType(typeof(TenantQuotationSettingsRow))!
            .FindProperty(nameof(TenantQuotationSettingsRow.FreightTaxRateId))!;

        Assert.Equal("freight_tax_rate_id", property.GetColumnName());
        Assert.True(property.IsNullable);
    }

    // Spec §4.4: se guardan las apagadas, así que una fila sin tocar (y las de antes de la migración) tiene las
    // tres activas. El CHECK impide guardar un nombre que el enum no conoce.
    [Fact]
    public void TheSettingsRowMapsTheDisabledFreightChargeModesAsARequiredTextArray()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;
        var entity = model.FindEntityType(typeof(TenantQuotationSettingsRow))!;

        var property = entity.FindProperty(nameof(TenantQuotationSettingsRow.DisabledFreightChargeModes))!;

        Assert.Equal("disabled_freight_charge_modes", property.GetColumnName());
        Assert.False(property.IsNullable);
        Assert.Equal("text[]", property.GetColumnType());
        Assert.Equal("'{}'::text[]", property.GetDefaultValueSql());
        Assert.Contains(
            entity.GetCheckConstraints(),
            check => check.Name == "CK_tenant_quotation_settings_disabled_freight_charge_modes"
                && check.Sql.Contains("'Charged'") && check.Sql.Contains("'OnDelivery'") && check.Sql.Contains("'Free'"));
    }

    // Spec §4.4.1: el por defecto es un nombre del enum o null, y nunca uno de los apagados de la misma fila.
    [Fact]
    public void TheSettingsRowMapsTheDefaultFreightChargeModeAsANullableEnabledName()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;
        var entity = model.FindEntityType(typeof(TenantQuotationSettingsRow))!;

        var property = entity.FindProperty(nameof(TenantQuotationSettingsRow.DefaultFreightChargeMode))!;

        Assert.Equal("default_freight_charge_mode", property.GetColumnName());
        Assert.True(property.IsNullable);
        Assert.Equal(16, property.GetMaxLength());
        Assert.Contains(
            entity.GetCheckConstraints(),
            check => check.Name == "CK_tenant_quotation_settings_default_freight_charge_mode"
                && check.Sql.Contains("'Charged'") && check.Sql.Contains("disabled_freight_charge_modes"));
    }

    [Fact]
    public void TheOrderBuyerNotesMapsToANullableTextColumn()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var property = context.Model.FindEntityType(typeof(Order))!.FindProperty(nameof(Order.BuyerNotes))!;
        Assert.Equal("buyer_notes", property.GetColumnName());
        Assert.Equal("text", property.GetColumnType());
        Assert.True(property.IsNullable);
    }

    [Fact]
    public void TheOrderBuyerAccountMapsToItsColumnAndFilteredIndex()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var entity = context.Model.FindEntityType(typeof(Order))!;
        Assert.Equal("buyer_account_id", entity.FindProperty(nameof(Order.BuyerAccountId))!.GetColumnName());
        var index = Assert.Single(entity.GetIndexes(), i => i.GetDatabaseName() == "IX_orders_tenant_buyer_created");
        Assert.Equal(["TenantId", "BuyerAccountId", "CreatedAt"], index.Properties.Select(p => p.Name).ToArray());
        Assert.Equal("buyer_account_id IS NOT NULL", index.GetFilter());
    }

    /// <summary>
    /// El modelo y el último snapshot describen la misma base. Renombrar un tipo CLR sin tocar
    /// tablas, columnas ni índices no pide migración (plan 2026-09-14, Task 1), y una migración
    /// generada y después escrita a mano tiene que dejar el snapshot al día (Tasks 2 y 5). No abre
    /// conexión: compara el modelo con el snapshot, no con una base.
    /// </summary>
    [Fact]
    public void TheModelHasNoChangesPendingAMigration()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);

        Assert.False(context.Database.HasPendingModelChanges());
    }

    /// <summary>
    /// Tarjeta 756: el pedido ya no tiene tipo ni alcance, pero <c>orders.kind</c> y <c>orders.project_scope</c> siguen en la
    /// base. Quedan como propiedades sombra para que EF no genere un <c>DropColumn</c> y un pod viejo las siga leyendo.
    /// </summary>
    [Fact]
    public void TheRetiredOrderColumnsStayAsShadowProperties()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var order = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Order))!;

        var kind = order.FindProperty("Kind")!;
        Assert.True(kind.IsShadowProperty());
        Assert.Equal(("kind", "text", false), (kind.GetColumnName(), kind.GetColumnType(), kind.IsNullable));
        Assert.Equal("Standard", kind.GetDefaultValue());

        var scope = order.FindProperty("ProjectScope")!;
        Assert.True(scope.IsShadowProperty());
        Assert.Equal(("project_scope", "jsonb", true), (scope.GetColumnName(), scope.GetColumnType(), scope.IsNullable));
    }

    /// <summary>
    /// Tarjeta 756: la cotización de proyecto ya sólo tiene plan, pero <c>quotations.project_scope</c> y
    /// <c>quotations.project_pricing_mode</c> siguen en la base. Quedan como propiedades sombra, nulas.
    /// </summary>
    [Fact]
    public void TheRetiredQuotationColumnsStayAsShadowProperties()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var quotation = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Quotation))!;

        var scope = quotation.FindProperty("ProjectScope")!;
        Assert.True(scope.IsShadowProperty());
        Assert.Equal(("project_scope", "jsonb", true), (scope.GetColumnName(), scope.GetColumnType(), scope.IsNullable));

        var mode = quotation.FindProperty("ProjectPricingMode")!;
        Assert.True(mode.IsShadowProperty());
        Assert.Equal(("project_pricing_mode", "text", true), (mode.GetColumnName(), mode.GetColumnType(), mode.IsNullable));
    }

    /// <summary>
    /// Spec 2026-12-15 de deuda de aprobar, CA-2: las columnas <c>jsonb</c> del proyecto (plan,
    /// precio, aprobación y respuesta del cliente) son nulas, viajan por el JSON con las enums por nombre y su comparador dice igual a dos
    /// instancias distintas con el mismo contenido y distinto a una con un campo cambiado. Protege el mapeo común, que no tiene
    /// que cambiar el modelo ni pedir migración.
    /// </summary>
    [Fact]
    public void TheProjectJsonbColumnsKeepTheirTypeAndCompareByContent()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;
        var quotation = model.FindEntityType(typeof(Quotation))!;

        static ProjectPlan Plan(string name) => new(
            name, "pedido", Guid.Parse("00000000-0000-0000-0000-000000000001"), null, ProjectQuotationStage.Pricing,
            new ProjectPlanScope([], [], "supuestos", "exclusiones"));
        static ProjectApproval Approval(DateOnly approvedOn) => new(
            approvedOn, ProjectApprovalChannel.Link, null, new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero), [], [], null);

        static ProjectClientResponse Response(string comment) => new(
            ProjectClientAnswer.Rejected, comment, new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero),
            Guid.Parse("00000000-0000-0000-0000-000000000002"));

        var cases = new (IReadOnlyProperty Property, object Value, object Equal, object Different, string Json)[]
        {
            (quotation.FindProperty(nameof(Quotation.ProjectPlan))!, Plan("Uno"), Plan("Uno"), Plan("Dos"), "\"stage\":\"Pricing\""),
            (quotation.FindProperty(nameof(Quotation.ProjectPricing))!, ProjectPricing.Initial,
                ProjectPricing.Initial with { Rates = [] }, ProjectPricing.Initial with { GlobalPrice = 5m },
                "\"billingMode\":\"Fixed\""),
            (quotation.FindProperty(nameof(Quotation.ProjectApproval))!, Approval(new DateOnly(2026, 12, 15)),
                Approval(new DateOnly(2026, 12, 15)), Approval(new DateOnly(2026, 12, 16)), "\"channel\":\"Link\""),
            (quotation.FindProperty(nameof(Quotation.ProjectClientResponse))!, Response("No"), Response("No"), Response("Sí"),
                "\"answer\":\"Rejected\""),
        };

        foreach (var (property, value, equal, different, json) in cases)
        {
            var label = $"{property.DeclaringType.ClrType.Name}.{property.Name}";
            Assert.True(property.IsNullable, label);
            var converter = property.GetValueConverter()!;
            Assert.Equal(("jsonb", typeof(string)), (property.GetColumnType(), converter.ProviderClrType));
            var comparer = property.GetValueComparer()!;
            Assert.True(comparer.Equals(value, equal), label);
            Assert.False(comparer.Equals(value, different), label);
            Assert.Equal(comparer.GetHashCode(value), comparer.GetHashCode(equal));
            var snapshot = comparer.Snapshot(value)!;
            Assert.NotSame(value, snapshot);
            Assert.True(comparer.Equals(value, snapshot), label);

            var stored = (string)converter.ConvertToProvider(value)!;
            Assert.Contains(json, stored, StringComparison.Ordinal);
            Assert.True(comparer.Equals(value, converter.ConvertFromProvider(stored)), label);
            Assert.Null(converter.ConvertToProvider(null));
            Assert.Null(converter.ConvertFromProvider(null));
        }
    }

    /// <summary>
    /// Revisión del spec 2026-11-17: <c>quotations.billing_company_charges_vat</c> es nullable y un pod sin la columna la deja en
    /// <c>NULL</c> en una cotización con empresa. La propiedad mapeada es <c>bool?</c> y su setter —el que usa EF al
    /// materializar— lee el <c>NULL</c> como «cobra IVA»; un <c>bool</c> mapeado directo lanzaba.
    /// </summary>
    [Fact]
    public void TheQuotationChargesVatColumnReadsNullAsTrue()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var billing = context.Model.FindEntityType(typeof(Quotation))!
            .FindNavigation(nameof(Quotation.BillingAccount))!.TargetEntityType;
        var property = billing.GetProperties().Single(p => p.GetColumnName() == "billing_company_charges_vat");
        var account = new QuotationBillingAccount
        {
            CompanyId = Guid.NewGuid(),
            BankName = null,
            AccountNumber = null,
            Currency = "COP",
            ChargesVat = false,
        };

        Assert.Equal(typeof(bool?), property.ClrType);
        Assert.True(property.IsNullable);
        Assert.Equal(false, property.GetGetter().GetClrValue(account));
        property.PropertyInfo!.SetValue(account, null);

        Assert.True(account.ChargesVat);
    }
}

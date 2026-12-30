using System.Text.Json;
using System.Text.Json.Serialization;
using BuildingBlocks.Domain.Catalog;
using BuildingBlocks.Domain.Pricing;
using BuildingBlocks.Domain.Taxes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Modules.Audit.Domain;
using Modules.Audit.Infrastructure.Persistence;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Infrastructure.Persistence;

public sealed class QuotationsDbContext(DbContextOptions<QuotationsDbContext> options)
    : DbContext(options)
{
    /// <summary>La propiedad sombra de <c>quotations.project_promised_on</c>: la fecha prometida de una cotización de proyecto, que
    /// la base calcula desde <c>project_plan</c> y por la que se ordena la lista.</summary>
    internal const string QuotationProjectPromisedOn = "ProjectPromisedOn";

    public DbSet<Quotation> Quotations => Set<Quotation>();

    public DbSet<QuotationHistoryEntry> QuotationHistoryEntries => Set<QuotationHistoryEntry>();

    internal DbSet<QuotationItem> QuotationItems => Set<QuotationItem>();

    internal DbSet<QuotationParty> QuotationParties => Set<QuotationParty>();

    internal DbSet<ProjectQuotationComment> ProjectQuotationComments => Set<ProjectQuotationComment>();

    internal DbSet<ProjectApprovalLink> ProjectApprovalLinks => Set<ProjectApprovalLink>();

    internal DbSet<QuotationNumberCounter> QuotationNumberCounters => Set<QuotationNumberCounter>();

    internal DbSet<DocumentNumberingFormat> DocumentNumberingFormats => Set<DocumentNumberingFormat>();

    public DbSet<Order> Orders => Set<Order>();

    internal DbSet<OrderPaymentProof> OrderPaymentProofs => Set<OrderPaymentProof>();

    internal DbSet<OrderItem> OrderItems => Set<OrderItem>();

    internal DbSet<OrderParty> OrderParties => Set<OrderParty>();

    public DbSet<OrderHistoryEntry> OrderHistoryEntries => Set<OrderHistoryEntry>();

    internal DbSet<OrderNumberCounter> OrderNumberCounters => Set<OrderNumberCounter>();

    internal DbSet<QuotationPdf> QuotationPdfs => Set<QuotationPdf>();

    // Proyección de escritura de audit.entries (ExcludeFromMigrations): el módulo Audit es dueño de la tabla. Tarjeta 604, D-2.
    internal DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    internal DbSet<QuotationsOutboxMessage> Outbox => Set<QuotationsOutboxMessage>();

    internal DbSet<QuotationsInboxMessage> Inbox => Set<QuotationsInboxMessage>();

    internal DbSet<ExportJob> ExportJobs => Set<ExportJob>();

    internal DbSet<OrdersExportLayout> OrdersExportLayouts => Set<OrdersExportLayout>();

    internal DbSet<TenantQuotationSettingsRow> TenantQuotationSettings => Set<TenantQuotationSettingsRow>();

    internal DbSet<TenantMinimumTotalRow> TenantMinimumTotals => Set<TenantMinimumTotalRow>();

    internal DbSet<TenantWhatsAppChannelRow> TenantWhatsAppChannels => Set<TenantWhatsAppChannelRow>();

    internal DbSet<DocumentSendLeaseRow> DocumentSendLeases => Set<DocumentSendLeaseRow>();

    internal DbSet<Carrier> Carriers => Set<Carrier>();

    internal DbSet<PdfSectionRow> PdfSections => Set<PdfSectionRow>();

    internal DbSet<PdfPaymentAccountRow> PdfPaymentAccounts => Set<PdfPaymentAccountRow>();

    internal DbSet<DraftCatalogRefreshRow> DraftCatalogRefreshes => Set<DraftCatalogRefreshRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        AuditDbContext.ConfigureEntry(modelBuilder, ownsTable: false);
        ConfigureQuotation(modelBuilder);
        ConfigureQuotationItem(modelBuilder);
        ConfigureQuotationParty(modelBuilder);
        ConfigureQuotationHistoryEntry(modelBuilder);
        ConfigureProjectQuotationComment(modelBuilder);
        ConfigureProjectApprovalLink(modelBuilder);
        ConfigureQuotationPdf(modelBuilder);
        ConfigureQuotationNumberCounter(modelBuilder);
        ConfigureDocumentNumberingFormat(modelBuilder);
        ConfigureOrder(modelBuilder);
        ConfigureOrderPaymentProof(modelBuilder);
        ConfigureOrderItem(modelBuilder);
        ConfigureOrderParty(modelBuilder);
        ConfigureOrderRequestedLine(modelBuilder);
        ConfigureOrderHistoryEntry(modelBuilder);
        ConfigureOrderNumberCounter(modelBuilder);
        ConfigureExportJob(modelBuilder);
        ConfigureOrdersExportLayout(modelBuilder);
        ConfigureQuotationSettings(modelBuilder);
        ConfigureTenantWhatsAppChannel(modelBuilder);
        ConfigureDocumentSendLease(modelBuilder);
        ConfigureCarrier(modelBuilder);
        ConfigurePdfSections(modelBuilder);
        ConfigurePdfPaymentAccount(modelBuilder);
        ConfigureOutboxProjection(modelBuilder);
        ConfigureInbox(modelBuilder);
        ConfigureDraftCatalogRefresh(modelBuilder);
    }

    // Spec 903 §3.2: la cola de borradores por actualizar. Los nombres van a mano porque DraftCatalogRefreshQueue los escribe en SQL.
    private static void ConfigureDraftCatalogRefresh(ModelBuilder modelBuilder)
    {
        var refresh = modelBuilder.Entity<DraftCatalogRefreshRow>();
        refresh.ToTable("draft_catalog_refreshes", "quotations");
        refresh.HasKey(value => value.QuotationId);
        refresh.Property(value => value.QuotationId).HasColumnName("quotation_id").ValueGeneratedNever();
        refresh.Property(value => value.TenantId).HasColumnName("tenant_id");
        refresh.Property(value => value.RequestedAt).HasColumnName("requested_at");
        refresh.Property(value => value.NextAttemptAt).HasColumnName("next_attempt_at");
        refresh.Property(value => value.Attempts).HasColumnName("attempts");
        refresh.HasIndex(value => value.NextAttemptAt).HasDatabaseName("IX_draft_catalog_refreshes_next_attempt_at");
        // Spec 917: por él DueSql salta de tenant en tenant y toma los primeros de cada uno.
        refresh.HasIndex(value => new { value.TenantId, value.NextAttemptAt, value.QuotationId })
            .HasDatabaseName("IX_draft_catalog_refreshes_tenant_due");
    }

    // Spec WMS T7 §5.6 (D-25): el inbox del primer consumidor de Quotations, con la forma del de Compras.
    private static void ConfigureInbox(ModelBuilder modelBuilder)
    {
        var inbox = modelBuilder.Entity<QuotationsInboxMessage>();
        inbox.ToTable("inbox_messages", "quotations");
        inbox.HasKey(value => new { value.Consumer, value.MessageId });
        inbox.Property(value => value.Consumer).HasColumnName("consumer").HasMaxLength(200);
        inbox.Property(value => value.MessageId).HasColumnName("message_id");
        inbox.Property(value => value.ProcessedAt).HasColumnName("processed_at");
        // Los nombres van a mano porque InboxClaims (BuildingBlocks) los escribe en SQL crudo.
        inbox.Property(value => value.ClaimedUntil).HasColumnName("claimed_until");
        inbox.Property(value => value.Attempts).HasColumnName("attempts").HasDefaultValue(1);
    }

    private static void ConfigureQuotation(ModelBuilder modelBuilder)
    {
        var quotation = modelBuilder.Entity<Quotation>();
        quotation.ToTable("quotations", "quotations", table =>
        {
            table.HasCheckConstraint("CK_quotations_freight_charge_mode", FreightChargeModeCheck);
            table.HasCheckConstraint("CK_quotations_kind", DocumentKindCheck);
            table.HasCheckConstraint(
                "CK_quotations_project_pricing_mode", "project_pricing_mode IN ('Global','PerPhase')");
            table.HasCheckConstraint(
                "CK_quotations_project_stage", "project_stage IN ('Estimating','Pricing','Ready')");
        });
        quotation.HasKey(value => value.Id);
        quotation.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new QuotationId(value))
            .ValueGeneratedNever();
        quotation.Property(value => value.TenantId).HasColumnName("tenant_id");
        quotation.Property(value => value.QuotationNumber)
            .HasColumnName("quotation_number")
            .HasMaxLength(Quotation.QuotationNumberMaxLength);
        quotation.Property(value => value.ClientId).HasColumnName("client_id");
        quotation.Property(value => value.AdvisorId)
            .HasColumnName("advisor_id")
            .HasConversion(id => id.Value, value => new MemberId(value));
        // Texto y no el entero por defecto de EF: una fila legible a simple vista en sql vale
        // mas que los bytes que ahorra un enum entero, mismo criterio que PriceScale.Restriction.
        quotation.Property(value => value.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(20);
        // Spec 2026-11-26 §5. El default de la base es el valor de todo documento de antes y de lo que inserte un pod viejo o un
        // INSERT crudo (expand/contract), y coincide con el default CLR: no hace falta sentinel.
        quotation.Property(value => value.Kind)
            .HasColumnName("kind")
            .HasConversion<string>()
            .HasDefaultValue(QuotationKind.Standard);
        // Tarjeta 756: el alcance con precio y su modo se retiraron. Las dos columnas quedan como propiedades sombra, sin
        // propiedad de dominio: EF no genera un DropColumn y conserva lo guardado, porque sólo escribe lo que se modifica.
        quotation.Property<string?>("ProjectScope")
            .HasColumnName("project_scope")
            .HasColumnType("jsonb");
        quotation.Property<string?>("ProjectPricingMode")
            .HasColumnName("project_pricing_mode");
        ConfigureProjectPlan(quotation);
        quotation.Property(value => value.GlobalScaleFloor)
            .HasColumnName("global_scale_floor");
        quotation.Property(value => value.CreatedAt).HasColumnName("created_at");
        quotation.Property(value => value.ValidUntil).HasColumnName("valid_until");
        // The ISO code as text (COP/USD/EUR): what the company bank account says and what anyone
        // reading the table expects. A plain string since spec 2026-10-08 D6 — no enum to convert.
        quotation.Property(value => value.Currency)
            .HasColumnName("currency")
            .HasMaxLength(3);
        quotation.Property(value => value.PaymentMethod)
            .HasColumnName("payment_method")
            .HasMaxLength(Quotation.PaymentMethodMaxLength);
        quotation.Property(value => value.Subtotal).HasColumnName("subtotal").HasPrecision(14, 2);
        quotation.Property(value => value.TaxPercentage)
            .HasColumnName("tax_percentage")
            .HasPrecision(5, 2);
        quotation.Property(value => value.TaxAmount).HasColumnName("tax_amount").HasPrecision(14, 2);
        quotation.Property(value => value.DiscountAmount)
            .HasColumnName("discount_amount")
            .HasPrecision(14, 2);
        quotation.Property(value => value.Total).HasColumnName("total").HasPrecision(14, 2);
        quotation.Property(value => value.BillingUsesBusinessName)
            .HasColumnName("billing_uses_business_name");
        quotation.Property(value => value.IsStorePickup)
            .HasColumnName("is_store_pickup");
        quotation.Property(value => value.IsRetail)
            .HasColumnName("is_retail");
        // La regla de redondeo con que se preció el documento (spec 2026-10-27 §4): dos columnas nulas, que
        // EF lee y escribe por el campo. Nulas = documento anterior a la regla. El modo viaja por nombre.
        quotation.Ignore(value => value.PriceRounding);
        quotation.Property<int?>("_priceRoundingDecimals")
            .HasColumnName("price_rounding_decimals")
            .HasColumnType("smallint");
        quotation.Property<PriceRoundingMode?>("_priceRoundingMode")
            .HasColumnName("price_rounding_mode")
            .HasConversion<string>()
            .HasMaxLength(16);
        quotation.Property(value => value.BillsToFinalConsumer)
            .HasColumnName("bills_to_final_consumer");
        // Plan impuestos por tipo P5: las dos columnas de la retención de antes quedan como propiedades sombra, sin
        // propiedad de dominio (la retención sale de quotation_withholdings). El modelo las conserva para que EF no
        // genere un DropColumn ahora y para que el binario viejo las siga leyendo durante el despliegue; el DEFAULT
        // hace que el INSERT nuevo, que no las nombra, no falle por NOT NULL. Las quita la migración de contrato.
        quotation.Property<bool>("customer_with_retention")
            .HasColumnName("customer_with_retention")
            .HasDefaultValue(false);
        quotation.Property(value => value.CustomerVatSurplus)
            .HasColumnName("customer_vat_surplus");
        quotation.Property<bool?>("party_with_retention")
            .HasColumnName("party_with_retention");
        quotation.Property(value => value.PartyVatSurplus)
            .HasColumnName("party_vat_surplus");
        quotation.Property(value => value.RetentionAmount)
            .HasColumnName("retention_amount")
            .HasPrecision(14, 2);
        quotation.Property(value => value.NetTotal).HasColumnName("net_total").HasPrecision(14, 2);
        quotation.Property(value => value.Notes).HasColumnName("notes").HasColumnType("text");
        quotation.Property(value => value.CreatedBy)
            .HasColumnName("created_by")
            .HasConversion(id => id.Value, value => new MemberId(value));
        quotation.Property(value => value.UpdatedBy)
            .HasColumnName("updated_by")
            .HasConversion(
                id => id.HasValue ? id.Value.Value : (Guid?)null,
                value => value.HasValue ? new MemberId(value.Value) : null);
        quotation.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        quotation.Property(value => value.SentAt).HasColumnName("sent_at");
        quotation.Property(value => value.DeletedAt).HasColumnName("deleted_at");
        quotation.Property(value => value.PdfFileId).HasColumnName("pdf_file_id");
        quotation.Property(value => value.Version)
            .HasColumnName("version")
            .IsConcurrencyToken();
        ConfigureFreight(quotation);

        // Owned y no tabla aparte: es a lo sumo una cuenta por cotizacion, y una tabla hija con
        // una fila como maximo solo agrega un JOIN. Las cuatro columnas viven en `quotations`.
        // IsRequired(false) en el owned entero: null es "todavia no eligio con que cuenta cobra",
        // el estado en que nace un borrador.
        quotation.OwnsOne(value => value.BillingAccount, billing =>
        {
            billing.Property(value => value.CompanyId).HasColumnName("billing_company_id");
            billing.Property(value => value.BankName)
                .HasColumnName("billing_bank_name")
                .HasMaxLength(QuotationBillingAccount.BankNameMaxLength);
            billing.Property(value => value.AccountNumber)
                .HasColumnName("billing_account_number")
                .HasMaxLength(QuotationBillingAccount.AccountNumberMaxLength);
            billing.Property(value => value.Currency)
                .HasColumnName("billing_account_currency")
                .HasMaxLength(QuotationBillingAccount.CurrencyLength);
            // Plan impuestos por tipo P1: el país de la empresa, congelado con la cuenta.
            billing.Property(value => value.Country)
                .HasColumnName("billing_company_country")
                .HasColumnType("char(2)")
                .HasMaxLength(QuotationBillingAccount.CountryLength);
            // Spec ReteICA por empresa §7.5: el municipio de la empresa, congelado con la cuenta. Sin FK.
            billing.Property(value => value.CityId).HasColumnName("billing_company_city_id");
            // Spec 2026-11-17 §5.2: el IVA de la empresa, congelado con la cuenta. Sale nullable porque el owned es
            // opcional; la migración lo rellena en true donde hay empresa, y EF siempre lo escribe (sin default). Se mapea
            // por StoredChargesVat (bool?), que lee NULL como true: un pod sin la columna (rollout o rollback) deja NULL en
            // una cotización con empresa, y el bool no se podía materializar desde ahí.
            billing.Ignore(value => value.ChargesVat);
            billing.Property<bool?>("StoredChargesVat").HasColumnName("billing_company_charges_vat");
            // Banco y número nulos es «empresa sin cuenta» (R3); se deriva, no se guarda.
            billing.Ignore(value => value.HasBankAccount);
        });
        quotation.Navigation(value => value.BillingAccount).IsRequired(false);
        // El municipio de la operación (spec ReteICA por empresa §7.5). Sin FK, como el municipio de las partes; sin
        // relleno (A8).
        quotation.Property(value => value.OperationCityId).HasColumnName("operation_city_id");

        quotation.Navigation(value => value.Items)
            .UsePropertyAccessMode(PropertyAccessMode.Field);
        quotation.Navigation(value => value.Parties)
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        // La foto de las tasas de retención (spec impuestos por tipo §7.5): tabla hija de la cotización, una fila por
        // tasa y fuente. Se derivan del agregado y no se persisten aparte.
        quotation.Ignore(value => value.CustomerWithholdings);
        quotation.Ignore(value => value.BillingWithholdings);
        quotation.Ignore(value => value.ActiveWithholdings);
        quotation.Ignore(value => value.AppliedWithholdings);
        quotation.Ignore(value => value.WithholdingVerdicts);
        quotation.OwnsMany(value => value.Withholdings, withholding =>
        {
            withholding.ToTable("quotation_withholdings", "quotations", table =>
                table.HasCheckConstraint("CK_quotation_withholdings_source", "source IN ('Customer','Billing')"));
            ConfigureWithholding<Quotation, QuotationId>(withholding, "PK_quotation_withholdings");
        });
        quotation.Navigation(value => value.Withholdings)
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        quotation.HasIndex(value => value.TenantId).HasDatabaseName("IX_quotations_tenant");
        quotation.HasIndex(value => value.ClientId).HasDatabaseName("IX_quotations_client");
        quotation.HasIndex(value => value.AdvisorId).HasDatabaseName("IX_quotations_advisor");
        quotation.HasIndex(value => value.Status).HasDatabaseName("IX_quotations_status");
        quotation.HasIndex(value => value.CreatedAt).HasDatabaseName("IX_quotations_created_at");
        // El keyset de la exportación (spec 2026-09-12, D8): tenant, fecha de alta y número
        // —único por tenant, el desempate—. Postgres recorre el btree en los dos sentidos, así que
        // sirve al ORDER BY descendente sin declararlo.
        quotation.HasIndex(value => new { value.TenantId, value.CreatedAt, value.QuotationNumber })
            .HasDatabaseName("IX_quotations_tenant_created_at_number");
        // La unicidad que promete el numero de cotizacion. Nombrado a proposito: la capa de
        // infraestructura discrimina la violacion de unicidad por nombre de indice, no solo por
        // SqlState -- la leccion de SDD-CT-06.
        quotation.HasIndex(value => new { value.TenantId, value.QuotationNumber })
            .IsUnique()
            .HasDatabaseName("IX_quotations_tenant_number");
        // La idempotencia del borrador que crea una integración (spec 2026-10-29 §8.3) y de la copia al duplicar una
        // cotización de proyecto (spec 794). Parcial, para que las cotizaciones sin clave no compitan entre sí;
        // QuotationsUnitOfWork lo traduce por nombre.
        quotation.Property(value => value.ExternalKey)
            .HasColumnName("external_key")
            .HasMaxLength(Quotation.ExternalKeyMaxLength);
        quotation.HasIndex(value => new { value.TenantId, value.ExternalKey })
            .IsUnique()
            .HasFilter("external_key IS NOT NULL")
            .HasDatabaseName("IX_quotations_tenant_external_key");
    }

    /// <summary>
    /// Una fila de la foto de retenciones (spec impuestos por tipo §7.5), la misma forma para cotización y pedido.
    /// Sin FK a <c>catalog.tax_rates</c>: la tasa puede editarse o borrarse y la foto no se mueve. La clave
    /// (documento, fuente, posición) la pone el código: sin <c>ValueGeneratedNever</c>, EF toma una fila nueva con la
    /// clave ya puesta en un documento rastreado como Modified (UPDATE de 0 filas → 412) en vez de Added (lección de
    /// <c>customer_tax_rates</c>).
    /// </summary>
    private static void ConfigureWithholding<TOwner, TDocumentId>(
        Microsoft.EntityFrameworkCore.Metadata.Builders.OwnedNavigationBuilder<TOwner, DocumentWithholding> withholding,
        string primaryKeyName)
        where TOwner : class
    {
        withholding.WithOwner().HasForeignKey("DocumentId");
        withholding.Property<TDocumentId>("DocumentId").HasColumnName("document_id").ValueGeneratedNever();
        withholding.Property(value => value.Source)
            .HasColumnName("source")
            .HasConversion<string>()
            .HasMaxLength(16)
            .ValueGeneratedNever();
        withholding.Property(value => value.Position).HasColumnName("position").ValueGeneratedNever();
        withholding.HasKey("DocumentId", nameof(DocumentWithholding.Source), nameof(DocumentWithholding.Position))
            .HasName(primaryKeyName);
        withholding.Property(value => value.TaxRateId).HasColumnName("tax_rate_id");
        withholding.Property(value => value.Name).HasColumnName("name").HasMaxLength(120);
        withholding.Property(value => value.Type).HasColumnName("type").HasMaxLength(32);
        withholding.Property(value => value.Country).HasColumnName("country").HasColumnType("char(2)").HasMaxLength(2);
        withholding.Property(value => value.Percentage).HasColumnName("percentage").HasPrecision(6, 3);
        withholding.Property(value => value.MinimumBase).HasColumnName("minimum_base").HasPrecision(14, 2);
        withholding.Property(value => value.MinimumBaseUnit).HasColumnName("minimum_base_unit").HasMaxLength(8);
        withholding.Property(value => value.TaxUnitValue).HasColumnName("tax_unit_value").HasPrecision(14, 2);
        // Spec retenciones por UVT §5.2: el año de la UVT congelada, para mostrarlo y avisar si quedó vieja.
        withholding.Property(value => value.TaxUnitYear).HasColumnName("tax_unit_year").HasColumnType("smallint");
        withholding.Property(value => value.BaseAmount).HasColumnName("base_amount").HasPrecision(14, 2);
        withholding.Property(value => value.Amount).HasColumnName("amount").HasPrecision(14, 2);
        // Plan P3: distingue «no aplica» de una tasa al 0 % que sí aplicó.
        withholding.Property(value => value.Applied).HasColumnName("applied");
        // Spec ReteICA por empresa §7.5: el municipio de una tasa municipal (null en las nacionales) y el porcentaje del
        // catálogo al congelar; `percentage` es el efectivo. Las filas anteriores se rellenan con su `percentage`.
        withholding.Property(value => value.CityId).HasColumnName("city_id");
        withholding.Property(value => value.CatalogPercentage).HasColumnName("catalog_percentage").HasPrecision(6, 3);
        // Spec 2026-11-18 §4.2: el alcance congelado, por nombre. Las filas de antes quedan All y su total no cambia; el
        // default coincide con el CLR, así que no hace falta sentinel.
        withholding.Property(value => value.AppliesTo)
            .HasColumnName("applies_to")
            .HasConversion<string>()
            .HasDefaultValue(WithholdingScope.All);
        withholding.Ignore(value => value.Overridden);
        withholding.Ignore(value => value.Rate);
    }

    private const string FreightChargeModeCheck =
        "freight_charge_mode IS NULL OR freight_charge_mode IN ('Charged','OnDelivery','Free')";

    /// <summary>
    /// El envío de cotización y pedido (spec 2026-10-17): las mismas ocho columnas en los dos. Los
    /// montos, el porcentaje y el recaudo son NOT NULL con default —las filas anteriores quedan "sin
    /// envío" y su total no cambia—; la transportadora y el modo, nulos. `carrier_id` no tiene FK:
    /// el documento guarda además el nombre (`carrier_name`) como foto, y una transportadora puede
    /// desactivarse sin tocar lo ya emitido. `ProductsTotal`, `ShippingDetails` y `PaymentMode` se derivan y
    /// no se persisten.
    /// </summary>
    private static void ConfigureFreight<TDocument>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<TDocument> document)
        where TDocument : class
    {
        document.Property<Guid?>("CarrierId").HasColumnName("carrier_id");
        document.Property<string?>("CarrierName").HasColumnName("carrier_name").HasMaxLength(CarrierName.MaxLength);
        document.Property<FreightChargeMode?>("FreightChargeMode")
            .HasColumnName("freight_charge_mode")
            .HasConversion<string>()
            .HasMaxLength(16);
        document.Property<decimal>("FreightAmount")
            .HasColumnName("freight_amount")
            .HasPrecision(14, 2)
            .HasDefaultValue(0m);
        document.Property<int>("FreightTaxPercentage")
            .HasColumnName("freight_tax_percentage")
            .HasDefaultValue(0);
        document.Property<decimal>("FreightSubtotal")
            .HasColumnName("freight_subtotal")
            .HasPrecision(14, 2)
            .HasDefaultValue(0m);
        document.Property<decimal>("FreightTaxAmount")
            .HasColumnName("freight_tax_amount")
            .HasPrecision(14, 2)
            .HasDefaultValue(0m);
        document.Property<bool>("CashOnDelivery")
            .HasColumnName("cash_on_delivery")
            .HasDefaultValue(false);
        document.Ignore("ProductsTotal");
        document.Ignore("ShippingDetails");
        // El medio de pago (spec 2026-12-05) se calcula sobre cash_on_delivery (D-3): sin columna propia.
        document.Ignore("PaymentMode");
    }

    private const string DocumentKindCheck = "kind IN ('Standard','Project')";

    // El plan, el precio y la aprobación viajan enteros y con las enums por nombre. Los derivados (total, completitud) no se
    // guardan. Un solo serializador para las columnas jsonb del proyecto.
    private static readonly JsonSerializerOptions ProjectJson =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    // Mapeo común de una columna jsonb del proyecto: el valor viaja como JSON (nulo es nulo) y el comparador también va por el
    // JSON, porque son records con listas y la igualdad por referencia no vería un cambio dentro de ellas. Es el patrón de
    // RelocationProposalModel.Jsonb de Wms, para propiedades nulas.
    private static PropertyBuilder<T?> Jsonb<T>(PropertyBuilder<T?> property)
        where T : class =>
        property
            .HasColumnType("jsonb")
            .HasConversion(
                new ValueConverter<T?, string?>(
                    value => value == null ? null : JsonSerializer.Serialize(value, ProjectJson),
                    json => json == null ? null : JsonSerializer.Deserialize<T>(json, ProjectJson)),
                new ValueComparer<T?>(
                    (left, right) => JsonSerializer.Serialize(left, ProjectJson)
                        == JsonSerializer.Serialize(right, ProjectJson),
                    value => JsonSerializer.Serialize(value, ProjectJson).GetHashCode(StringComparison.Ordinal),
                    value => value == null
                        ? null
                        : JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, ProjectJson), ProjectJson)));

    // Spec 2026-12-15 §2: el plan de una cotización de proyecto con alcance en horas. Foto jsonb (cabecera, etapa y alcance,
    // enums por nombre) con tres espejos que sólo escribe el agregado: project_stage (discriminador y filtro, con CHECK),
    // project_name (búsqueda y fila) y project_estimator_id (sonda de usuarios). Todas nulas y sin default: una cotización
    // de antes, y lo que escriba un pod viejo, no tiene plan. El comparador va por el JSON.
    private static void ConfigureProjectPlan(EntityTypeBuilder<Quotation> quotation)
    {
        Jsonb(quotation.Property(value => value.ProjectPlan).HasColumnName("project_plan"));
        // Spec 2026-12-15 de precio, D-1: el precio del líder va en su propia columna jsonb, nula y sin default, y no dentro de
        // project_plan: un pod de la rebanada anterior que reescriba el plan no puede perderlo. Mismo conversor y comparador por JSON.
        Jsonb(quotation.Property(value => value.ProjectPricing).HasColumnName("project_plan_pricing"));
        // Spec 2026-12-15 de aprobación: la aprobación a mano (fecha, medio, fases aceptadas y los hitos congelados) va en su propia
        // columna jsonb, nula y sin default, por el mismo motivo que el precio: ReassignEstimator reescribe project_plan «en cualquier
        // estado», y un pod anterior que lo haga sobre una aprobada perdería la aprobación si viviera dentro del plan. Una columna que
        // el pod viejo no mapea, EF no la toca al guardar. Mismo conversor y comparador por JSON.
        Jsonb(quotation.Property(value => value.ProjectApproval).HasColumnName("project_approval"));
        // Spec 792: la respuesta del cliente desde el enlace, en su propia columna por el mismo motivo que la aprobación: un pod
        // anterior que reescriba el plan no la pierde, y al estar en la cotización compite por su versión con la aprobación a mano.
        Jsonb(quotation.Property(value => value.ProjectClientResponse).HasColumnName("project_client_response"));
        quotation.Property(value => value.ProjectStage)
            .HasColumnName("project_stage")
            .HasConversion<string>();
        quotation.Property(value => value.ProjectName)
            .HasColumnName("project_name")
            .HasMaxLength(ProjectPlanLimits.NameMaxLength);
        quotation.Property(value => value.ProjectEstimatorId)
            .HasColumnName("project_estimator_id")
            .HasConversion(
                id => id.HasValue ? id.Value.Value : (Guid?)null,
                value => value.HasValue ? new MemberId(value.Value) : null);
        // Espejo de ProjectPlan.EstimationTaskId (spec 2026-12-15 §2): el consumidor de Soporte busca la cotización por la
        // tarea. Nula y sin default; el índice único parcial impide que dos cotizaciones compartan tarea.
        quotation.Property(value => value.ProjectEstimationTaskId).HasColumnName("project_estimation_task_id");
        quotation.HasIndex(value => new { value.TenantId, value.ProjectEstimationTaskId })
            .IsUnique()
            .HasFilter("project_estimation_task_id IS NOT NULL")
            .HasDatabaseName("IX_quotations_tenant_estimation_task");
        // Spec 777: la lista ordena por la fecha prometida, que sólo vive dentro del jsonb. La calcula la base, así que también queda
        // bien lo que escriba un pod anterior. Es text porque pasar a date no es inmutable en Postgres, y el formato yyyy-MM-dd ordena
        // igual que la fecha. Lee `promisedOn` por nombre: renombrarlo en ProjectPlan apaga este orden sin error.
        quotation.Property<string?>(QuotationProjectPromisedOn)
            .HasColumnName("project_promised_on")
            .HasComputedColumnSql("project_plan ->> 'promisedOn'", stored: true);
        quotation.Ignore(value => value.HasProjectPlan);
        quotation.Ignore(value => value.PdfHidesItems);
    }

    // Spec 2026-11-18 §3.4: tipo y unidad de la línea, por nombre, text not null. El default de la base es el valor de
    // toda línea de antes y de lo que escriba un pod viejo durante el rollout (expand/contract), y coincide con el
    // default CLR: no hace falta sentinel. Igual en quotation_items y order_items.
    private static void ConfigureLineKind(
        PropertyBuilder<ProductKind> kind, PropertyBuilder<SalesUnit> salesUnit)
    {
        kind.HasColumnName("kind").HasConversion<string>().HasDefaultValue(ProductKind.Physical);
        salesUnit.HasColumnName("sales_unit").HasConversion<string>().HasDefaultValue(SalesUnit.Unit);
    }

    private static void ConfigureQuotationItem(ModelBuilder modelBuilder)
    {
        var item = modelBuilder.Entity<QuotationItem>();
        item.ToTable("quotation_items", "quotations");
        item.HasKey(value => value.Id);
        item.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new QuotationItemId(value))
            .ValueGeneratedNever();
        item.Property(value => value.QuotationId)
            .HasColumnName("quotation_id")
            .HasConversion(id => id.Value, value => new QuotationId(value));
        // La variante que vende la línea (spec 2026-10-20 §4). Sin FK, igual que product_id: este
        // módulo no referencia las tablas de Catalog. NOT NULL desde AddVariantToLines, que rellenó
        // las líneas viejas con product_id (la variante por defecto nació con el id del producto).
        item.Property(value => value.VariantId).HasColumnName("variant_id");
        item.Property(value => value.ProductId).HasColumnName("product_id");
        // Nulas: un borrador y las líneas enviadas antes de la columna leen el producto en vivo.
        item.Property(value => value.ProductCode)
            .HasColumnName("product_code")
            .HasMaxLength(QuotationProductSnapshot.CodeMaxLength);
        item.Property(value => value.ProductName)
            .HasColumnName("product_name")
            .HasMaxLength(QuotationProductSnapshot.NameMaxLength);
        ConfigureLineKind(item.Property(value => value.Kind), item.Property(value => value.SalesUnit));
        item.Property(value => value.Quantity).HasColumnName("quantity").HasPrecision(10, 2);
        item.Property(value => value.UnitPrice).HasColumnName("unit_price").HasPrecision(14, 2);
        // Texto y no entero, igual que QuotationHistoryEventType: sumar un valor al enum no va a
        // necesitar migración.
        item.Property(value => value.DiscountOrigin)
            .HasColumnName("discount_origin")
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();
        item.Property(value => value.DiscountPercentage)
            .HasColumnName("discount_percentage")
            .HasPrecision(5, 2);
        item.Property(value => value.DiscountAmount)
            .HasColumnName("discount_amount")
            .HasPrecision(14, 2);
        item.Property(value => value.Subtotal).HasColumnName("subtotal").HasPrecision(14, 2);
        item.Property(value => value.TaxPercentage).HasColumnName("tax_percentage");
        // Spec 2026-11-17 (R1): la tasa del producto; tax_percentage es la efectiva. Null en filas anteriores, sin relleno.
        item.Property(value => value.ProductTaxPercentage).HasColumnName("product_tax_percentage");
        item.Property(value => value.TaxAmount).HasColumnName("tax_amount").HasPrecision(14, 2);
        item.Property(value => value.Position).HasColumnName("position");
        item.Property(value => value.CreatedAt).HasColumnName("created_at");
        item.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        item.HasIndex(value => value.QuotationId).HasDatabaseName("IX_quotation_items_quotation");
        // Para «¿está en uso esta variante?» de Catalog (CatalogVariantUsageChecker en Bootstrapper),
        // que corre en cada GET y PUT de producto con `variant_id = ANY(@ids)`: sin índice, cada
        // detalle de producto recorre todas las líneas de todos los tenants.
        item.HasIndex(value => value.VariantId).HasDatabaseName("IX_quotation_items_variant");

        // CASCADE: una linea no tiene sentido sin su cotizacion -- no es catalogo compartido, es
        // parte del mismo agregado. Mismo criterio que PriceScale -> Product en Catalog.
        item.HasOne<Quotation>()
            .WithMany(quotation => quotation.Items)
            .HasForeignKey(value => value.QuotationId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    private static void ConfigureQuotationParty(ModelBuilder modelBuilder)
    {
        var party = modelBuilder.Entity<QuotationParty>();
        party.ToTable("quotation_parties", "quotations");
        party.HasKey(value => value.Id);
        party.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new QuotationPartyId(value))
            .ValueGeneratedNever();
        party.Property(value => value.QuotationId)
            .HasColumnName("quotation_id")
            .HasConversion(id => id.Value, value => new QuotationId(value));
        party.Property(value => value.Role)
            .HasColumnName("role")
            .HasConversion<string>()
            .HasMaxLength(20);
        party.Property(value => value.Name)
            .HasColumnName("name")
            .HasMaxLength(QuotationPartyDetails.NameMaxLength);
        // Nullable en la base aunque el dominio la exija con nombre propio: las filas anteriores a
        // la columna no la tienen, y la regla es de escritura (ver Quotation.EnsureBillingIsConsistent).
        party.Property(value => value.IdentificationNumber)
            .HasColumnName("identification_number")
            .HasMaxLength(QuotationPartyDetails.IdentificationNumberMaxLength);
        // Nullable también en la base: la fila sin tipo es la de antes de la columna, y se lee igual
        // (spec 2026-10-26, sin backfill). Guardados como texto para que el valor se lea en la base.
        party.Property(value => value.PersonType)
            .HasColumnName("person_type")
            .HasConversion<string>()
            .HasMaxLength(16);
        party.Property(value => value.IdentificationType)
            .HasColumnName("identification_type")
            .HasConversion<string>()
            .HasMaxLength(16);
        party.Property(value => value.Phone)
            .HasColumnName("phone")
            .HasMaxLength(QuotationPartyDetails.PhoneMaxLength);
        party.Property(value => value.Email)
            .HasColumnName("email")
            .HasMaxLength(QuotationPartyDetails.EmailMaxLength);
        party.Property(value => value.Address)
            .HasColumnName("address")
            .HasMaxLength(QuotationPartyDetails.AddressMaxLength);
        party.Property(value => value.DepartmentId).HasColumnName("department_id");
        party.Property(value => value.CityId).HasColumnName("city_id");

        // En el envío, null es Colombia; en la facturación se guarda CO literal y null es lo viejo o «sin país» (spec 2026-11-27,
        // sin migración). Ninguna fila existente se reescribe (spec de la tienda pública, Task 1B).
        party.Property(value => value.Country).HasColumnName("country").HasMaxLength(QuotationPartyDetails.CountryLength);
        party.Property(value => value.CityName).HasColumnName("city_name").HasMaxLength(QuotationPartyDetails.CityNameMaxLength);
        party.Property(value => value.RegionId).HasColumnName("region_id");
        party.Property(value => value.PostalCode)
            .HasColumnName("postal_code")
            .HasMaxLength(QuotationPartyDetails.PostalCodeMaxLength);

        // Una parte por rol y por cotizacion: es lo que hace que "sin fila = usa los datos del
        // cliente" sea una regla y no una convencion. Nombrado, como el numero de cotizacion:
        // la infraestructura discrimina la violacion de unicidad por nombre de indice.
        party.HasIndex(value => new { value.QuotationId, value.Role })
            .IsUnique()
            .HasDatabaseName("IX_quotation_parties_quotation_role");

        // CASCADE: una parte no tiene sentido sin su cotizacion -- mismo criterio que la linea.
        party.HasOne<Quotation>()
            .WithMany(quotation => quotation.Parties)
            .HasForeignKey(value => value.QuotationId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    private static void ConfigureQuotationHistoryEntry(ModelBuilder modelBuilder)
    {
        var entry = modelBuilder.Entity<QuotationHistoryEntry>();
        entry.ToTable("quotation_history", "quotations");
        entry.HasKey(value => value.Id);
        entry.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new QuotationHistoryEntryId(value))
            .ValueGeneratedNever();
        entry.Property(value => value.QuotationId)
            .HasColumnName("quotation_id")
            .HasConversion(id => id.Value, value => new QuotationId(value));
        entry.Property(value => value.EventType)
            .HasColumnName("event_type")
            .HasConversion<string>()
            .HasMaxLength(50);
        entry.Property(value => value.EventAt).HasColumnName("event_at");
        // Nullable: el evento Expired (US-19) lo dispara un job programado, no una persona.
        entry.Property(value => value.MemberId)
            .HasColumnName("member_id")
            .HasConversion(
                id => id.HasValue ? id.Value.Value : (Guid?)null,
                value => value.HasValue ? new MemberId(value.Value) : null);
        entry.Property(value => value.Details).HasColumnName("details").HasMaxLength(QuotationHistoryEntry.DetailsMaxLength);
        entry.Property(value => value.CreatedAt).HasColumnName("created_at");

        entry.HasIndex(value => new { value.QuotationId, value.EventAt })
            .HasDatabaseName("IX_quotation_history_quotation_event_at");

        // No hijo del agregado Quotation (ver comentario en el dominio): igual CASCADE, porque
        // el historial de una cotizacion borrada no tiene a que aferrarse.
        entry.HasOne<Quotation>()
            .WithMany()
            .HasForeignKey(value => value.QuotationId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    // Spec 2026-12-15 §2 (D-14): los comentarios del hilo de una cotización con plan y sus archivos, dos tablas que sólo se insertan
    // (calco de ConfigureTicketNote de Soporte). La cotización los lleva en cascada; el autor es una referencia blanda a una
    // membresía (la sonda de usuarios lo cubre, QuotationUserReferenceProbe). El archivo es una referencia blanda a
    // storage.file_resources (otro esquema, sin FK): guarda la foto del nombre, el tipo y el tamaño, y un único sobre file_id impide
    // que un archivo esté en dos comentarios (QuotationsUnitOfWork lo traduce por nombre de índice).
    internal const string CommentFileIndex = "IX_project_quotation_comment_files_file";

    private static void ConfigureProjectQuotationComment(ModelBuilder modelBuilder)
    {
        var comment = modelBuilder.Entity<ProjectQuotationComment>();
        comment.ToTable("project_quotation_comments", "quotations");
        comment.HasKey(value => value.Id).HasName("PK_project_quotation_comments");
        comment.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        comment.Property(value => value.TenantId).HasColumnName("tenant_id");
        comment.Property(value => value.QuotationId)
            .HasColumnName("quotation_id")
            .HasConversion(id => id.Value, value => new QuotationId(value));
        comment.Property(value => value.AuthorMemberId).HasColumnName("author_member_id");
        comment.Property(value => value.Text).HasColumnName("text").HasMaxLength(ProjectPlanLimits.CommentTextMaxLength);
        comment.Property(value => value.CreatedAt).HasColumnName("created_at");
        comment.HasOne<Quotation>()
            .WithMany()
            .HasForeignKey(value => value.QuotationId)
            .OnDelete(DeleteBehavior.Cascade);
        comment.HasMany(value => value.Files)
            .WithOne()
            .HasForeignKey(file => file.CommentId)
            .OnDelete(DeleteBehavior.Cascade);
        comment.Navigation(value => value.Files).UsePropertyAccessMode(PropertyAccessMode.Field);
        comment.HasIndex(value => new { value.TenantId, value.QuotationId, value.CreatedAt, value.Id })
            .IsDescending(false, false, true, true)
            .HasDatabaseName("IX_project_quotation_comments_tenant_quotation_created");
        // Para QuotationUserReferenceProbe, que busca sólo por la membresía.
        comment.HasIndex(value => value.AuthorMemberId).HasDatabaseName("IX_project_quotation_comments_author");

        var file = modelBuilder.Entity<ProjectQuotationCommentFile>();
        file.ToTable("project_quotation_comment_files", "quotations", table =>
        {
            table.HasCheckConstraint("CK_project_quotation_comment_files_size", "size_bytes > 0");
            table.HasCheckConstraint(
                "CK_project_quotation_comment_files_position",
                $"position BETWEEN 0 AND {ProjectPlanLimits.CommentMaxFiles - 1}");
        });
        file.HasKey(value => new { value.CommentId, value.FileId });
        file.Property(value => value.CommentId).HasColumnName("comment_id");
        file.Property(value => value.FileId).HasColumnName("file_id");
        file.Property(value => value.Position).HasColumnName("position");
        file.Property(value => value.FileName)
            .HasColumnName("file_name")
            .HasMaxLength(ProjectCommentAttachmentRules.NameMaxLength);
        file.Property(value => value.MimeType)
            .HasColumnName("mime_type")
            .HasMaxLength(ProjectCommentAttachmentRules.MimeTypeMaxLength);
        file.Property(value => value.SizeBytes).HasColumnName("size_bytes");
        file.HasIndex(value => value.FileId).IsUnique().HasDatabaseName(CommentFileIndex);
    }

    // Spec 2026-12-15 de envío, D-9: el enlace de aprobación guarda sólo el hash del token; sin columna de IP ni de navegador.
    private static void ConfigureProjectApprovalLink(ModelBuilder modelBuilder)
    {
        var link = modelBuilder.Entity<ProjectApprovalLink>();
        link.ToTable("project_approval_links", "quotations");
        link.HasKey(value => value.Id).HasName("PK_project_approval_links");
        link.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        link.Property(value => value.TenantId).HasColumnName("tenant_id");
        link.Property(value => value.QuotationId)
            .HasColumnName("quotation_id")
            .HasConversion(id => id.Value, value => new QuotationId(value));
        link.Property(value => value.TokenHash).HasColumnName("token_hash");
        link.Property(value => value.QuotationVersion).HasColumnName("quotation_version");
        link.Property(value => value.CreatedAt).HasColumnName("created_at");
        link.Property(value => value.RevokedAt).HasColumnName("revoked_at");
        link.Property(value => value.ApprovedAt).HasColumnName("approved_at");
        // Default en la base (spec 813): un pod viejo inserta enlaces sin nombrar la columna.
        link.Property(value => value.ChangeRequestCount).HasColumnName("change_request_count").HasDefaultValue(0);
        // Las aperturas y el seguimiento (spec 796). follow_up nace en false en la base: ni las filas de antes ni las que inserte un
        // pod viejo se avisan.
        link.Property(value => value.FirstViewedAt).HasColumnName("first_viewed_at");
        link.Property(value => value.LastViewedAt).HasColumnName("last_viewed_at");
        link.Property(value => value.FollowUp).HasColumnName("follow_up").HasDefaultValue(false);
        link.Property(value => value.AwaitingReplyNotifiedAt).HasColumnName("awaiting_reply_notified_at");
        link.Property(value => value.ExpiringNotifiedAt).HasColumnName("expiring_notified_at");
        link.HasIndex(value => new { value.TenantId, value.Id })
            .HasDatabaseName("IX_project_approval_links_follow_up")
            .HasFilter("follow_up AND revoked_at IS NULL AND approved_at IS NULL");
        link.HasOne<Quotation>()
            .WithMany()
            .HasForeignKey(value => value.QuotationId)
            .OnDelete(DeleteBehavior.Cascade);
        link.HasIndex(value => value.TokenHash).IsUnique().HasDatabaseName("IX_project_approval_links_token_hash");
        link.HasIndex(value => new { value.TenantId, value.QuotationId })
            .HasDatabaseName("IX_project_approval_links_tenant_quotation");
    }

    /// <summary>
    /// El PDF generado de una cotizacion, una fila por cotizacion: la clave primaria es el
    /// propio `quotation_id`. Regenerar pisa la fila, y el objeto anterior queda huerfano en el
    /// bucket, donde lo limpia la regla de lifecycle.
    /// </summary>
    private static void ConfigureQuotationPdf(ModelBuilder modelBuilder)
    {
        var pdf = modelBuilder.Entity<QuotationPdf>();
        pdf.ToTable("quotation_pdfs", "quotations");
        pdf.HasKey(value => value.QuotationId);
        pdf.Property(value => value.QuotationId)
            .HasColumnName("quotation_id")
            .HasConversion(id => id.Value, value => new QuotationId(value))
            .ValueGeneratedNever();
        pdf.Property(value => value.TenantId).HasColumnName("tenant_id");
        pdf.Property(value => value.StorageKey)
            .HasColumnName("storage_key")
            .HasMaxLength(500)
            .IsRequired();
        pdf.Property(value => value.QuotationVersion).HasColumnName("quotation_version");
        pdf.Property(value => value.LogoFileId).HasColumnName("logo_file_id");
        pdf.Property(value => value.NumberFormat).HasColumnName("number_format").HasMaxLength(16);
        // Sin largo máximo: es un SHA-256 en hex (64), y una fila vieja la deja en NULL, que es lo que la vence (spec 2026-11-16 §5.4).
        pdf.Property(value => value.ContentFingerprint).HasColumnName("content_fingerprint");
        pdf.Property(value => value.GeneratedAt).HasColumnName("generated_at");

        // El tenant no es parte de la clave --la cotizacion ya es unica-- pero toda consulta de
        // este modulo filtra por el, y sin indice la de exportar haria un scan.
        pdf.HasIndex(value => value.TenantId).HasDatabaseName("IX_quotation_pdfs_tenant");

        // CASCADE, igual que el historial: un PDF sin su cotizacion no le sirve a nadie.
        pdf.HasOne<Quotation>()
            .WithMany()
            .HasForeignKey(value => value.QuotationId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    /// <summary>
    /// El consecutivo del numero de cotizacion, una fila por (tenant, año). Mismo criterio que
    /// CustomerCucCounter: una fila por clave evita que dos altas concurrentes lean el mismo
    /// maximo y choquen contra el indice unico con un 500 inaccionable.
    /// </summary>
    private static void ConfigureQuotationNumberCounter(ModelBuilder modelBuilder)
    {
        var counter = modelBuilder.Entity<QuotationNumberCounter>();
        counter.ToTable("quotation_number_counters", "quotations");
        counter.HasKey(value => new { value.TenantId, value.Year });
        counter.Property(value => value.TenantId).HasColumnName("tenant_id");
        counter.Property(value => value.Year).HasColumnName("year");
        counter.Property(value => value.NextValue).HasColumnName("next_value");
    }

    /// <summary>
    /// El formato del número por (tenant, tipo de documento), spec 2026-09-17. Los tres rangos van
    /// como CHECK además de en <c>DocumentNumberFormat.Create</c>: la tabla se escribe con SQL a
    /// mano, y el CHECK es la única red que no depende de quién corra ese SQL. Los nombres de las
    /// restricciones se escriben completos porque EF los usa literales.
    /// </summary>
    private static void ConfigureDocumentNumberingFormat(ModelBuilder modelBuilder)
    {
        var format = modelBuilder.Entity<DocumentNumberingFormat>();
        format.ToTable("document_numbering_formats", "quotations", table =>
        {
            table.HasCheckConstraint(
                "CK_document_numbering_formats_document_type",
                "document_type IN ('order', 'quotation')");
            table.HasCheckConstraint(
                "CK_document_numbering_formats_prefix",
                "prefix ~ '^[A-Za-z0-9-]{0,10}$'");
            table.HasCheckConstraint(
                "CK_document_numbering_formats_year_separator",
                "year_separator IN ('', '-', '/')");
            table.HasCheckConstraint(
                "CK_document_numbering_formats_min_digits",
                "min_digits BETWEEN 1 AND 10");
        });
        format.HasKey(value => new { value.TenantId, value.DocumentType });
        format.Property(value => value.TenantId).HasColumnName("tenant_id");
        format.Property(value => value.DocumentType).HasColumnName("document_type").HasMaxLength(20);
        format.Property(value => value.Prefix).HasColumnName("prefix").HasMaxLength(10);
        format.Property(value => value.IncludeYear).HasColumnName("include_year");
        format.Property(value => value.YearSeparator).HasColumnName("year_separator").HasMaxLength(1);
        format.Property(value => value.MinDigits).HasColumnName("min_digits");
    }

    private static void ConfigureOrder(ModelBuilder modelBuilder)
    {
        var order = modelBuilder.Entity<Order>();
        order.ToTable("orders", "quotations", table =>
        {
            // Mayorista fase 3: 'Wholesale' es el pedido que crea la orden de compra de un distribuidor vinculado.
            table.HasCheckConstraint("CK_orders_source", "source IN ('Quotation','Manual','Shopify','Store','Wholesale')");
            table.HasCheckConstraint("CK_orders_freight_charge_mode", FreightChargeModeCheck);
            table.HasCheckConstraint("CK_orders_kind", DocumentKindCheck);
        });
        // Tarjeta 756: el pedido ya no tiene tipo ni alcance. Las dos columnas quedan como propiedades sombra, sin propiedad de
        // dominio: EF no genera un DropColumn, un pod viejo las sigue leyendo y el DEFAULT cubre el NOT NULL de kind, que el
        // INSERT nuevo no nombra. Ninguna migración las quita sin la decisión del owner.
        order.Property<string>("Kind")
            .HasColumnName("kind")
            .IsRequired()
            .HasDefaultValue("Standard");
        order.Property<string?>("ProjectScope")
            .HasColumnName("project_scope")
            .HasColumnType("jsonb");
        order.HasKey(value => value.Id);
        order.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new OrderId(value))
            .ValueGeneratedNever();
        order.Property(value => value.TenantId).HasColumnName("tenant_id");
        order.Property(value => value.OrderNumber)
            .HasColumnName("order_number")
            .HasMaxLength(Order.OrderNumberMaxLength);
        // Spec 2026-10-15 §4.1: opcional. Un pedido manual o externo no tiene cotización.
        order.Property(value => value.QuotationId)
            .HasColumnName("quotation_id")
            .HasConversion(
                id => id.HasValue ? id.Value.Value : (Guid?)null,
                value => value.HasValue ? new QuotationId(value.Value) : null);
        order.Property(value => value.BuyerAccountId).HasColumnName("buyer_account_id");
        // Spec 2026-11-15 §3.3: el enlace por correo al iniciar sesión la lee por nombre en SQL crudo.
        order.Property(value => value.BuyerAccountSetByMember).HasColumnName("buyer_account_set_by_member");
        order.Property(value => value.Source)
            .HasColumnName("source")
            .HasConversion<string>()
            .HasMaxLength(20);
        order.Property(value => value.ExternalReference)
            .HasColumnName("external_reference")
            .HasMaxLength(Order.ExternalReferenceMaxLength);
        order.Property(value => value.ExternalKey)
            .HasColumnName("external_key")
            .HasMaxLength(Order.ExternalKeyMaxLength);
        order.Property(value => value.ExternalShippingTitle)
            .HasColumnName("external_shipping_title")
            .HasMaxLength(Order.ExternalShippingTitleMaxLength);
        // Spec 2026-12-05 §3.1: nullable; sólo la escribe la creación de un pedido externo, en forma canónica.
        order.Property(value => value.BrowserIp)
            .HasColumnName("browser_ip")
            .HasMaxLength(Order.BrowserIpMaxLength);
        order.Property(value => value.ClientId).HasColumnName("client_id");
        order.Property(value => value.AdvisorId)
            .HasColumnName("advisor_id")
            .HasConversion(id => id.Value, value => new MemberId(value));
        order.Property(value => value.Currency).HasColumnName("currency").HasMaxLength(3);
        order.Property(value => value.PaymentMethod)
            .HasColumnName("payment_method")
            .HasMaxLength(Order.PaymentMethodMaxLength);
        order.Property(value => value.IsRetail).HasColumnName("is_retail");
        // La regla de redondeo con que se preció el documento (spec 2026-10-27 §4): dos columnas nulas, que
        // EF lee y escribe por el campo. Nulas = documento anterior a la regla. El modo viaja por nombre.
        order.Ignore(value => value.PriceRounding);
        order.Property<int?>("_priceRoundingDecimals")
            .HasColumnName("price_rounding_decimals")
            .HasColumnType("smallint");
        order.Property<PriceRoundingMode?>("_priceRoundingMode")
            .HasColumnName("price_rounding_mode")
            .HasConversion<string>()
            .HasMaxLength(16);
        order.Property(value => value.GlobalScaleFloor).HasColumnName("global_scale_floor");
        order.Property(value => value.BillingUsesBusinessName).HasColumnName("billing_uses_business_name");
        order.Property(value => value.IsStorePickup).HasColumnName("is_store_pickup");
        order.Property(value => value.BillsToFinalConsumer).HasColumnName("bills_to_final_consumer");
        // Plan impuestos por tipo P5, igual que en la cotización: las dos columnas de la retención de antes quedan como
        // propiedades sombra (la retención sale de order_withholdings), con DEFAULT para que el INSERT nuevo no falle
        // por NOT NULL. Las quita la migración de contrato.
        order.Property<bool?>("party_with_retention").HasColumnName("party_with_retention");
        order.Property(value => value.PartyVatSurplus).HasColumnName("party_vat_surplus");
        order.Property<bool>("customer_with_retention")
            .HasColumnName("customer_with_retention")
            .HasDefaultValue(false);
        order.Property(value => value.CustomerVatSurplus).HasColumnName("customer_vat_surplus");
        order.Property(value => value.Subtotal).HasColumnName("subtotal").HasPrecision(14, 2);
        order.Property(value => value.TaxPercentage).HasColumnName("tax_percentage").HasPrecision(5, 2);
        order.Property(value => value.TaxAmount).HasColumnName("tax_amount").HasPrecision(14, 2);
        order.Property(value => value.DiscountAmount).HasColumnName("discount_amount").HasPrecision(14, 2);
        order.Property(value => value.Total).HasColumnName("total").HasPrecision(14, 2);
        order.Property(value => value.RetentionAmount).HasColumnName("retention_amount").HasPrecision(14, 2);
        order.Property(value => value.NetTotal).HasColumnName("net_total").HasPrecision(14, 2);
        order.OwnsOne(value => value.BillingAccount, billing =>
        {
            billing.Property(value => value.CompanyId).HasColumnName("billing_company_id");
            billing.Property(value => value.BankName)
                .HasColumnName("billing_bank_name")
                .HasMaxLength(QuotationBillingAccount.BankNameMaxLength);
            billing.Property(value => value.AccountNumber)
                .HasColumnName("billing_account_number")
                .HasMaxLength(QuotationBillingAccount.AccountNumberMaxLength);
            billing.Property(value => value.Currency)
                .HasColumnName("billing_account_currency")
                .HasMaxLength(QuotationBillingAccount.CurrencyLength);
            // Plan impuestos por tipo P1: el país de la empresa, congelado con la cuenta.
            billing.Property(value => value.Country)
                .HasColumnName("billing_company_country")
                .HasColumnType("char(2)")
                .HasMaxLength(QuotationBillingAccount.CountryLength);
            // Spec ReteICA por empresa §7.5: el municipio de la empresa, congelado con la cuenta. Sin FK.
            billing.Property(value => value.CityId).HasColumnName("billing_company_city_id");
            // Spec 2026-11-17 §5.2: el IVA de la empresa, congelado con la cuenta. Default true para los pedidos que ya
            // existen; el sentinel hace que EF escriba el false en vez de omitirlo (precedente: stores.show_prices).
            billing.Property(value => value.ChargesVat)
                .HasColumnName("billing_company_charges_vat")
                .HasDefaultValue(true)
                .HasSentinel(true);
            // Banco y número nulos es «empresa sin cuenta» (R3); se deriva, no se guarda.
            billing.Ignore(value => value.HasBankAccount);
        });
        order.Navigation(value => value.BillingAccount).IsRequired();
        // La copia del punto de recogida (spec 2026-12-13): owned opcional, como la cuenta de una cotización. Las cuatro
        // columnas nulas son «el pedido no tiene punto».
        order.OwnsOne(value => value.PickupPoint, pickup =>
        {
            pickup.Property(value => value.Name)
                .HasColumnName("pickup_point_name")
                .HasMaxLength(OrderPickupPoint.NameMaxLength);
            pickup.Property(value => value.Address)
                .HasColumnName("pickup_point_address")
                .HasMaxLength(OrderPickupPoint.AddressMaxLength);
            pickup.Property(value => value.CityName)
                .HasColumnName("pickup_point_city_name")
                .HasMaxLength(OrderPickupPoint.CityNameMaxLength);
            pickup.Property(value => value.Schedule)
                .HasColumnName("pickup_point_schedule")
                .HasMaxLength(OrderPickupPoint.ScheduleMaxLength);
        });
        order.Navigation(value => value.PickupPoint).IsRequired(false);
        // El municipio de la operación (spec ReteICA por empresa §7.5). Sin FK, como el municipio de las partes; sin
        // relleno (A8).
        order.Property(value => value.OperationCityId).HasColumnName("operation_city_id");
        order.Navigation(value => value.Items).UsePropertyAccessMode(PropertyAccessMode.Field);
        order.Navigation(value => value.Parties).UsePropertyAccessMode(PropertyAccessMode.Field);
        order.Navigation(value => value.RequestedLines).UsePropertyAccessMode(PropertyAccessMode.Field);
        // Se calcula al leer (tarjeta 941): sin esto EF la toma por una colección más.
        order.Ignore(value => value.WholesaleAdjustments);

        // La foto de las tasas de retención del pedido (spec impuestos por tipo §7.5): misma forma que la de la
        // cotización, con una sola fuente ('Document').
        order.Ignore(value => value.AppliedWithholdings);
        order.Ignore(value => value.WithholdingVerdicts);
        order.OwnsMany(value => value.Withholdings, withholding =>
        {
            withholding.ToTable("order_withholdings", "quotations", table =>
                table.HasCheckConstraint("CK_order_withholdings_source", "source IN ('Document')"));
            ConfigureWithholding<Order, OrderId>(withholding, "PK_order_withholdings");
        });
        order.Navigation(value => value.Withholdings)
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        order.Property(value => value.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(20);
        order.Property(value => value.PaymentStatus)
            .HasColumnName("payment_status")
            .HasConversion<string>()
            .HasMaxLength(30);
        // Spec 2026-11-10 §3.3: el eje del envío, por nombre como los otros dos.
        order.Property(value => value.FulfillmentStatus)
            .HasColumnName("fulfillment_status")
            .HasConversion<string>()
            .HasMaxLength(20)
            .HasDefaultValue(OrderFulfillmentStatus.NotPrepared)
            .HasSentinel((OrderFulfillmentStatus)(-1));
        // Spec 2026-11-10: quién y cuándo marcó pagado, preparado y archivado. Nullables, porque un pedido sin esa
        // marca no tiene nada que guardar acá; misma conversión nullable que invoiced_by.
        order.Property(value => value.PaidMarkedAt).HasColumnName("paid_marked_at");
        // Spec costo de producto §4.4: cuándo quedó pagado por cualquier vía, la fecha del reporte de margen.
        order.Property(value => value.PaidAt).HasColumnName("paid_at");
        order.Property(value => value.PaidMarkedBy)
            .HasColumnName("paid_marked_by")
            .HasConversion(
                id => id.HasValue ? id.Value.Value : (Guid?)null,
                value => value.HasValue ? new MemberId(value.Value) : null);
        order.Property(value => value.PreparedAt).HasColumnName("prepared_at");
        order.Property(value => value.PreparedBy)
            .HasColumnName("prepared_by")
            .HasConversion(
                id => id.HasValue ? id.Value.Value : (Guid?)null,
                value => value.HasValue ? new MemberId(value.Value) : null);
        order.Property(value => value.ArchivedAt).HasColumnName("archived_at");
        order.Property(value => value.ArchivedBy)
            .HasColumnName("archived_by")
            .HasConversion(
                id => id.HasValue ? id.Value.Value : (Guid?)null,
                value => value.HasValue ? new MemberId(value.Value) : null);
        // Plan 2026-10-15 P2: hereda las notas de la cotización, que no tienen tope.
        order.Property(value => value.Notes).HasColumnName("notes").HasColumnType("text");
        // D9 (spec 2026-11-10): la nota que escribió el comprador en el checkout; Notes es la del asesor.
        order.Property(value => value.BuyerNotes).HasColumnName("buyer_notes").HasColumnType("text");
        order.Property(value => value.ConvertedAt).HasColumnName("converted_at");
        // Spec 2026-11-16 §6: «Fecha del pedido», un día sin hora (date) del calendario del tenant.
        order.Property(value => value.OrderDate).HasColumnName("order_date");
        order.Property(value => value.ConvertedBy)
            .HasColumnName("converted_by")
            .HasConversion(id => id.Value, value => new MemberId(value));
        // Spec 2026-09-16: quién, cuándo y por qué se anuló. Nullables, porque un pedido vivo no
        // tiene nada que guardar acá; misma conversión nullable que invoiced_by.
        order.Property(value => value.CancelledAt).HasColumnName("cancelled_at");
        order.Property(value => value.CancelledBy)
            .HasColumnName("cancelled_by")
            .HasConversion(
                id => id.HasValue ? id.Value.Value : (Guid?)null,
                value => value.HasValue ? new MemberId(value.Value) : null);
        order.Property(value => value.CancellationReason)
            .HasColumnName("cancellation_reason")
            .HasMaxLength(Order.CancellationReasonMaxLength);
        // Mayorista fase 3: el enlace con la orden de compra del distribuidor (referencias blandas a otro tenant, sin FK) y la
        // marca «Por aprobar» (D-1: aprobado = wholesale_approved_at con valor). «Lo anuló el comprador» no se guarda: se deriva
        // de cancelled_by nulo (pre-flight X4).
        order.Property(value => value.BuyerTenantId).HasColumnName("buyer_tenant_id");
        order.Property(value => value.PurchaseOrderId).HasColumnName("purchase_order_id");
        order.Property(value => value.WholesaleApprovedAt).HasColumnName("wholesale_approved_at");
        order.Property(value => value.WholesaleApprovedBy)
            .HasColumnName("wholesale_approved_by")
            .HasConversion(
                id => id.HasValue ? id.Value.Value : (Guid?)null,
                value => value.HasValue ? new MemberId(value.Value) : null);
        // Spec 2026-10-05: quién y cuándo se marcó como facturado. Nullables, porque un pedido sin
        // facturar no tiene nada que guardar acá y revertir las vuelve a null.
        order.Property(value => value.InvoicedAt).HasColumnName("invoiced_at");
        order.Property(value => value.InvoicedBy)
            .HasColumnName("invoiced_by")
            .HasConversion(
                id => id.HasValue ? id.Value.Value : (Guid?)null,
                value => value.HasValue ? new MemberId(value.Value) : null);
        // Spec 2026-11-18 §5.5: quién emitió la factura (`siigo`), su número y su id en el proveedor. Los tres nulos son una marca manual.
        order.Property(value => value.InvoiceProvider).HasColumnName("invoice_provider").HasMaxLength(Order.InvoiceProviderMaxLength);
        order.Property(value => value.InvoiceNumber).HasColumnName("invoice_number").HasMaxLength(Order.InvoiceNumberMaxLength);
        order.Property(value => value.InvoiceExternalId).HasColumnName("invoice_external_id").HasMaxLength(Order.InvoiceExternalIdMaxLength);
        order.Property(value => value.RitualCollectionSyncId)
            .HasColumnName("ritual_collection_sync_id")
            .HasMaxLength(100);
        order.Property(value => value.CreatedAt).HasColumnName("created_at");
        order.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        order.Property(value => value.DeletedAt).HasColumnName("deleted_at");
        order.Property(value => value.Version)
            .HasColumnName("version")
            .IsConcurrencyToken();
        ConfigureFreight(order);

        order.Navigation(value => value.PaymentProofs)
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        order.HasIndex(value => value.TenantId).HasDatabaseName("IX_orders_tenant");
        // Único parcial (spec 2026-10-15 §9): una cotización tiene a lo sumo un pedido; los
        // pedidos sin cotización no compiten entre sí.
        order.HasIndex(value => value.QuotationId)
            .IsUnique()
            .HasFilter("quotation_id IS NOT NULL")
            .HasDatabaseName("IX_orders_quotation");
        // Los filtros de la lista y del Excel (cliente, CUC → ids de cliente, asesor) y el de
        // origen aplican sobre el pedido, ya no sobre la cotización.
        order.HasIndex(value => new { value.TenantId, value.ClientId }).HasDatabaseName("IX_orders_tenant_client");
        order.HasIndex(value => new { value.TenantId, value.AdvisorId }).HasDatabaseName("IX_orders_tenant_advisor");
        order.HasIndex(value => new { value.TenantId, value.Source }).HasDatabaseName("IX_orders_tenant_source");
        // Los pedidos de un comprador de la tienda (spec 2026-11-09): sólo los que tienen cuenta.
        order.HasIndex(value => new { value.TenantId, value.BuyerAccountId, value.CreatedAt })
            .HasFilter("buyer_account_id IS NOT NULL")
            .HasDatabaseName("IX_orders_tenant_buyer_created");
        // Spec de Shopify D-S23: la idempotencia del camino externo. Parcial, para que los pedidos sin clave
        // (cotización y manuales) no compitan entre sí; QuotationsUnitOfWork lo traduce por nombre.
        order.HasIndex(value => new { value.TenantId, value.Source, value.ExternalKey })
            .IsUnique()
            .HasFilter("external_key IS NOT NULL")
            .HasDatabaseName("IX_orders_tenant_external_key");
        // La unicidad que promete el numero de pedido. Nombrado a proposito, misma leccion de
        // SDD-CT-06 que IX_quotations_tenant_number.
        order.HasIndex(value => new { value.TenantId, value.OrderNumber })
            .IsUnique()
            .HasDatabaseName("IX_orders_tenant_number");
        // El keyset de la exportación de pedidos (spec 2026-09-12, D8): el orden exacto del listado
        // —fecha de conversión y número como desempate, OrderRepository.SearchAsync— detrás del
        // tenant.
        order.HasIndex(value => new { value.TenantId, value.ConvertedAt, value.OrderNumber })
            .HasDatabaseName("IX_orders_tenant_converted_at_number");
        // Spec 2026-11-16 §5 y §6: el orden nuevo de la lista y del cursor de la exportación (fecha del pedido, después
        // la conversión y el número como desempate). El índice de arriba se queda: lo usa la ventana de sincronización.
        order.HasIndex(value => new { value.TenantId, value.OrderDate, value.ConvertedAt, value.OrderNumber })
            .HasDatabaseName("IX_orders_tenant_order_date_converted_at_number");
        // El período del reporte de margen (spec costo de producto §6.3) filtra por paid_at detrás del tenant.
        order.HasIndex(value => new { value.TenantId, value.PaidAt }).HasDatabaseName("IX_orders_tenant_paid_at");
        // Spec 2026-12-05 §2.3 y §4: el conteo de pedidos por IP de la lista (prefijo tenant + IP, rango en la fecha) y la
        // purga de 180 días. Parcial: sólo las filas con IP, que son las únicas que esos dos caminos miran.
        order.HasIndex(value => new { value.TenantId, value.BrowserIp, value.OrderDate })
            .HasFilter("browser_ip IS NOT NULL")
            .HasDatabaseName("IX_orders_tenant_browser_ip_order_date");

        // RESTRICT, no CASCADE: el pedido es el registro que sobrevive -- borrar la cotizacion de
        // origen (si algun dia existiera un borrado duro) no deberia poder llevarse el pedido
        // consigo en silencio.
        order.HasOne<Quotation>()
            .WithMany()
            .HasForeignKey(value => value.QuotationId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);
    }

    private static void ConfigureOrderItem(ModelBuilder modelBuilder)
    {
        var item = modelBuilder.Entity<OrderItem>();
        item.ToTable("order_items", "quotations");
        // Mayorista fase 3: la línea de la orden de compra de la que salió; nula fuera de un pedido mayorista y en una línea que
        // agregó el mayorista. Sin FK: vive en el tenant del distribuidor.
        item.Property(value => value.SourcePurchaseOrderLineId).HasColumnName("source_purchase_order_line_id");
        item.HasKey(value => value.Id);
        item.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new OrderItemId(value))
            .ValueGeneratedNever();
        item.Property(value => value.OrderId)
            .HasColumnName("order_id")
            .HasConversion(id => id.Value, value => new OrderId(value));
        // Igual que en quotation_items: la variante de la línea, sin FK, NOT NULL desde AddVariantToLines.
        item.Property(value => value.VariantId).HasColumnName("variant_id");
        item.Property(value => value.ProductId).HasColumnName("product_id");
        item.Property(value => value.ProductCode)
            .HasColumnName("product_code")
            .HasMaxLength(QuotationProductSnapshot.CodeMaxLength);
        item.Property(value => value.ProductName)
            .HasColumnName("product_name")
            .HasMaxLength(QuotationProductSnapshot.NameMaxLength);
        ConfigureLineKind(item.Property(value => value.Kind), item.Property(value => value.SalesUnit));
        item.Property(value => value.Quantity).HasColumnName("quantity").HasPrecision(10, 2);
        item.Property(value => value.UnitPrice).HasColumnName("unit_price").HasPrecision(14, 2);
        item.Property(value => value.DiscountOrigin)
            .HasColumnName("discount_origin")
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();
        item.Property(value => value.DiscountPercentage)
            .HasColumnName("discount_percentage")
            .HasPrecision(5, 2);
        item.Property(value => value.DiscountAmount)
            .HasColumnName("discount_amount")
            .HasPrecision(14, 2);
        item.Property(value => value.Subtotal).HasColumnName("subtotal").HasPrecision(14, 2);
        item.Property(value => value.TaxPercentage).HasColumnName("tax_percentage");
        // Spec 2026-11-17 (R1): la tasa del producto; tax_percentage es la efectiva. Null en filas anteriores, sin relleno.
        item.Property(value => value.ProductTaxPercentage).HasColumnName("product_tax_percentage");
        item.Property(value => value.TaxAmount).HasColumnName("tax_amount").HasPrecision(14, 2);
        item.Property(value => value.Position).HasColumnName("position");
        item.Property(value => value.CreatedAt).HasColumnName("created_at");
        item.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        // Costo congelado cuando la línea cuenta como vendida (spec costo de producto §4.2): los tres nulos en las
        // líneas anteriores y en las que todavía no se vendieron. (18,2) como el costo del catálogo, para que un
        // costo válido allá no desborde la línea al congelarse.
        item.Property(value => value.UnitCost).HasColumnName("unit_cost").HasPrecision(18, 2);
        item.Property(value => value.CostSource)
            .HasColumnName("cost_source")
            .HasConversion<string>()
            .HasMaxLength(20);
        item.Property(value => value.CostCapturedAt).HasColumnName("cost_captured_at");
        // Spec 2026-11-21: la línea de regalo. Sin índice: la clave (variante, regalo) la hace cumplir el dominio.
        item.Property(value => value.IsGift).HasColumnName("is_gift").HasDefaultValue(false).IsRequired();
        item.Ignore(value => value.Amounts);
        item.HasIndex(value => value.OrderId).HasDatabaseName("IX_order_items_order");
        // Mismo motivo que IX_quotation_items_variant: la consulta de uso de Catalog.
        item.HasIndex(value => value.VariantId).HasDatabaseName("IX_order_items_variant");

        item.HasOne<Order>()
            .WithMany(order => order.Items)
            .HasForeignKey(value => value.OrderId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    // Tarjeta 941: lo que pidió el distribuidor en un pedido mayorista, una fila por línea pedida.
    private static void ConfigureOrderRequestedLine(ModelBuilder modelBuilder)
    {
        var line = modelBuilder.Entity<OrderRequestedLine>();
        line.ToTable("order_requested_lines", "quotations");
        // ValueGeneratedNever en las dos: con la clave puesta por el dominio, sin eso EF puede tomar una fila nueva por
        // existente.
        line.HasKey(value => new { value.OrderId, value.VariantId });
        line.Property(value => value.OrderId)
            .HasColumnName("order_id")
            .HasConversion(id => id.Value, value => new OrderId(value))
            .ValueGeneratedNever();
        line.Property(value => value.VariantId).HasColumnName("variant_id").ValueGeneratedNever();
        line.Property(value => value.SourcePurchaseOrderLineId).HasColumnName("source_purchase_order_line_id");
        line.Property(value => value.ProductName)
            .HasColumnName("product_name")
            .HasMaxLength(QuotationProductSnapshot.NameMaxLength)
            .IsRequired();
        line.Property(value => value.Quantity).HasColumnName("requested_quantity").HasPrecision(10, 2);
        line.Property(value => value.UnitPrice).HasColumnName("requested_unit_price").HasPrecision(14, 2);
        line.Property(value => value.Position).HasColumnName("position");
        line.Property(value => value.ChangeReason)
            .HasColumnName("change_reason")
            .HasMaxLength(OrderRequestedLine.ChangeReasonMaxLength);
        line.HasOne<Order>()
            .WithMany(order => order.RequestedLines)
            .HasForeignKey(value => value.OrderId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    private static void ConfigureOrderParty(ModelBuilder modelBuilder)
    {
        var party = modelBuilder.Entity<OrderParty>();
        party.ToTable("order_parties", "quotations");
        party.HasKey(value => value.Id);
        party.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new OrderPartyId(value))
            .ValueGeneratedNever();
        party.Property(value => value.OrderId)
            .HasColumnName("order_id")
            .HasConversion(id => id.Value, value => new OrderId(value));
        party.Property(value => value.Role)
            .HasColumnName("role")
            .HasConversion<string>()
            .HasMaxLength(20);
        party.Property(value => value.Name)
            .HasColumnName("name")
            .HasMaxLength(QuotationPartyDetails.NameMaxLength);
        party.Property(value => value.IdentificationNumber)
            .HasColumnName("identification_number")
            .HasMaxLength(QuotationPartyDetails.IdentificationNumberMaxLength);
        // Nullable también en la base: la fila sin tipo es la de antes de la columna, y se lee igual
        // (spec 2026-10-26, sin backfill). Guardados como texto para que el valor se lea en la base.
        party.Property(value => value.PersonType)
            .HasColumnName("person_type")
            .HasConversion<string>()
            .HasMaxLength(16);
        party.Property(value => value.IdentificationType)
            .HasColumnName("identification_type")
            .HasConversion<string>()
            .HasMaxLength(16);
        party.Property(value => value.Phone)
            .HasColumnName("phone")
            .HasMaxLength(QuotationPartyDetails.PhoneMaxLength);
        party.Property(value => value.Email)
            .HasColumnName("email")
            .HasMaxLength(QuotationPartyDetails.EmailMaxLength);
        party.Property(value => value.Address)
            .HasColumnName("address")
            .HasMaxLength(QuotationPartyDetails.AddressMaxLength);
        party.Property(value => value.DepartmentId).HasColumnName("department_id");
        party.Property(value => value.CityId).HasColumnName("city_id");

        // En el envío, null es Colombia; en la facturación se guarda CO literal y null es lo viejo o «sin país» (spec 2026-11-27,
        // sin migración). Ninguna fila existente se reescribe (spec de la tienda pública, Task 1B).
        party.Property(value => value.Country).HasColumnName("country").HasMaxLength(QuotationPartyDetails.CountryLength);
        party.Property(value => value.CityName).HasColumnName("city_name").HasMaxLength(QuotationPartyDetails.CityNameMaxLength);
        party.Property(value => value.RegionId).HasColumnName("region_id");
        party.Property(value => value.PostalCode)
            .HasColumnName("postal_code")
            .HasMaxLength(QuotationPartyDetails.PostalCodeMaxLength);

        party.HasIndex(value => new { value.OrderId, value.Role })
            .IsUnique()
            .HasDatabaseName("IX_order_parties_order_role");

        party.HasOne<Order>()
            .WithMany(order => order.Parties)
            .HasForeignKey(value => value.OrderId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    private static void ConfigureOrderHistoryEntry(ModelBuilder modelBuilder)
    {
        var entry = modelBuilder.Entity<OrderHistoryEntry>();
        entry.ToTable("order_history", "quotations");
        entry.HasKey(value => value.Id);
        entry.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new OrderHistoryEntryId(value))
            .ValueGeneratedNever();
        entry.Property(value => value.OrderId)
            .HasColumnName("order_id")
            .HasConversion(id => id.Value, value => new OrderId(value));
        entry.Property(value => value.EventType)
            .HasColumnName("event_type")
            .HasConversion<string>()
            .HasMaxLength(50);
        entry.Property(value => value.EventAt).HasColumnName("event_at");
        entry.Property(value => value.MemberId)
            .HasColumnName("member_id")
            .HasConversion(
                id => id.HasValue ? id.Value.Value : (Guid?)null,
                value => value.HasValue ? new MemberId(value.Value) : null);
        entry.Property(value => value.Details)
            .HasColumnName("details")
            .HasMaxLength(OrderHistoryEntry.DetailsMaxLength);
        entry.Property(value => value.CreatedAt).HasColumnName("created_at");

        entry.HasIndex(value => new { value.OrderId, value.EventAt })
            .HasDatabaseName("IX_order_history_order_event_at");

        entry.HasOne<Order>()
            .WithMany()
            .HasForeignKey(value => value.OrderId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    private static void ConfigureOrderPaymentProof(ModelBuilder modelBuilder)
    {
        var proof = modelBuilder.Entity<OrderPaymentProof>();
        proof.ToTable("order_payment_proofs", "quotations");
        proof.HasKey(value => value.Id);
        proof.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new OrderPaymentProofId(value))
            .ValueGeneratedNever();
        proof.Property(value => value.OrderId)
            .HasColumnName("order_id")
            .HasConversion(id => id.Value, value => new OrderId(value));
        proof.Property(value => value.FileId).HasColumnName("file_id");
        proof.Property(value => value.Amount).HasColumnName("amount").HasPrecision(14, 2);
        proof.Property(value => value.UploadedBy)
            .HasColumnName("uploaded_by")
            .HasConversion(id => id.Value, value => new MemberId(value));
        proof.Property(value => value.UploadedAt).HasColumnName("uploaded_at");
        // La fecha del soporte (a pedido, 2026-10-08): `date`, porque es un día y no un instante, y
        // nullable, porque los comprobantes anteriores al campo no la tienen y no se inventa.
        proof.Property(value => value.PaidOn).HasColumnName("paid_on").HasColumnType("date");
        // La clave de la copia pública (spec 2026-09-15, P5): nullable, porque los comprobantes
        // privados no tienen. La clave mide 51 caracteres (`payment-proofs/` + 32 hex + extensión);
        // 200 deja margen.
        proof.Property(value => value.PublicStorageKey)
            .HasColumnName("public_storage_key")
            .HasMaxLength(200);
        proof.HasIndex(value => value.OrderId).HasDatabaseName("IX_order_payment_proofs_order");
        // Spec 2026-09-16, D17: Storage pregunta por esta tabla en cada barrido. El de staging busca
        // por archivo (IFileReferenceProbe) y la reconciliación del bucket público por clave
        // (IPublicObjectReferenceProbe). Sin estos índices, cada pregunta recorre la tabla entera.
        proof.HasIndex(value => value.FileId).HasDatabaseName("IX_order_payment_proofs_file");
        proof.HasIndex(value => value.PublicStorageKey).HasDatabaseName("IX_order_payment_proofs_public_key");

        // CASCADE: un comprobante no tiene sentido sin su pedido -- mismo criterio que
        // QuotationItem -> Quotation.
        proof.HasOne<Order>()
            .WithMany(order => order.PaymentProofs)
            .HasForeignKey(value => value.OrderId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    /// <summary>El consecutivo del numero de pedido, una fila por (tenant, año). Mismo criterio
    /// que <see cref="ConfigureQuotationNumberCounter"/>.</summary>
    private static void ConfigureOrderNumberCounter(ModelBuilder modelBuilder)
    {
        var counter = modelBuilder.Entity<OrderNumberCounter>();
        counter.ToTable("order_number_counters", "quotations");
        counter.HasKey(value => new { value.TenantId, value.Year });
        counter.Property(value => value.TenantId).HasColumnName("tenant_id");
        counter.Property(value => value.Year).HasColumnName("year");
        counter.Property(value => value.NextValue).HasColumnName("next_value");
    }

    // Los dos índices sólo miran los jobs vivos: la toma y el límite de pendientes nunca buscan
    // uno terminado, y los terminados se acumulan hasta la purga de 30 días.
    private const string ActiveExportJobFilter = "status IN ('Pending', 'Processing')";

    /// <summary>
    /// La cola de exportaciones (spec 2026-09-12, D2). Los nombres de columna van a mano y no por
    /// convención porque ExportJobQueue los escribe en SQL crudo para la toma con SKIP LOCKED.
    /// </summary>
    private static void ConfigureExportJob(ModelBuilder modelBuilder)
    {
        var job = modelBuilder.Entity<ExportJob>();
        job.ToTable("export_jobs", "quotations");
        job.HasKey(value => value.Id);
        job.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        job.Property(value => value.TenantId).HasColumnName("tenant_id");
        job.Property(value => value.RequestedBy).HasColumnName("requested_by");
        // Texto y no entero, mismo criterio que Quotation.Status: soporte lee la tabla a mano.
        job.Property(value => value.Kind)
            .HasColumnName("kind")
            .HasConversion<string>()
            .HasMaxLength(20);
        job.Property(value => value.Filters).HasColumnName("filters").HasColumnType("jsonb");
        job.Property(value => value.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(20);
        // Token de concurrencia: la toma lo incrementa, así que un worker cuyo lease venció y otro
        // retomó no puede cerrar el job con los intentos viejos (el UPDATE no encuentra la fila).
        job.Property(value => value.Attempts).HasColumnName("attempts").IsConcurrencyToken();
        job.Property(value => value.NextAttemptAt).HasColumnName("next_attempt_at");
        job.Property(value => value.LockedUntil).HasColumnName("locked_until");
        job.Property(value => value.LastError).HasColumnName("last_error").HasColumnType("text");
        job.Property(value => value.FileName)
            .HasColumnName("file_name")
            .HasMaxLength(ExportJob.FileNameMaxLength);
        job.Property(value => value.RowCount).HasColumnName("row_count");
        job.Property(value => value.RequestedAt).HasColumnName("requested_at");
        job.Property(value => value.CompletedAt).HasColumnName("completed_at");

        job.HasIndex(value => new { value.Status, value.NextAttemptAt })
            .HasDatabaseName("IX_export_jobs_claim")
            .HasFilter(ActiveExportJobFilter);
        job.HasIndex(value => new { value.TenantId, value.RequestedBy, value.Status })
            .HasDatabaseName("IX_export_jobs_requester")
            .HasFilter(ActiveExportJobFilter);
    }

    /// <summary>
    /// Las transportadoras del tenant (spec 2026-10-17). Los nombres —el propio y los alias— viven en
    /// `carrier_names` con su forma normalizada: el índice único por tenant es el que impide que dos
    /// transportadoras se llamen igual, y QuotationsUnitOfWork lo traduce por nombre. Se borran con la
    /// transportadora (CASCADE): no significan nada sin ella.
    /// </summary>
    private static void ConfigureCarrier(ModelBuilder modelBuilder)
    {
        var carrier = modelBuilder.Entity<Carrier>();
        carrier.ToTable("carriers", "quotations");
        carrier.HasKey(value => value.Id);
        carrier.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new CarrierId(value))
            .ValueGeneratedNever();
        carrier.Property(value => value.TenantId).HasColumnName("tenant_id");
        carrier.Property(value => value.Name).HasColumnName("name").HasMaxLength(CarrierName.MaxLength);
        carrier.Property(value => value.SupportsCashOnDelivery).HasColumnName("supports_cash_on_delivery");
        carrier.Property(value => value.SortOrder).HasColumnName("sort_order");
        carrier.Property(value => value.IsActive).HasColumnName("is_active");
        carrier.Property(value => value.Version).HasColumnName("version").IsConcurrencyToken();
        carrier.Property(value => value.CreatedAt).HasColumnName("created_at");
        carrier.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        // Se deriva de Names: la fuente es carrier_names.
        carrier.Ignore(value => value.ExternalNames);
        carrier.HasIndex(value => new { value.TenantId, value.SortOrder }).HasDatabaseName("IX_carriers_tenant_sort");

        carrier.OwnsMany(value => value.Names, names =>
        {
            names.ToTable("carrier_names", "quotations", table =>
                table.HasCheckConstraint("CK_carrier_names_kind", "kind IN ('Name','External')"));
            names.WithOwner().HasForeignKey("CarrierId");
            names.Property<CarrierId>("CarrierId").HasColumnName("carrier_id");
            names.HasKey("CarrierId", nameof(CarrierNameEntry.NormalizedName));
            names.Property(value => value.TenantId).HasColumnName("tenant_id");
            names.Property(value => value.Kind)
                .HasColumnName("kind")
                .HasConversion<string>()
                .HasMaxLength(16);
            names.Property(value => value.Value).HasColumnName("value").HasMaxLength(CarrierName.ExternalMaxLength);
            names.Property(value => value.NormalizedName)
                .HasColumnName("normalized_name")
                .HasMaxLength(CarrierName.ExternalMaxLength);
            names.HasIndex(value => new { value.TenantId, value.NormalizedName })
                .IsUnique()
                .HasDatabaseName("IX_carrier_names_tenant_name");
        });
        carrier.Navigation(value => value.Names).UsePropertyAccessMode(PropertyAccessMode.Field);
    }

    // El contenido configurable del PDF (spec 2026-11-16 §5.1): una fila por sección escrita; sin fila, la sección está apagada y
    // vacía. La sección va por nombre, con un CHECK de los tres de PdfSectionKey. Sin FK al tenant, que es de Tenancy.
    private static void ConfigurePdfSections(ModelBuilder modelBuilder)
    {
        var section = modelBuilder.Entity<PdfSectionRow>();
        section.ToTable("pdf_sections", "quotations", table =>
            table.HasCheckConstraint(
                "CK_pdf_sections_section", "section IN ('PaymentNotice', 'Terms', 'DeliveryProcess')"));
        section.HasKey(value => new { value.TenantId, value.Section });
        section.Property(value => value.TenantId).HasColumnName("tenant_id");
        section.Property(value => value.Section).HasColumnName("section").HasColumnType("text");
        section.Property(value => value.Enabled).HasColumnName("enabled");
        section.Property(value => value.InQuotation).HasColumnName("in_quotation");
        section.Property(value => value.InOrder).HasColumnName("in_order");
        // El mismo límite que valida el PUT: cambiarlo ahí cambia el varchar, y eso es una migración.
        section.Property(value => value.Title).HasColumnName("title")
            .HasMaxLength(Modules.Quotations.Application.PdfContentRules.MaxTitleLength).IsRequired();
        section.Property(value => value.ContentHtml).HasColumnName("content_html").HasColumnType("text").IsRequired();
        section.Property(value => value.UpdatedAt).HasColumnName("updated_at");
    }

    // Si el PDF imprime la cuenta para el pago (spec 2026-11-16 pdf-payment-account, decisión 3): una fila por tenant que la guardó;
    // sin fila está apagada. Tabla propia y no una cuarta clave de pdf_sections, que exige texto a una sección prendida. Sin FK al
    // tenant, que es de Tenancy.
    private static void ConfigurePdfPaymentAccount(ModelBuilder modelBuilder)
    {
        var account = modelBuilder.Entity<PdfPaymentAccountRow>();
        account.ToTable("pdf_payment_account", "quotations");
        account.HasKey(value => value.TenantId);
        account.Property(value => value.TenantId).HasColumnName("tenant_id");
        account.Property(value => value.Enabled).HasColumnName("enabled");
        account.Property(value => value.InQuotation).HasColumnName("in_quotation");
        account.Property(value => value.InOrder).HasColumnName("in_order");
        account.Property(value => value.UpdatedAt).HasColumnName("updated_at");
    }

    private static void ConfigureQuotationSettings(ModelBuilder modelBuilder)
    {
        var settings = modelBuilder.Entity<TenantQuotationSettingsRow>();
        settings.ToTable("tenant_quotation_settings", "quotations", table =>
        {
            table.HasCheckConstraint("CK_tenant_quotation_settings_minimum_units", "minimum_units >= 0");
            // Sólo nombres del enum, como CK_quotations_freight_charge_mode: lo que no los cumpla es un bug.
            table.HasCheckConstraint(
                "CK_tenant_quotation_settings_disabled_freight_charge_modes",
                "disabled_freight_charge_modes <@ ARRAY['Charged', 'OnDelivery', 'Free']::text[]");
            // §4.4.1: el por defecto es un nombre del enum y nunca uno de los apagados de la misma fila.
            table.HasCheckConstraint(
                "CK_tenant_quotation_settings_default_freight_charge_mode",
                "default_freight_charge_mode IS NULL OR (default_freight_charge_mode IN ('Charged', 'OnDelivery', 'Free') "
                + "AND NOT default_freight_charge_mode = ANY (disabled_freight_charge_modes))");
        });
        settings.HasKey(value => value.TenantId);
        settings.Property(value => value.TenantId).HasColumnName("tenant_id").ValueGeneratedNever();
        settings.Property(value => value.MinimumUnits).HasColumnName("minimum_units");
        settings.Property(value => value.FreightTaxRateId).HasColumnName("freight_tax_rate_id");
        settings.Property(value => value.DisabledFreightChargeModes)
            .HasColumnName("disabled_freight_charge_modes")
            .HasColumnType("text[]")
            .HasDefaultValueSql("'{}'::text[]")
            .IsRequired();
        settings.Property(value => value.DefaultFreightChargeMode)
            .HasColumnName("default_freight_charge_mode")
            .HasMaxLength(16);
        // Spec 2026-11-10 §6. Los defaults del owner (false, true, false) los pone sólo la migración OrderStatusAxes
        // en la columna, para las filas viejas y la que crea LockRowAsync con SQL crudo. No van en el modelo: un
        // bool con HasDefaultValue(true) se omite del INSERT cuando vale false (el sentinel), y la base lo dejaría
        // en true. EF siempre manda el valor del row.
        settings.Property(value => value.RequirePaymentProofToMarkPaid).HasColumnName("require_payment_proof_to_mark_paid");
        settings.Property(value => value.RequireFullPaymentToInvoice).HasColumnName("require_full_payment_to_invoice");
        settings.Property(value => value.AutoArchiveOrders).HasColumnName("auto_archive_orders");

        var totals = modelBuilder.Entity<TenantMinimumTotalRow>();
        totals.ToTable("tenant_minimum_totals", "quotations", table =>
            table.HasCheckConstraint("CK_tenant_minimum_totals_amount_not_negative", "amount >= 0"));
        totals.HasKey(value => new { value.TenantId, value.Currency });
        totals.Property(value => value.TenantId).HasColumnName("tenant_id");
        totals.Property(value => value.Currency)
            .HasColumnName("currency")
            .HasColumnType("character(3)")
            .HasMaxLength(3);
        totals.Property(value => value.Amount).HasColumnName("amount").HasPrecision(18, 2);
        // Same schema, same module: a real FK. CASCADE because a total means nothing without its
        // tenant's settings row.
        totals.HasOne<TenantQuotationSettingsRow>()
            .WithMany()
            .HasForeignKey(value => value.TenantId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    // La conexión de WhatsApp elegida por el tenant (spec 2026-10-21 D5–D10): una por tenant, así que la PK es el tenant.
    // Sin FK: la conexión es de Integrations y el miembro, de Tenancy.
    private static void ConfigureTenantWhatsAppChannel(ModelBuilder modelBuilder)
    {
        var channel = modelBuilder.Entity<TenantWhatsAppChannelRow>();
        channel.ToTable("tenant_whatsapp_channels", "quotations");
        channel.HasKey(value => value.TenantId);
        channel.Property(value => value.TenantId).HasColumnName("tenant_id").ValueGeneratedNever();
        channel.Property(value => value.ConnectionId).HasColumnName("connection_id");
        channel.Property(value => value.ChosenAt).HasColumnName("chosen_at");
        channel.Property(value => value.ChosenByMemberId).HasColumnName("chosen_by_member_id");
    }

    // El lease del envío por WhatsApp (spec 2026-12-11 §2): una fila por documento enviado alguna vez. Sin FK, porque apunta a una
    // cotización o a un pedido según document_kind. La escribe DocumentSendLeases con SQL crudo; el modelo sólo existe para la tabla.
    private static void ConfigureDocumentSendLease(ModelBuilder modelBuilder)
    {
        var lease = modelBuilder.Entity<DocumentSendLeaseRow>();
        lease.ToTable("document_send_leases", "quotations");
        lease.HasKey(value => new { value.TenantId, value.DocumentKind, value.DocumentId });
        lease.Property(value => value.TenantId).HasColumnName("tenant_id").ValueGeneratedNever();
        lease.Property(value => value.DocumentKind).HasColumnName("document_kind").HasMaxLength(20);
        lease.Property(value => value.DocumentId).HasColumnName("document_id").ValueGeneratedNever();
        lease.Property(value => value.LeaseUntil).HasColumnName("lease_until");
    }

    /// <summary>
    /// El layout de columnas del Excel de pedidos por tenant (spec 2026-09-24, D6 y D7). La PK es
    /// el tenant: uno por tenant, y dos primeros PUT simultáneos chocan acá, que
    /// QuotationsUnitOfWork traduce a 412 por nombre de constraint (D9). Las columnas van en una
    /// sola jsonb y no en una tabla normalizada: nunca se consulta una sola, siempre la lista
    /// entera y en orden. Es el primer OwnsMany().ToJson() del repo; `kind` viaja como texto y los
    /// nombres del JSON van en minúsculas para que la fila se lea a mano.
    /// </summary>
    private static void ConfigureOrdersExportLayout(ModelBuilder modelBuilder)
    {
        var layout = modelBuilder.Entity<OrdersExportLayout>();
        layout.ToTable("orders_export_layouts", "quotations");
        layout.HasKey(value => value.TenantId).HasName("PK_orders_export_layouts");
        layout.Property(value => value.TenantId).HasColumnName("tenant_id").ValueGeneratedNever();
        layout.Property(value => value.Version)
            .HasColumnName("version")
            .IsConcurrencyToken();
        layout.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        // Spec 2026-10-05: columna propia y no dentro del jsonb, que es la lista de columnas (D2).
        // El default de la base es el de la migración: toda fila que ya existía sigue exportando
        // "Pedidos" (D3). El dominio siempre escribe un valor, así que la base nunca lo usa al
        // insertar.
        layout.Property(value => value.SheetName)
            .HasColumnName("sheet_name")
            .HasMaxLength(OrdersExportLayout.SheetNameMaxLength)
            .IsRequired()
            .HasDefaultValue(OrdersExportLayout.DefaultSheetName);
        // Spec 2026-11-25 indicativo: el default de la base deja toda fila que ya existía —y la que inserte
        // un pod viejo durante el rollout— exportando el indicativo. ValueGeneratedNever es obligatorio: sin
        // él, EF omite un `false` al insertar (es el valor CLR por defecto) y la base escribiría `true`.
        layout.Property(value => value.IncludePhoneDialCode)
            .HasColumnName("include_phone_dial_code")
            .HasDefaultValue(OrdersExportLayout.DefaultIncludePhoneDialCode)
            .ValueGeneratedNever();

        layout.OwnsMany(value => value.Columns, columns =>
        {
            columns.ToJson("columns");
            columns.Property(column => column.Kind)
                .HasConversion<string>()
                .HasJsonPropertyName("kind");
            columns.Property(column => column.Key).HasJsonPropertyName("key");
            columns.Property(column => column.Header).HasJsonPropertyName("header");
            columns.Property(column => column.Value).HasJsonPropertyName("value");
            columns.Property(column => column.Visible).HasJsonPropertyName("visible");
        });
        layout.Navigation(value => value.Columns)
            .UsePropertyAccessMode(PropertyAccessMode.Field);
    }

    private static void ConfigureOutboxProjection(ModelBuilder modelBuilder)
    {
        var outbox = modelBuilder.Entity<QuotationsOutboxMessage>();
        outbox.ToTable("outbox_messages", "platform", table => table.ExcludeFromMigrations());
        outbox.HasKey(value => value.Id);
        outbox.Property(value => value.Id).HasColumnName("id");
        outbox.Property(value => value.EventName).HasColumnName("event_name").HasMaxLength(200);
        outbox.Property(value => value.PayloadJson).HasColumnName("payload").HasColumnType("jsonb");
        outbox.Property(value => value.CorrelationId).HasColumnName("correlation_id").HasMaxLength(100);
        outbox.Property(value => value.OccurredAt).HasColumnName("occurred_at");
        outbox.Property(value => value.ProcessedAt).HasColumnName("processed_at");
        outbox.Property(value => value.Attempts).HasColumnName("attempts");
        outbox.Property(value => value.LastError).HasColumnName("last_error");
    }
}

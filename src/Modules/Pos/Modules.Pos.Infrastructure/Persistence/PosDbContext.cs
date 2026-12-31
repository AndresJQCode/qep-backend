using BuildingBlocks.Domain.Pricing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Infrastructure.Persistence;

public sealed class PosDbContext(DbContextOptions<PosDbContext> options) : DbContext(options)
{
    private static readonly ValueConverter<MemberId, Guid> MemberIdConverter =
        new(id => id.Value, value => new MemberId(value));

    private static readonly ValueConverter<TableCheckId, Guid> TableCheckIdConverter =
        new(id => id.Value, value => new TableCheckId(value));

    private static readonly ValueConverter<CheckItemId, Guid> CheckItemIdConverter =
        new(id => id.Value, value => new CheckItemId(value));

    public DbSet<CashSession> CashSessions => Set<CashSession>();

    public DbSet<PosSale> Sales => Set<PosSale>();

    internal DbSet<PosSaleNumberCounter> SaleNumberCounters => Set<PosSaleNumberCounter>();

    internal DbSet<PosOutboxMessage> Outbox => Set<PosOutboxMessage>();

    public DbSet<Floor> Floors => Set<Floor>();

    public DbSet<TableCheck> TableChecks => Set<TableCheck>();

    public DbSet<RestaurantSettings> RestaurantSettings => Set<RestaurantSettings>();

    public DbSet<RoundDraftRequest> RoundDraftRequests => Set<RoundDraftRequest>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ConfigureCashSession(modelBuilder);
        ConfigureSale(modelBuilder);
        ConfigureSaleLine(modelBuilder);
        ConfigurePayment(modelBuilder);
        ConfigureCounter(modelBuilder);
        ConfigureOutboxProjection(modelBuilder);
        ConfigureRestaurant(modelBuilder);
        ConfigureKitchenRounds(modelBuilder);
        ConfigureRestaurantSettings(modelBuilder);
        ConfigureRoundDraftRequests(modelBuilder);
    }

    // Spec 909: una fila por tenant.
    private static void ConfigureRestaurantSettings(ModelBuilder modelBuilder)
    {
        var settings = modelBuilder.Entity<RestaurantSettings>();
        settings.ToTable("restaurant_settings", "pos");
        // PosUnitOfWork traduce su 23505 a restaurant.settings.already_created: dos primeros guardados a la vez.
        settings.HasKey(value => value.TenantId).HasName("PK_restaurant_settings");
        settings.Property(value => value.TenantId).HasColumnName("tenant_id").ValueGeneratedNever();
        settings.Ignore(value => value.KitchenExcludedCategoryIds);
        // catalog.product_categories(id), sin FK: otro módulo.
        settings.Property<List<Guid>>("_kitchenExcludedCategoryIds")
            .HasColumnName("kitchen_excluded_category_ids")
            .HasColumnType("uuid[]")
            .IsRequired();
        settings.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        // Sin el sentinel EF omite el 0 del INSERT y la base guarda 10 (mismo caso que company_charges_vat): quien quita la
        // sugerencia en su primer guardado la vería volver.
        settings.Property(value => value.SuggestedTipPercentage)
            .HasColumnName("suggested_tip_percentage")
            .HasPrecision(4, 2)
            .HasDefaultValue(RestaurantLimits.DefaultSuggestedTipPercentage)
            .HasSentinel(RestaurantLimits.DefaultSuggestedTipPercentage);
    }

    // Spec 980: el registro de los intentos de borrador con IA, para el tope y el consumo. Sin columna para lo dictado, el menú ni la
    // respuesta; check_id sin FK porque es historia, y member_id entra en PosUserReferenceProbe.
    private static void ConfigureRoundDraftRequests(ModelBuilder modelBuilder)
    {
        var request = modelBuilder.Entity<RoundDraftRequest>();
        request.ToTable("round_draft_requests", "pos", table =>
        {
            table.HasCheckConstraint(
                "CK_round_draft_requests_status",
                "status IN ('Pending','Ok','InvalidAnswer','ProviderFailed','RateLimited','Unavailable')");
            table.HasCheckConstraint("CK_round_draft_requests_completed", "(status = 'Pending') = (completed_at IS NULL)");
        });
        request.HasKey(value => value.Id).HasName("PK_round_draft_requests");
        request.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        request.Property(value => value.TenantId).HasColumnName("tenant_id");
        request.Property(value => value.MemberId).HasColumnName("member_id").HasConversion(MemberIdConverter);
        request.Property(value => value.CheckId).HasColumnName("check_id");
        request.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        request.Property(value => value.ErrorCode).HasColumnName("error_code").HasMaxLength(64);
        request.Property(value => value.Provider).HasColumnName("provider").HasMaxLength(16);
        request.Property(value => value.Model).HasColumnName("model").HasMaxLength(64);
        request.Property(value => value.InputTokens).HasColumnName("input_tokens");
        request.Property(value => value.OutputTokens).HasColumnName("output_tokens");
        request.Property(value => value.CreatedAt).HasColumnName("created_at");
        request.Property(value => value.CompletedAt).HasColumnName("completed_at");
        // Los intentos de un miembro en las últimas 24 horas, para el tope.
        request.HasIndex(value => new { value.TenantId, value.MemberId, value.CreatedAt }, "IX_round_draft_requests_member")
            .IsDescending(false, false, true);
    }

    // Spec 905, «Persistencia». La clave de piezas y cuentas lleva tenant_id porque el id lo pone el cliente: un id
    // igual en otro tenant ni choca ni delata que existe.
    private static void ConfigureRestaurant(ModelBuilder modelBuilder)
    {
        var floor = modelBuilder.Entity<Floor>();
        floor.ToTable("restaurant_floors", "pos");
        // PosUnitOfWork traduce su 23505 a concurrency.conflict: dos primeros guardados a la vez.
        floor.HasKey(value => value.TenantId).HasName("PK_restaurant_floors");
        floor.Property(value => value.TenantId).HasColumnName("tenant_id").ValueGeneratedNever();
        floor.Property(value => value.WidthM).HasColumnName("width_m").HasPrecision(9, 3);
        floor.Property(value => value.LengthM).HasColumnName("length_m").HasPrecision(9, 3);
        floor.Property(value => value.Version).HasColumnName("version");
        floor.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        floor.HasMany(value => value.Zones).WithOne()
            .HasForeignKey(zone => zone.TenantId).OnDelete(DeleteBehavior.Cascade);
        floor.HasMany(value => value.Tables).WithOne()
            .HasForeignKey(table => table.TenantId).OnDelete(DeleteBehavior.Cascade);
        floor.HasMany(value => value.Elements).WithOne()
            .HasForeignKey(element => element.TenantId).OnDelete(DeleteBehavior.Cascade);
        floor.Navigation(value => value.Zones).UsePropertyAccessMode(PropertyAccessMode.Field);
        floor.Navigation(value => value.Tables).UsePropertyAccessMode(PropertyAccessMode.Field);
        floor.Navigation(value => value.Elements).UsePropertyAccessMode(PropertyAccessMode.Field);

        var zone = modelBuilder.Entity<DiningZone>();
        zone.ToTable("dining_zones", "pos");
        zone.HasKey(value => new { value.TenantId, value.Id }).HasName("PK_dining_zones");
        zone.Property(value => value.TenantId).HasColumnName("tenant_id");
        zone.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        zone.Property(value => value.Position).HasColumnName("position");
        zone.Property(value => value.Name).HasColumnName("name").HasMaxLength(RestaurantLimits.NameMaxLength);
        zone.Property(value => value.X).HasColumnName("x").HasPrecision(9, 3);
        zone.Property(value => value.Z).HasColumnName("z").HasPrecision(9, 3);
        zone.Property(value => value.WidthM).HasColumnName("width_m").HasPrecision(9, 3);
        zone.Property(value => value.DepthM).HasColumnName("depth_m").HasPrecision(9, 3);
        zone.Property(value => value.FloorStyle).HasColumnName("floor_style").HasConversion<string>().HasMaxLength(16);

        // Sin índice único de nombre (D-19): intercambiar dos nombres en un guardado chocaría a mitad de camino.
        var diningTable = modelBuilder.Entity<DiningTable>();
        diningTable.ToTable("dining_tables", "pos");
        diningTable.HasKey(value => new { value.TenantId, value.Id }).HasName("PK_dining_tables");
        diningTable.Property(value => value.TenantId).HasColumnName("tenant_id");
        diningTable.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        diningTable.Property(value => value.Position).HasColumnName("position");
        diningTable.Property(value => value.Name).HasColumnName("name").HasMaxLength(RestaurantLimits.NameMaxLength);
        diningTable.Property(value => value.Seats).HasColumnName("seats");
        diningTable.Property(value => value.Shape).HasColumnName("shape").HasConversion<string>().HasMaxLength(16);
        diningTable.Property(value => value.X).HasColumnName("x").HasPrecision(9, 3);
        diningTable.Property(value => value.Z).HasColumnName("z").HasPrecision(9, 3);
        diningTable.Property(value => value.WidthM).HasColumnName("width_m").HasPrecision(9, 3);
        diningTable.Property(value => value.DepthM).HasColumnName("depth_m").HasPrecision(9, 3);
        diningTable.Property(value => value.RotationDeg).HasColumnName("rotation_deg").HasPrecision(6, 2);

        var element = modelBuilder.Entity<FloorElement>();
        element.ToTable("floor_elements", "pos");
        element.HasKey(value => new { value.TenantId, value.Id }).HasName("PK_floor_elements");
        element.Property(value => value.TenantId).HasColumnName("tenant_id");
        element.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        element.Property(value => value.Position).HasColumnName("position");
        element.Property(value => value.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(16);
        element.Property(value => value.Name).HasColumnName("name").HasMaxLength(RestaurantLimits.NameMaxLength);
        element.Property(value => value.X).HasColumnName("x").HasPrecision(9, 3);
        element.Property(value => value.Z).HasColumnName("z").HasPrecision(9, 3);
        element.Property(value => value.WidthM).HasColumnName("width_m").HasPrecision(9, 3);
        element.Property(value => value.DepthM).HasColumnName("depth_m").HasPrecision(9, 3);
        element.Property(value => value.RotationDeg).HasColumnName("rotation_deg").HasPrecision(6, 2);

        // table_id sin FK: una mesa libre se puede quitar y su cuenta vieja conserva table_name.
        var check = modelBuilder.Entity<TableCheck>();
        check.ToTable("table_checks", "pos");
        // PosUnitOfWork traduce su 23505 a restaurant.check.id_taken.
        check.HasKey(value => new { value.TenantId, value.Id }).HasName("PK_table_checks");
        check.Property(value => value.TenantId).HasColumnName("tenant_id");
        check.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(TableCheckIdConverter)
            .ValueGeneratedNever();
        check.Property(value => value.TableId).HasColumnName("table_id");
        check.Property(value => value.OpenedTableId).HasColumnName("opened_table_id");
        check.Property(value => value.TableName).HasColumnName("table_name").HasMaxLength(RestaurantLimits.NameMaxLength);
        check.Property(value => value.GuestCount).HasColumnName("guest_count");
        // tenancy.memberships(id), sin FK: otro módulo.
        check.Property(value => value.WaiterId).HasColumnName("waiter_id").HasConversion(MemberIdConverter);
        check.Property(value => value.WaiterName).HasColumnName("waiter_name").HasMaxLength(PosLimits.CashierNameMaxLength);
        check.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(10);
        check.Property(value => value.ItemsCount).HasColumnName("items_count").HasDefaultValue(0);
        check.Property(value => value.ReadyItemsCount).HasColumnName("ready_items_count").HasDefaultValue(0);
        check.Property(value => value.Currency).HasColumnName("currency").HasMaxLength(3);
        // Con default 0, un pod viejo sigue abriendo cuentas durante el rollout.
        check.Property(value => value.Total).HasColumnName("items_total").HasPrecision(14, 2).HasDefaultValue(0m);
        // Spec 913: con default 0, un pod viejo sigue insertando cuentas durante el rollout. El salón lista las cuentas sin cargar
        // sus platos, y por eso lo pagado se guarda también aquí.
        check.Property(value => value.PaidTotal).HasColumnName("paid_total").HasPrecision(14, 2).HasDefaultValue(0m);
        check.Ignore(value => value.RemainingTotal);
        check.Property(value => value.OpenedAt).HasColumnName("opened_at");
        check.Property(value => value.ClosedAt).HasColumnName("closed_at");
        check.Property(value => value.ClosedBy).HasColumnName("closed_by").HasConversion(MemberIdConverter);
        check.Property(value => value.BillRequestedAt).HasColumnName("bill_requested_at");
        // Una cuenta abierta por mesa: decide la carrera entre dos meseros. PosUnitOfWork lo traduce a
        // restaurant.table.occupied por este nombre.
        check.HasIndex(value => new { value.TenantId, value.TableId })
            .IsUnique()
            .HasFilter("status = 'Open'")
            .HasDatabaseName("IX_table_checks_one_open_per_table");
    }

    // Spec 907, «Persistencia». Las fotos del producto van sin FK a catalog, como en pos.sale_lines.
    private static void ConfigureKitchenRounds(ModelBuilder modelBuilder)
    {
        var check = modelBuilder.Entity<TableCheck>();
        check.HasMany(value => value.Rounds).WithOne()
            .HasForeignKey(round => new { round.TenantId, round.CheckId })
            .OnDelete(DeleteBehavior.Cascade);
        check.Navigation(value => value.Rounds).UsePropertyAccessMode(PropertyAccessMode.Field);

        var round = modelBuilder.Entity<KitchenRound>();
        round.ToTable("kitchen_rounds", "pos");
        // La clave la pone el cliente: PosUnitOfWork traduce su 23505 a restaurant.check.id_conflict.
        round.HasKey(value => new { value.TenantId, value.Id }).HasName("PK_kitchen_rounds");
        round.Property(value => value.TenantId).HasColumnName("tenant_id");
        round.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new KitchenRoundId(value))
            .ValueGeneratedNever();
        round.Property(value => value.CheckId)
            .HasColumnName("check_id")
            .HasConversion(id => id.Value, value => new TableCheckId(value));
        // La fija el agregado bajo el candado de la cuenta: sin índice único.
        round.Property(value => value.Position).HasColumnName("position");
        round.Property(value => value.WaiterId).HasColumnName("waiter_id").HasConversion(MemberIdConverter);
        round.Property(value => value.WaiterName).HasColumnName("waiter_name").HasMaxLength(PosLimits.CashierNameMaxLength);
        round.Property(value => value.SentAt).HasColumnName("sent_at");
        round.HasMany(value => value.Items).WithOne()
            .HasForeignKey(item => new { item.TenantId, item.RoundId })
            .OnDelete(DeleteBehavior.Cascade);
        round.Navigation(value => value.Items).UsePropertyAccessMode(PropertyAccessMode.Field);
        // Un filtro de Items: sin esto EF lo toma por otra relación.
        round.Ignore(value => value.KitchenItems);

        var item = modelBuilder.Entity<CheckItem>();
        item.ToTable("check_items", "pos");
        item.HasKey(value => new { value.TenantId, value.Id }).HasName("PK_check_items");
        item.Property(value => value.TenantId).HasColumnName("tenant_id");
        item.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(CheckItemIdConverter)
            .ValueGeneratedNever();
        item.Property(value => value.RoundId)
            .HasColumnName("round_id")
            .HasConversion(id => id.Value, value => new KitchenRoundId(value));
        item.Property(value => value.Position).HasColumnName("position");
        item.Property(value => value.VariantId).HasColumnName("variant_id");
        item.Property(value => value.ProductId).HasColumnName("product_id");
        item.Property(value => value.ProductCode).HasColumnName("product_code").HasMaxLength(60);
        item.Property(value => value.ProductName).HasColumnName("product_name").HasMaxLength(PosSaleLine.ProductNameMaxLength);
        item.Property(value => value.Quantity).HasColumnName("quantity").HasPrecision(10, 2);
        item.Property(value => value.UnitPrice).HasColumnName("unit_price").HasPrecision(14, 2);
        item.Property(value => value.PaidQuantity).HasColumnName("paid_quantity").HasPrecision(10, 2).HasDefaultValue(0m);
        item.Property(value => value.PaidAmount).HasColumnName("paid_amount").HasPrecision(14, 2).HasDefaultValue(0m);
        item.Property(value => value.TaxPercentage).HasColumnName("tax_percentage");
        item.Property(value => value.Note).HasColumnName("note").HasMaxLength(RestaurantLimits.ItemNoteMaxLength);
        item.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        item.Property(value => value.CancelReason).HasColumnName("cancel_reason").HasMaxLength(PosLimits.VoidReasonMaxLength);
        item.Property(value => value.CancelledAt).HasColumnName("cancelled_at");
        item.Property(value => value.CancelledBy).HasColumnName("cancelled_by").HasConversion(MemberIdConverter);
        // Con default false, un pod viejo que inserte durante el rollout no manda el plato fuera de cocina. Al revés
        // (goes_to_kitchen con default true) EF omitiría el false del INSERT.
        item.Property(value => value.SkipsKitchen).HasColumnName("skips_kitchen").HasDefaultValue(false);
        item.Property(value => value.ReadyAt).HasColumnName("ready_at");
        item.Property(value => value.ReadyBy).HasColumnName("ready_by").HasConversion(MemberIdConverter);
        item.Property(value => value.ServedAt).HasColumnName("served_at");
        item.Property(value => value.ServedBy).HasColumnName("served_by").HasConversion(MemberIdConverter);
        item.Ignore(value => value.LineTotal);
        // Las dos consultas de la cocina (spec 909). Ningún índice sobre (TenantId, RoundId): son las columnas de la FK y EF
        // quitaría o volvería parcial IX_check_items_tenant_id_round_id.
        item.HasIndex(value => value.TenantId, "IX_check_items_kitchen_pending")
            .HasFilter("status = 'Sent' AND NOT skips_kitchen");
        item.HasIndex(value => new { value.TenantId, value.CancelledAt }, "IX_check_items_cancelled")
            .HasFilter("status = 'Cancelled'");
        // Bootstrapper.CatalogVariantUsageChecker filtra por tenant y variante en cada GET y PUT de producto.
        item.HasIndex(value => new { value.TenantId, value.VariantId }).HasDatabaseName("IX_check_items_variant");
    }

    private static void ConfigureCashSession(ModelBuilder modelBuilder)
    {
        var session = modelBuilder.Entity<CashSession>();
        session.ToTable("cash_sessions", "pos", table =>
        {
            table.HasCheckConstraint("CK_cash_sessions_status", "status IN ('Open','Closed')");
            table.HasCheckConstraint("CK_cash_sessions_opening_float", "opening_float >= 0");
        });
        session.HasKey(value => value.Id);
        session.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new CashSessionId(value))
            .ValueGeneratedNever();
        session.Property(value => value.TenantId).HasColumnName("tenant_id");
        // tenancy.memberships(id), sin FK: otro módulo.
        session.Property(value => value.CashierId).HasColumnName("cashier_id").HasConversion(MemberIdConverter);
        session.Property(value => value.CashierName).HasColumnName("cashier_name").HasMaxLength(PosLimits.CashierNameMaxLength);
        // FK real a companies.companies, agregada a mano en la migración (spec, decisión 8): EF no
        // modela relaciones entre DbContext de módulos distintos.
        session.Property(value => value.CompanyId).HasColumnName("company_id");
        session.Property(value => value.CompanyName).HasColumnName("company_name").HasMaxLength(160);
        session.Property(value => value.CompanyTaxId).HasColumnName("company_tax_id").HasMaxLength(32);
        session.Property(value => value.CompanyDocumentType).HasColumnName("company_document_type").HasMaxLength(16).IsRequired();
        session.Property(value => value.CompanyAddress).HasColumnName("company_address").HasMaxLength(200);
        session.Property(value => value.CompanyPhone).HasColumnName("company_phone").HasMaxLength(32);
        // Spec 2026-11-17 R4. Sin el sentinel EF omite el false del INSERT y la base guarda true (precedente
        // stores.show_prices): la caja de una empresa sin IVA volvería a cobrarlo.
        session.Property(value => value.CompanyChargesVat)
            .HasColumnName("company_charges_vat")
            .HasDefaultValue(true)
            .HasSentinel(true);
        // Spec 2026-12-12: nullable, sin default; una caja anterior queda sin país y vende con la regla de Colombia.
        session.Property(value => value.CompanyCountry).HasColumnName("company_country").HasMaxLength(2);
        session.Property(value => value.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
        session.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(10);
        session.Property(value => value.OpeningFloat).HasColumnName("opening_float").HasPrecision(14, 2);
        session.Property(value => value.SalesCount).HasColumnName("sales_count");
        session.Property(value => value.VoidedCount).HasColumnName("voided_count");
        session.Property(value => value.SalesTotal).HasColumnName("sales_total").HasPrecision(14, 2);
        session.Property(value => value.CashTotal).HasColumnName("cash_total").HasPrecision(14, 2);
        session.Property(value => value.CardTotal).HasColumnName("card_total").HasPrecision(14, 2);
        session.Property(value => value.TransferTotal).HasColumnName("transfer_total").HasPrecision(14, 2);
        // Spec 911: la propina por medio, aparte de la venta. Con default 0 un pod viejo sigue insertando cajas en el rollout.
        session.Property(value => value.CashTipTotal).HasColumnName("cash_tip_total").HasPrecision(14, 2).HasDefaultValue(0m);
        session.Property(value => value.CardTipTotal).HasColumnName("card_tip_total").HasPrecision(14, 2).HasDefaultValue(0m);
        session.Property(value => value.TransferTipTotal)
            .HasColumnName("transfer_tip_total")
            .HasPrecision(14, 2)
            .HasDefaultValue(0m);
        session.Property(value => value.ExpectedCash).HasColumnName("expected_cash").HasPrecision(14, 2);
        session.Property(value => value.CountedCash).HasColumnName("counted_cash").HasPrecision(14, 2);
        session.Property(value => value.CashDifference).HasColumnName("cash_difference").HasPrecision(14, 2);
        session.Property(value => value.ClosingNote).HasColumnName("closing_note").HasMaxLength(PosLimits.NoteMaxLength);
        session.Property(value => value.OpenedAt).HasColumnName("opened_at");
        session.Property(value => value.ClosedAt).HasColumnName("closed_at");
        // Spec 2026-12-08: lo anulado después del cierre. Con default 0, un pod viejo sigue insertando cajas
        // durante el rollout, y 0 es el valor correcto de toda caja que ya existía.
        session.Property(value => value.VoidedAfterCloseCount)
            .HasColumnName("voided_after_close_count")
            .HasDefaultValue(0);
        session.Property(value => value.VoidedAfterCloseTotal)
            .HasColumnName("voided_after_close_total")
            .HasPrecision(14, 2)
            .HasDefaultValue(0m);
        session.Property(value => value.VoidedAfterCloseCashTotal)
            .HasColumnName("voided_after_close_cash_total")
            .HasPrecision(14, 2)
            .HasDefaultValue(0m);
        session.Property(value => value.VoidedAfterCloseCardTotal)
            .HasColumnName("voided_after_close_card_total")
            .HasPrecision(14, 2)
            .HasDefaultValue(0m);
        session.Property(value => value.VoidedAfterCloseTransferTotal)
            .HasColumnName("voided_after_close_transfer_total")
            .HasPrecision(14, 2)
            .HasDefaultValue(0m);
        session.Property(value => value.VoidedAfterCloseCashTipTotal)
            .HasColumnName("voided_after_close_cash_tip_total")
            .HasPrecision(14, 2)
            .HasDefaultValue(0m);
        session.Property(value => value.VoidedAfterCloseCardTipTotal)
            .HasColumnName("voided_after_close_card_tip_total")
            .HasPrecision(14, 2)
            .HasDefaultValue(0m);
        session.Property(value => value.VoidedAfterCloseTransferTipTotal)
            .HasColumnName("voided_after_close_transfer_tip_total")
            .HasPrecision(14, 2)
            .HasDefaultValue(0m);
        session.Property(value => value.Version).HasColumnName("version").IsConcurrencyToken();
        session.Property(value => value.CreatedAt).HasColumnName("created_at");
        session.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        session.Ignore(value => value.LiveExpectedCash);

        // Lo que de verdad impone "una caja abierta por cajero": dos aperturas simultáneas sólo las
        // frena la base. PosUnitOfWork lo traduce a pos.session.already_open por este nombre.
        session.HasIndex(value => new { value.TenantId, value.CashierId })
            .IsUnique()
            .HasFilter("status = 'Open'")
            .HasDatabaseName("IX_cash_sessions_one_open_per_cashier");
        session.HasIndex(value => new { value.TenantId, value.OpenedAt })
            .IsDescending(false, true)
            .HasDatabaseName("IX_cash_sessions_tenant_opened");
        session.HasIndex(value => value.CompanyId).HasDatabaseName("IX_cash_sessions_company");
    }

    private static void ConfigureSale(ModelBuilder modelBuilder)
    {
        var sale = modelBuilder.Entity<PosSale>();
        sale.ToTable("sales", "pos", table =>
            table.HasCheckConstraint("CK_sales_status", "status IN ('Completed','Voided')"));
        // PK_sales: PosUnitOfWork traduce su 23505 a pos.sale.id_taken.
        sale.HasKey(value => value.Id);
        sale.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new PosSaleId(value))
            .ValueGeneratedNever();
        sale.Property(value => value.TenantId).HasColumnName("tenant_id");
        sale.Property(value => value.CashSessionId)
            .HasColumnName("cash_session_id")
            .HasConversion(id => id.Value, value => new CashSessionId(value));
        sale.Property(value => value.CashierId).HasColumnName("cashier_id").HasConversion(MemberIdConverter);
        sale.Property(value => value.RequestFingerprint).HasColumnName("request_fingerprint").HasColumnType("character(64)");
        sale.Property(value => value.SaleNumber).HasColumnName("sale_number").HasMaxLength(20);
        // Siempre null en el MVP; sin FK (spec, decisión 35).
        sale.Property(value => value.CustomerId).HasColumnName("customer_id");
        sale.Property(value => value.CustomerName).HasColumnName("customer_name").HasMaxLength(160);
        sale.Property(value => value.CustomerIdentificationType).HasColumnName("customer_identification_type").HasMaxLength(10);
        sale.Property(value => value.CustomerIdentificationNumber).HasColumnName("customer_identification_number").HasMaxLength(32);
        sale.Property(value => value.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
        // La regla de redondeo con que se cobró la venta (spec 2026-10-27 §4): dos columnas nulas, que EF lee
        // y escribe por el campo. Nulas = venta anterior a la regla. El modo viaja por nombre.
        sale.Ignore(value => value.PriceRounding);
        sale.Property<int?>("_priceRoundingDecimals")
            .HasColumnName("price_rounding_decimals")
            .HasColumnType("smallint");
        sale.Property<PriceRoundingMode?>("_priceRoundingMode")
            .HasColumnName("price_rounding_mode")
            .HasConversion<string>()
            .HasMaxLength(16);
        sale.Property(value => value.Subtotal).HasColumnName("subtotal").HasPrecision(14, 2);
        sale.Property(value => value.TaxAmount).HasColumnName("tax_amount").HasPrecision(14, 2);
        sale.Property(value => value.DiscountAmount).HasColumnName("discount_amount").HasPrecision(14, 2);
        sale.Property(value => value.Total).HasColumnName("total").HasPrecision(14, 2);
        sale.Property(value => value.ChangeAmount).HasColumnName("change_amount").HasPrecision(14, 2);
        sale.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(10);
        sale.Property(value => value.VoidReason).HasColumnName("void_reason").HasMaxLength(PosLimits.VoidReasonMaxLength);
        sale.Property(value => value.VoidedAt).HasColumnName("voided_at");
        sale.Property(value => value.VoidedBy).HasColumnName("voided_by").HasConversion(MemberIdConverter);
        sale.Property(value => value.CreatedAt).HasColumnName("created_at");
        // Spec 911: la propina aparte del total, y de qué cuenta de mesa salió la venta. Con default 0 un pod viejo sigue
        // vendiendo en mostrador durante el rollout.
        sale.Property(value => value.TipAmount).HasColumnName("tip_amount").HasPrecision(14, 2).HasDefaultValue(0m);
        sale.Property(value => value.TableCheckId).HasColumnName("table_check_id").HasConversion(TableCheckIdConverter);
        // No es único: dividir la cuenta (rebanada 5) deja varias ventas por cuenta.
        sale.HasOne<TableCheck>()
            .WithMany()
            .HasForeignKey(value => new { value.TenantId, value.TableCheckId })
            .OnDelete(DeleteBehavior.Restrict);

        sale.HasOne<CashSession>()
            .WithMany()
            .HasForeignKey(value => value.CashSessionId)
            .OnDelete(DeleteBehavior.Restrict);
        sale.HasMany(value => value.Lines)
            .WithOne()
            .HasForeignKey(line => line.SaleId)
            .OnDelete(DeleteBehavior.Cascade);
        sale.HasMany(value => value.Payments)
            .WithOne()
            .HasForeignKey(payment => payment.SaleId)
            .OnDelete(DeleteBehavior.Cascade);
        // Una venta sin sus líneas o sus pagos no se puede mostrar ni anular: siempre viajan juntas.
        sale.Navigation(value => value.Lines).UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();
        sale.Navigation(value => value.Payments).UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();

        // El contador es atómico: un 23505 aquí es un bug y se relanza sin traducir (500).
        sale.HasIndex(value => new { value.TenantId, value.SaleNumber })
            .IsUnique()
            .HasDatabaseName("IX_sales_tenant_number");
        sale.HasIndex(value => new { value.CashSessionId, value.CreatedAt }).HasDatabaseName("IX_sales_session");
        sale.HasIndex(value => new { value.TenantId, value.CreatedAt })
            .IsDescending(false, true)
            .HasDatabaseName("IX_sales_tenant_created");
        // Queda para el filtro de ventas por cliente (fuera de alcance hoy): parcial porque la mayoría de las
        // ventas son de mostrador y no llevan cliente. Sin FK a customers (decisión 8): el cliente es de otro
        // módulo y la venta guarda su foto, así que el índice es lo único que respalda la columna.
        sale.HasIndex(value => new { value.TenantId, value.CustomerId })
            .HasFilter("customer_id IS NOT NULL")
            .HasDatabaseName("IX_sales_tenant_customer");
    }

    private static void ConfigureSaleLine(ModelBuilder modelBuilder)
    {
        var line = modelBuilder.Entity<PosSaleLine>();
        line.ToTable("sale_lines", "pos");
        line.HasKey(value => value.Id);
        line.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new PosSaleLineId(value))
            .ValueGeneratedNever();
        line.Property(value => value.SaleId)
            .HasColumnName("sale_id")
            .HasConversion(id => id.Value, value => new PosSaleId(value));
        line.Property(value => value.Position).HasColumnName("position");
        // catalog.product_variants(id) y catalog.products(id), sin FK: la venta guarda snapshot y una
        // variante o un producto borrados no invalidan un ticket.
        line.Property(value => value.VariantId).HasColumnName("variant_id");
        line.Property(value => value.ProductId).HasColumnName("product_id");
        line.Property(value => value.ProductCode).HasColumnName("product_code").HasMaxLength(60);
        line.Property(value => value.ProductName).HasColumnName("product_name").HasMaxLength(PosSaleLine.ProductNameMaxLength);
        line.Property(value => value.Quantity).HasColumnName("quantity").HasPrecision(10, 2);
        line.Property(value => value.UnitPrice).HasColumnName("unit_price").HasPrecision(14, 2);
        line.Property(value => value.DiscountPercentage).HasColumnName("discount_percentage").HasPrecision(5, 2);
        line.Property(value => value.TaxPercentage).HasColumnName("tax_percentage");
        line.Property(value => value.DiscountAmount).HasColumnName("discount_amount").HasPrecision(14, 2);
        line.Property(value => value.TaxAmount).HasColumnName("tax_amount").HasPrecision(14, 2);
        line.Property(value => value.Subtotal).HasColumnName("subtotal").HasPrecision(14, 2);
        // Costo congelado al vender (spec 2026-11-10 §4.2): los tres nulos para las ventas anteriores.
        line.Property(value => value.UnitCost).HasColumnName("unit_cost").HasPrecision(18, 2);
        line.Property(value => value.CostSource)
            .HasColumnName("cost_source")
            .HasConversion<string>()
            .HasMaxLength(20);
        line.Property(value => value.CostCapturedAt).HasColumnName("cost_captured_at");
        // Spec 913: el plato que pagó la línea, sin FK (la clave de check_items lleva tenant_id y sale_lines no lo tiene) ni
        // índice: sólo se lee con la venta.
        line.Property(value => value.CheckItemId).HasColumnName("check_item_id").HasConversion(CheckItemIdConverter);
        line.Ignore(value => value.LineTotal);
        line.HasIndex(value => new { value.SaleId, value.Position }).IsUnique();
        // La consulta de uso de Catalog (Bootstrapper.CatalogVariantUsageChecker) filtra
        // pos.sale_lines por variant_id en cada GET y PUT de producto: sin índice recorre todas las líneas.
        line.HasIndex(value => value.VariantId).HasDatabaseName("IX_sale_lines_variant");
    }

    private static void ConfigurePayment(ModelBuilder modelBuilder)
    {
        var payment = modelBuilder.Entity<PosPayment>();
        payment.ToTable("sale_payments", "pos", table =>
            table.HasCheckConstraint("CK_sale_payments_method", "method IN ('Cash','Card','Transfer')"));
        payment.HasKey(value => value.Id);
        payment.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new PosPaymentId(value))
            .ValueGeneratedNever();
        payment.Property(value => value.SaleId)
            .HasColumnName("sale_id")
            .HasConversion(id => id.Value, value => new PosSaleId(value));
        payment.Property(value => value.Position).HasColumnName("position");
        payment.Property(value => value.Method).HasColumnName("method").HasConversion<string>().HasMaxLength(10);
        payment.Property(value => value.Amount).HasColumnName("amount").HasPrecision(14, 2);
        payment.Property(value => value.TipAmount).HasColumnName("tip_amount").HasPrecision(14, 2).HasDefaultValue(0m);
        payment.Ignore(value => value.PaidAmount);
        payment.Property(value => value.Tendered).HasColumnName("tendered").HasPrecision(14, 2);
        payment.Property(value => value.Reference).HasColumnName("reference").HasMaxLength(PosLimits.ReferenceMaxLength);
        payment.HasIndex(value => new { value.SaleId, value.Position }).IsUnique();
    }

    private static void ConfigureCounter(ModelBuilder modelBuilder)
    {
        var counter = modelBuilder.Entity<PosSaleNumberCounter>();
        counter.ToTable("sale_number_counters", "pos");
        counter.HasKey(value => value.TenantId);
        counter.Property(value => value.TenantId).HasColumnName("tenant_id").ValueGeneratedNever();
        counter.Property(value => value.NextValue).HasColumnName("next_value");
    }

    private static void ConfigureOutboxProjection(ModelBuilder modelBuilder)
    {
        var outbox = modelBuilder.Entity<PosOutboxMessage>();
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

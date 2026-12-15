using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Audit.Domain;
using Modules.Audit.Infrastructure.Persistence;
using Modules.Store.Domain;

namespace Modules.Store.Infrastructure.Persistence;

public sealed class StoreDbContext(DbContextOptions<StoreDbContext> options)
    : DbContext(options)
{
    public const string Schema = "store";

    // Sombra que el dominio no conoce: el orden de las monedas y de los puntos de recogida.
    internal const string PositionColumn = "position";

    public DbSet<OnlineStore> Stores => Set<OnlineStore>();

    public DbSet<StoreDomain> Domains => Set<StoreDomain>();

    public DbSet<StoreOrderConsent> OrderConsents => Set<StoreOrderConsent>();

    // Proyección de escritura de audit.entries (ExcludeFromMigrations): el módulo Audit es dueño de la tabla.
    internal DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    // Proyección de escritura de platform.outbox_messages (ExcludeFromMigrations): Tenancy es dueño de la tabla.
    internal DbSet<OutboxRecord> Outbox => Set<OutboxRecord>();

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        SyncDerivedColumns();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        SyncDerivedColumns();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        AuditDbContext.ConfigureEntry(modelBuilder, ownsTable: false);
        ConfigureStore(modelBuilder);
        ConfigureDomain(modelBuilder);
        ConfigureOrderConsent(modelBuilder);
        ConfigureOutboxProjection(modelBuilder);
    }

    // La posición de cada moneda y de cada punto se deriva del agregado y no tiene propiedad en el dominio: se escribe acá, justo antes de guardar,
    // para que ningún llamador tenga que acordarse de ella.
    private void SyncDerivedColumns()
    {
        ChangeTracker.DetectChanges();

        foreach (var entry in ChangeTracker.Entries<OnlineStore>()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified))
        {
            SyncPositions(entry.Entity.Currencies);
            SyncPositions(entry.Entity.PickupPoints);
        }
    }

    private void SyncPositions(IEnumerable<object> items)
    {
        var position = 0;
        foreach (var item in items)
        {
            Entry(item).Property(PositionColumn).CurrentValue = position++;
        }
    }

    // Los enums van como texto de 16 y los `version` como bigint fijado a mano: un cambio futuro del tipo CLR no cambia el esquema.
    // Los CHECK repiten lo que el dominio ya valida, para que la base no dependa de quien escribe.
    private static void ConfigureStore(ModelBuilder modelBuilder)
    {
        var store = modelBuilder.Entity<OnlineStore>();
        store.ToTable("stores", Schema, table =>
        {
            table.HasCheckConstraint("CK_stores_pricing_mode", "pricing_mode IN ('RetailOnly','QuantityScales')");
            table.HasCheckConstraint(
                "CK_stores_colors",
                "(primary_color IS NULL OR primary_color ~ '^#[0-9A-F]{6}$')"
                + " AND (on_primary_color IS NULL OR on_primary_color ~ '^#[0-9A-F]{6}$')"
                + " AND (accent_text_color IS NULL OR accent_text_color ~ '^#[0-9A-F]{6}$')");
        });
        store.HasKey(value => value.TenantId);
        store.Property(value => value.TenantId).HasColumnName("tenant_id").ValueGeneratedNever();
        store.Property(value => value.Slug).HasColumnName("slug").HasMaxLength(40);
        store.Property(value => value.IsPublished).HasColumnName("is_published");
        store.Property(value => value.PublishedAt).HasColumnName("published_at");
        store.Property(value => value.Name).HasColumnName("name").HasMaxLength(80);
        store.Property(value => value.PrimaryColor).HasColumnName("primary_color").HasMaxLength(7);
        store.Property(value => value.OnPrimaryColor).HasColumnName("on_primary_color").HasMaxLength(7);
        store.Property(value => value.AccentTextColor).HasColumnName("accent_text_color").HasMaxLength(7);
        // Spec 2026-12-05: las dos versiones del banner, sin FK hacia Storage (otro esquema). desktop_banner_file_id es la columna
        // banner_file_id renombrada (migración DesktopAndMobileStoreBanner).
        store.Property(value => value.DesktopBannerFileId).HasColumnName("desktop_banner_file_id");
        store.Property(value => value.MobileBannerFileId).HasColumnName("mobile_banner_file_id");
        store.Property(value => value.BannerText).HasColumnName("banner_text").HasMaxLength(200);
        // Spec 2026-12-05: sin FK hacia Storage (otro esquema, como el banner).
        store.Property(value => value.IconFileId).HasColumnName("icon_file_id");

        // Required: con todas las columnas en null EF devolvería un Contact nulo, y el dominio nunca lo es.
        store.OwnsOne(value => value.Contact, contact =>
        {
            contact.Property(value => value.WhatsApp).HasColumnName("whatsapp").HasMaxLength(32);
            contact.Property(value => value.Address).HasColumnName("address").HasMaxLength(200);
            contact.Property(value => value.Schedule).HasColumnName("schedule").HasMaxLength(200);
            contact.Property(value => value.InstagramUrl).HasColumnName("instagram_url").HasMaxLength(500);
            contact.Property(value => value.FacebookUrl).HasColumnName("facebook_url").HasMaxLength(500);
            contact.Property(value => value.TiktokUrl).HasColumnName("tiktok_url").HasMaxLength(500);
        });
        store.Navigation(value => value.Contact).IsRequired();

        // Los dos default son el valor inicial del contrato (las tiendas existentes quedan con contra entrega y sin transferencia).
        // ValueGeneratedNever: Configure reemplaza la instancia owned, y con el valor generado por la base EF omite la columna cuyo valor
        // nuevo es el centinela, así que el cambio no se guardaría. El DEFAULT queda en la base para las filas que no lo escriben.
        store.OwnsOne(value => value.PaymentMethods, methods =>
        {
            methods.Property(value => value.CashOnDelivery)
                .HasColumnName("payment_cash_on_delivery")
                .HasDefaultValue(true)
                .ValueGeneratedNever();
            methods.Property(value => value.Transfer)
                .HasColumnName("payment_transfer")
                .HasDefaultValue(false)
                .ValueGeneratedNever();
            methods.Property(value => value.PayInStore)
                .HasColumnName("payment_pay_in_store")
                .HasDefaultValue(false)
                .ValueGeneratedNever();
        });
        store.Navigation(value => value.PaymentMethods).IsRequired();

        // Los mismos motivos que en los métodos de pago: el default es el valor inicial de las tiendas existentes (envío a domicilio
        // prendido, recoger en tienda apagado) y ValueGeneratedNever hace que el false nuevo de delivery_home sí se guarde.
        store.OwnsOne(value => value.DeliveryMethods, methods =>
        {
            methods.Property(value => value.HomeDelivery)
                .HasColumnName("delivery_home")
                .HasDefaultValue(true)
                .ValueGeneratedNever();
            methods.Property(value => value.StorePickup)
                .HasColumnName("delivery_store_pickup")
                .HasDefaultValue(false)
                .ValueGeneratedNever();
        });
        store.Navigation(value => value.DeliveryMethods).IsRequired();

        // Los mismos motivos: las tiendas existentes siguen exigiendo el correo y el documento, y el false nuevo tiene que
        // guardarse.
        store.OwnsOne(value => value.CheckoutFields, fields =>
        {
            fields.Property(value => value.EmailRequired)
                .HasColumnName("checkout_email_required")
                .HasDefaultValue(true)
                .ValueGeneratedNever();
            fields.Property(value => value.DocumentRequired)
                .HasColumnName("checkout_document_required")
                .HasDefaultValue(true)
                .ValueGeneratedNever();
        });
        store.Navigation(value => value.CheckoutFields).IsRequired();

        store.Property(value => value.DataPolicyUrl).HasColumnName("data_policy_url").HasMaxLength(500);
        store.Property(value => value.DataPolicySetAt).HasColumnName("data_policy_set_at");
        store.Property(value => value.PricingMode)
            .HasColumnName("pricing_mode")
            .HasConversion<string>()
            .HasMaxLength(16);
        store.Property(value => value.PrimaryCurrency).HasColumnName("primary_currency").HasMaxLength(3);

        // El centinela es true (no el false del CLR): con el default de la base, EF omitiría del INSERT un false recién asignado y la base
        // pondría true, así que una tienda nueva guardada con los precios apagados los leería encendidos (spec 2026-11-10, B1).
        store.Property(value => value.ShowPrices).HasColumnName("show_prices").HasDefaultValue(true).HasSentinel(true);

        // Sin FK a tenancy: los módulos no se cruzan por clave foránea; Application valida que sea un miembro activo.
        store.Property(value => value.AdvisorMembershipId).HasColumnName("advisor_membership_id");

        // Arreglos nativos de Postgres: el orden de la lista es el de la pantalla y un arreglo lo conserva sin columna extra.
        store.Property(value => value.SalesCountries)
            .HasColumnName("sales_countries")
            .HasColumnType("character varying(2)[]")
            .HasDefaultValueSql("'{}'")
            .HasField("_salesCountries");
        store.Property(value => value.FeaturedCategoryIds)
            .HasColumnName("featured_category_ids")
            .HasColumnType("uuid[]")
            .HasDefaultValueSql("'{}'")
            .HasField("_featuredCategoryIds");

        store.Property(value => value.Version)
            .HasColumnName("version")
            .HasColumnType("bigint")
            .IsConcurrencyToken();
        store.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        store.Property(value => value.UpdatedBy).HasColumnName("updated_by");

        // Único sólo entre los que tienen slug: una tienda sin configurar no lo ocupa.
        store.HasIndex(value => value.Slug)
            .IsUnique()
            .HasFilter("slug IS NOT NULL")
            .HasDatabaseName("IX_stores_slug");

        ConfigureCurrencies(store);
        ConfigurePickupPoints(store);
    }

    // Colección owned en tabla propia, como las cuentas bancarias de Suppliers: reemplazar la lista borra las filas que ya no están
    // y no deja huérfanas. La clave es (tenant, moneda), pero EF lee las monedas ordenadas por ella; el orden que importa es el
    // guardado en `position`, y el repositorio lo restituye al cargar.
    private static void ConfigureCurrencies(EntityTypeBuilder<OnlineStore> store)
    {
        store.OwnsMany(value => value.Currencies, currency =>
        {
            currency.ToTable("store_currencies", Schema, table =>
            {
                table.HasCheckConstraint("CK_store_currencies_account_currency", "billing_currency = currency");
                table.HasCheckConstraint("CK_store_currencies_shipping_price", "shipping_price >= 0");
            });
            currency.WithOwner().HasForeignKey("tenant_id");
            currency.Property(value => value.Currency).HasColumnName("currency").HasMaxLength(3);
            currency.HasKey("tenant_id", nameof(StoreCurrency.Currency));
            currency.Property<int>(PositionColumn).HasColumnName(PositionColumn);
            // El default es el valor inicial del contrato para las monedas que ya existen. ValueGeneratedNever, como los métodos de
            // pago: Configure reemplaza la instancia owned, y con el valor generado por la base EF omite la columna cuyo valor nuevo
            // es el centinela, así que volver a envío gratis (0) no se guardaría.
            currency.Property(value => value.ShippingPrice)
                .HasColumnName("shipping_price")
                .HasPrecision(14, 2)
                .HasDefaultValue(0m)
                .ValueGeneratedNever();

            currency.OwnsOne(value => value.BillingAccount, account =>
            {
                account.Property(value => value.CompanyId).HasColumnName("billing_company_id");
                // Banco y número nullable (spec 2026-11-17 §4.3): null los dos es la empresa sin cuenta. El CHECK de la moneda
                // se queda: la moneda de la cuenta sigue siendo la de la entrada.
                account.Property(value => value.BankName).HasColumnName("billing_bank_name").HasMaxLength(120);
                account.Property(value => value.AccountNumber).HasColumnName("billing_account_number").HasMaxLength(32);
                account.Property(value => value.Currency).HasColumnName("billing_currency").HasMaxLength(3);
            });
            currency.Navigation(value => value.BillingAccount).IsRequired();
        });
        store.Navigation(value => value.Currencies).UsePropertyAccessMode(PropertyAccessMode.Field);
    }

    // Colección owned en tabla propia, como las monedas; la clave es el id del punto y el orden, `position`.
    private static void ConfigurePickupPoints(EntityTypeBuilder<OnlineStore> store)
    {
        store.OwnsMany(value => value.PickupPoints, point =>
        {
            point.ToTable("store_pickup_points", Schema);
            point.WithOwner().HasForeignKey("tenant_id");
            point.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
            point.HasKey(value => value.Id);
            point.HasIndex("tenant_id").HasDatabaseName("IX_store_pickup_points_tenant");
            point.Property<int>(PositionColumn).HasColumnName(PositionColumn);
            point.Property(value => value.Name).HasColumnName("name").HasMaxLength(StorePickupPoint.NameMaxLength);
            point.Property(value => value.Address).HasColumnName("address").HasMaxLength(StorePickupPoint.AddressMaxLength);
            point.Property(value => value.Country).HasColumnName("country").HasMaxLength(2);
            point.Property(value => value.DepartmentId).HasColumnName("department_id");
            point.Property(value => value.DepartmentName).HasColumnName("department_name").HasMaxLength(StorePlace.NameMaxLength);
            point.Property(value => value.CityId).HasColumnName("city_id");
            point.Property(value => value.CityName).HasColumnName("city_name").HasMaxLength(StorePlace.NameMaxLength);
            point.Property(value => value.Schedule).HasColumnName("schedule").HasMaxLength(StorePickupPoint.ScheduleMaxLength);
            point.Property(value => value.IsActive).HasColumnName("is_active");
        });
        store.Navigation(value => value.PickupPoints).UsePropertyAccessMode(PropertyAccessMode.Field);
    }

    private static void ConfigureDomain(ModelBuilder modelBuilder)
    {
        var domain = modelBuilder.Entity<StoreDomain>();
        domain.ToTable("store_domains", Schema);
        domain.HasKey(value => value.Hostname);
        domain.Property(value => value.Hostname)
            .HasColumnName("hostname")
            .HasMaxLength(StoreDomain.HostnameMaxLength)
            .ValueGeneratedNever();
        domain.Property(value => value.TenantId).HasColumnName("tenant_id");
        domain.Property(value => value.Kind)
            .HasColumnName("kind")
            .HasConversion<string>()
            .HasMaxLength(16);
        domain.Property(value => value.CreatedAt).HasColumnName("created_at");
        domain.HasIndex(value => value.TenantId).HasDatabaseName("IX_store_domains_tenant");
    }

    private static void ConfigureOrderConsent(ModelBuilder modelBuilder)
    {
        var entity = modelBuilder.Entity<StoreOrderConsent>();
        entity.ToTable("order_consents", Schema);
        entity.HasKey(value => value.OrderId).HasName("PK_order_consents");
        entity.Property(value => value.OrderId).HasColumnName("order_id").ValueGeneratedNever();
        entity.Property(value => value.TenantId).HasColumnName("tenant_id");
        entity.HasIndex(value => value.TenantId).HasDatabaseName("IX_order_consents_tenant");

        entity.OwnsOne(value => value.Consent, consent =>
        {
            consent.Property(value => value.At).HasColumnName("accepted_at");
            consent.Property(value => value.Ip).HasColumnName("visitor_ip").HasMaxLength(45);
            consent.Property(value => value.PolicyUrl).HasColumnName("policy_url").HasMaxLength(500);
            consent.Property(value => value.PolicySetAt).HasColumnName("policy_set_at");
        });
        entity.Navigation(value => value.Consent).IsRequired();
    }

    // Copia de IdentityDbContext.ConfigureOutboxProjection: se escribe, pero la tabla no se migra desde acá. Las columnas NOT NULL
    // salen de InitialPlatform.
    private static void ConfigureOutboxProjection(ModelBuilder modelBuilder)
    {
        var outbox = modelBuilder.Entity<OutboxRecord>();
        outbox.ToTable("outbox_messages", "platform", table => table.ExcludeFromMigrations());
        outbox.HasKey(value => value.Id);
        outbox.Property(value => value.Id).HasColumnName("id");
        outbox.Property(value => value.EventName).HasColumnName("event_name").HasMaxLength(200);
        outbox.Property(value => value.PayloadJson).HasColumnName("payload").HasColumnType("jsonb");
        outbox.Property(value => value.CorrelationId).HasColumnName("correlation_id").HasMaxLength(100);
        outbox.Property(value => value.OccurredAt).HasColumnName("occurred_at");
        outbox.Property(value => value.Attempts).HasColumnName("attempts");
    }
}

using Microsoft.EntityFrameworkCore;
using Modules.Companies.Domain;

namespace Modules.Companies.Infrastructure.Persistence;

public sealed class CompaniesDbContext(DbContextOptions<CompaniesDbContext> options)
    : DbContext(options)
{
    public DbSet<Company> Companies => Set<Company>();

    internal DbSet<CompaniesOutboxMessage> Outbox => Set<CompaniesOutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ConfigureCompany(modelBuilder);
        ConfigureOutboxProjection(modelBuilder);
    }

    private static void ConfigureCompany(ModelBuilder modelBuilder)
    {
        var company = modelBuilder.Entity<Company>();
        company.ToTable("companies", "companies", table =>
        {
            // En Colombia la ciudad sale del catalogo (city_id) y nunca lleva texto libre; fuera
            // de Colombia es al reves. El subconjunto de tipos por pais NO va aca: es regla de
            // dominio que crece por pais y una constraint pediria una migracion por cada cambio.
            table.HasCheckConstraint(
                "CK_companies_city_lane",
                "(country = 'CO' AND city_id IS NOT NULL AND city_name IS NULL AND region_id IS NULL) OR " +
                "(country <> 'CO' AND city_id IS NULL AND city_name IS NOT NULL)");
            table.HasCheckConstraint(
                "CK_companies_document_type",
                "document_type IN ('NIT','CC','CE','PASAPORTE','NIF','NIE','TAX_ID','CED_FIS','DIMEX','CED_JUR')");
        });
        company.HasKey(value => value.Id);
        company.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new CompanyId(value))
            .ValueGeneratedNever();
        company.Property(value => value.TenantId).HasColumnName("tenant_id");
        company.Property(value => value.Name)
            .HasColumnName("name")
            .HasMaxLength(Company.NameMaxLength);
        company.Property(value => value.TaxId)
            .HasColumnName("tax_id")
            .HasMaxLength(Company.TaxIdMaxLength);

        company.Property(value => value.Country)
            .HasColumnName("country")
            .HasMaxLength(Company.CountryLength);
        company.Property(value => value.DocumentType)
            .HasColumnName("document_type")
            .HasConversion(type => type.ToWire(), wire => CompanyDocumentTypes.Parse(wire))
            .HasMaxLength(16);
        company.Property(value => value.CityName)
            .HasColumnName("city_name")
            .HasMaxLength(Company.CityNameMaxLength);

        // La región (provincia) de una empresa de afuera: referencia blanda a geography.regions, sin FK entre esquemas.
        // Nula en Colombia (lo respalda el CHECK de arriba).
        company.Property(value => value.RegionId).HasColumnName("region_id");

        // FK a geography.cities(id) — otro schema, de otro modulo, de otro DbContext.
        // CompaniesDbContext no la modela con HasOne<City>(): EF Core no soporta una relacion
        // hacia una entidad que no esta en el mismo ModelBuilder, asi que la FK real se agrega a
        // mano con migrationBuilder.AddForeignKey en la migracion, no aca. Mismo criterio que
        // CustomersDbContext.ConfigureCustomer con Customer.CityId.
        company.Property(value => value.CityId).HasColumnName("city_id");
        company.HasIndex(value => value.CityId).HasDatabaseName("IX_companies_city");

        company.Property(value => value.IsActive).HasColumnName("is_active");
        company.Property(value => value.Phone)
            .HasColumnName("phone")
            .HasMaxLength(CompanyContactInfo.PhoneMaxLength);
        company.Property(value => value.Email)
            .HasColumnName("email")
            .HasMaxLength(CompanyContactInfo.EmailMaxLength);
        company.Property(value => value.Address)
            .HasColumnName("address")
            .HasMaxLength(CompanyContactInfo.AddressMaxLength);
        company.Property(value => value.Version)
            .HasColumnName("version")
            .IsConcurrencyToken();
        company.Property(value => value.CreatedAt).HasColumnName("created_at");
        company.Property(value => value.UpdatedAt).HasColumnName("updated_at");

        // Default true en la base para que las empresas existentes sigan cobrando IVA (spec
        // 2026-11-17 §5.1). El sentinel es obligatorio: sin él EF omite el `false` del INSERT —es
        // el valor CLR por defecto— y la base guarda true (precedente: stores.show_prices).
        company.Property(value => value.ChargesVat)
            .HasColumnName("charges_vat")
            .HasDefaultValue(true)
            .HasSentinel(true);
        company.HasIndex(value => value.TenantId).HasDatabaseName("IX_companies_tenant");

        // GIN trigram, no btree: CompanyRepository.SearchAsync filtra `Name` con
        // `ILIKE '%termino%'` (comodin a ambos lados), y un btree normal solo acelera un
        // prefijo, no un "contains". Mismo razonamiento que `IX_customers_name_trgm`.
        company.HasIndex(value => value.Name)
            .HasDatabaseName("IX_companies_name_trgm")
            .HasMethod("gin")
            .HasOperators("gin_trgm_ops");

        // La columna account_number y su IX_companies_tenant_account_number se fueron en EMP-08.
        // El indice hacia cumplir que dos empresas del mismo tenant no compartieran numero de
        // cuenta, y esa regla no salia de ningun requisito: RF-091 pide "registrar los datos de la
        // empresa, incluido el numero de cuenta" y nada mas. La unicidad que quedo —que una
        // empresa no repita la misma cuenta— es invariante del agregado y se comprueba en memoria.
        ConfigureBankAccounts(company);
        ConfigureWithholdingTaxRates(company);
    }

    // Las tasas municipales asignadas (spec ReteICA por empresa §7.3): sólo el id de la tasa, sin FK a catalog (Companies
    // nunca referencia Catalog). El índice (tenant_id, tax_rate_id) responde «¿alguna empresa usa esta tasa?» sin recorrer
    // la tabla. Calcado de customers.customer_tax_rates.
    private static void ConfigureWithholdingTaxRates(
        Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Company> company) =>
        company.OwnsMany<CompanyTaxRate>("_withholdingTaxRates", rate =>
        {
            rate.ToTable("company_withholding_tax_rates", "companies");
            rate.WithOwner().HasForeignKey("CompanyId");
            rate.Property<CompanyId>("CompanyId")
                .HasColumnName("company_id")
                .HasConversion(id => id.Value, value => new CompanyId(value))
                .ValueGeneratedNever();
            rate.Property(value => value.TenantId).HasColumnName("tenant_id");
            // Clave asignada por el cliente: sin ValueGeneratedNever, EF toma una fila nueva de una empresa rastreada como
            // Modified (UPDATE de 0 filas -> 412) en vez de Added. Mismo motivo que en customer_tax_rates.
            rate.Property(value => value.TaxRateId).HasColumnName("tax_rate_id").ValueGeneratedNever();
            rate.HasKey("CompanyId", nameof(CompanyTaxRate.TaxRateId)).HasName("PK_company_withholding_tax_rates");
            rate.HasIndex(value => new { value.TenantId, value.TaxRateId })
                .HasDatabaseName("IX_company_withholding_tax_rates_tenant_tax_rate");
        });

    /// <summary>
    /// Las cuentas bancarias, como coleccion **owned** en tabla propia.
    ///
    /// Owned y no una entidad con su propio DbSet porque una cuenta no existe fuera de su empresa
    /// y nadie la referencia desde afuera. Eso le da a EF la semantica que el PUT necesita gratis:
    /// asignar la coleccion entera borra las filas que ya no estan e inserta las nuevas, sin que
    /// el handler tenga que reconciliar fila por fila.
    ///
    /// La clave primaria la gestiona EF por convencion (owner + ordinal en shadow state). Deliberado:
    /// una clave propia visible al dominio seria un id que alguien terminaria usando como
    /// referencia estable, y no lo es — un PUT que reordene las cuentas las reescribe todas.
    /// </summary>
    private static void ConfigureBankAccounts(
        Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Company> company) =>
        company.OwnsMany(value => value.BankAccounts, account =>
        {
            account.ToTable("company_bank_accounts", "companies");
            account.WithOwner().HasForeignKey("company_id");

            // La clave que EF crea por convencion se llama "Id"; renombrarla a ordinal la deja en
            // snake_case como el resto del esquema y dice lo que es. No la ve el dominio: es
            // shadow state, y ningun consumidor la recibe.
            account.Property<int>("Id").HasColumnName("ordinal");
            account.Property(value => value.BankName)
                .HasColumnName("bank_name")
                .HasMaxLength(CompanyBankAccount.BankNameMaxLength);
            account.Property(value => value.AccountNumber)
                .HasColumnName("account_number")
                .HasMaxLength(CompanyBankAccount.AccountNumberMaxLength);
            account.Property(value => value.Currency)
                .HasColumnName("currency")
                // varchar(3) y no char(3): character() rellena con espacios a la derecha, asi que
                // una comparacion contra "COP" dependeria de que el driver recorte. El dominio ya
                // garantiza que siempre son tres letras exactas.
                .HasMaxLength(CompanyBankAccount.CurrencyLength);
            account.Property(value => value.BankCode)
                .HasColumnName("bank_code")
                .HasMaxLength(CompanyBankAccount.BankCodeMaxLength);
            account.Property(value => value.AccountType)
                .HasColumnName("account_type")
                .HasConversion<string>()
                .HasMaxLength(CompanyBankAccount.AccountTypeMaxLength);

            // Buscar por numero de cuenta es lo que hace el listado (CompanyRepository.SearchAsync)
            // con `ILIKE '%termino%'` (comodin a ambos lados) — GIN trigram, no el btree que tenia
            // antes: un btree solo acelera un prefijo, no un "contains", y un trigram cubre igual
            // de bien la igualdad exacta, asi que no hace falta mantener los dos. No es unico: la
            // unicidad vive en el agregado, no aca.
            account.HasIndex(value => value.AccountNumber)
                .HasDatabaseName("IX_company_bank_accounts_account_number_trgm")
                .HasMethod("gin")
                .HasOperators("gin_trgm_ops");
        });

    private static void ConfigureOutboxProjection(ModelBuilder modelBuilder)
    {
        var outbox = modelBuilder.Entity<CompaniesOutboxMessage>();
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

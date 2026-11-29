using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Modules.Customers.Domain;

namespace Modules.Customers.Infrastructure.Persistence;

public sealed class CustomersDbContext(DbContextOptions<CustomersDbContext> options)
    : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();

    internal DbSet<CustomerAddress> CustomerAddresses => Set<CustomerAddress>();

    internal DbSet<CustomerBillingProfile> CustomerBillingProfiles => Set<CustomerBillingProfile>();

    public DbSet<ClientClassification> ClientClassifications => Set<ClientClassification>();

    internal DbSet<CustomerNote> CustomerNotes => Set<CustomerNote>();

    internal DbSet<Tag> Tags => Set<Tag>();

    internal DbSet<CustomerTagAssignment> CustomerTagAssignments => Set<CustomerTagAssignment>();

    internal DbSet<CustomerCucCounter> CucCounters => Set<CustomerCucCounter>();

    internal DbSet<CustomersOutboxMessage> Outbox => Set<CustomersOutboxMessage>();

    internal DbSet<CustomerDataConsent> DataConsents => Set<CustomerDataConsent>();

    /// <summary>Spec 2026-10-26 D-5: una respuesta, una fila. <c>CustomersUnitOfWork</c> lo traduce por este nombre a
    /// <c>DataConsentReplyRecordedException</c>.</summary>
    internal const string DataConsentReplyIndex = "IX_data_consents_reply_message";

    /// <summary>Spec 2026-10-10 §7.2 (D-A11): las columnas que antes eran NOT NULL. El teléfono sigue exigido por
    /// CustomerWriteRules, como antes; la ciudad, desde el 2026-11-09, la exige (o no) la política de campos del tenant en
    /// Application (<c>CustomerFieldPolicyRequirement</c>), así que tampoco va en este check. La clasificación salió de la lista el 2026-10-19 (decisión del owner): una
    /// ficha completa puede no tenerla, y su CUC va sin prefijo. La dirección salió el 2026-11-01: es opcional, y sin
    /// ella la ficha guarda <c>null</c> y nace sin libreta. La identificación salió el 2026-11-09: la política de campos
    /// del tenant decide en Application si una ficha completa la lleva; aquí sólo se exige que tipo y número vayan
    /// juntos, ver <see cref="IdentificationPairCheck"/>.</summary>
    public const string CompleteFieldsCheck =
        "completeness = 'Incomplete' OR (cuc IS NOT NULL AND country IS NOT NULL)";

    /// <summary>Tipo y número de identificación van juntos o ninguno: media identificación no es un dato. Vale para
    /// fichas completas e incompletas, y deja fuera del índice único a las que no la tienen.</summary>
    public const string IdentificationPairCheck = "(identification_type IS NULL) = (identification_number IS NULL)";

    /// <summary>El único por <c>(tenant_id, lower(name))</c>. Va en la migración con SQL —EF no modela índices por
    /// expresión— y <c>CustomersUnitOfWork</c> lo traduce por este nombre a 409 <c>customers.tag.name_taken</c>.</summary>
    public const string TagNameIndex = "IX_tags_tenant_name";

    /// <summary>El de <c>(tenant_id, lower(email))</c> que usa <c>CustomerRepository.FindIdByEmailAsync</c> (spec de Shopify
    /// 2026-10-15 §9). Va en la migración <c>AddCustomerEmailIndex</c> con SQL —EF no modela índices por expresión— y
    /// no es único: dos clientes pueden compartir correo, así que no hay violación que traducir.</summary>
    public const string EmailIndex = "IX_customers_tenant_email";

    /// <summary>La clave de <c>customer_tags</c>: dos <c>PUT</c> simultáneos que agregan la misma etiqueta chocan acá.</summary>
    public const string CustomerTagPrimaryKey = "PK_customer_tags";

    // Los dos carriles de ciudad de las libretas (direcciones y perfiles de facturación): Colombia lleva el id DIVIPOLA y
    // el resto del mundo el texto; la región sólo existe fuera de Colombia.
    private const string CityLaneCheck =
        "(country = 'CO' AND city_id IS NOT NULL AND city_name IS NULL AND region_id IS NULL) "
        + "OR (country <> 'CO' AND city_id IS NULL AND city_name IS NOT NULL)";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ConfigureCustomer(modelBuilder);
        ConfigureCustomerAddress(modelBuilder);
        ConfigureCustomerBillingProfile(modelBuilder);
        ConfigureClientClassification(modelBuilder);
        ConfigureCucCounter(modelBuilder);
        ConfigureCustomerNote(modelBuilder);
        ConfigureTag(modelBuilder);
        ConfigureCustomerTagAssignment(modelBuilder);
        ConfigureDataConsent(modelBuilder);
        ConfigureOutboxProjection(modelBuilder);
    }

    private static void ConfigureCustomer(ModelBuilder modelBuilder)
    {
        var customer = modelBuilder.Entity<Customer>();
        customer.ToTable("customers", "customers", table =>
        {
            table.HasCheckConstraint("CK_customers_completeness", "completeness IN ('Complete', 'Incomplete')");
            table.HasCheckConstraint("CK_customers_complete_fields", CompleteFieldsCheck);
            table.HasCheckConstraint("CK_customers_identification_pair", IdentificationPairCheck);
            table.HasCheckConstraint(
                "CK_customers_marketing_opt_out_source",
                "marketing_opt_out_source IS NULL OR marketing_opt_out_source IN ('manual', 'meta', 'button')");
        });
        customer.HasKey(value => value.Id);
        customer.Ignore(value => value.IsMerged);
        customer.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new CustomerId(value))
            .ValueGeneratedNever();
        customer.Property(value => value.TenantId).HasColumnName("tenant_id");
        customer.Property(value => value.Cuc)
            .HasColumnName("cuc")
            .HasMaxLength(Customer.CucMaxLength);
        customer.Property(value => value.Name)
            .HasColumnName("name")
            .HasMaxLength(Customer.NameMaxLength);
        // Nullable: la razon social solo existe si el cliente es una empresa. Mismo ancho que
        // name -- es el mismo tipo de dato.
        customer.Property(value => value.BusinessName)
            .HasColumnName("business_name")
            .HasMaxLength(Customer.NameMaxLength);

        // La identificacion se guarda en dos columnas planas. El agregado la expone ademas como
        // value object calculado (Customer.Identification), que es lo que usan las firmas de
        // Create y Update; esa propiedad se ignora porque no tiene columna propia.
        //
        // Planas y no un complex type: EF Core no soporta indices sobre las propiedades de un
        // complex type, y estas dos son justamente la clave unica del cliente.
        customer.Ignore(value => value.Identification);
        customer.Property(value => value.IdentificationType)
            .HasColumnName("identification_type")
            .HasConversion<string>()
            .HasMaxLength(32);
        customer.Property(value => value.IdentificationNumber)
            .HasColumnName("identification_number")
            .HasMaxLength(CustomerIdentification.NumberMaxLength);

        customer.Property(value => value.IsActive).HasColumnName("is_active");
        customer.Property(value => value.Phone)
            .HasColumnName("phone")
            .HasMaxLength(CustomerContactInfo.PhoneMaxLength);
        // Spec 2026-10-09 §6.5: E.164 con «+» (máximo 15 dígitos). Índice parcial por tenant para el
        // emparejamiento de Messaging (phone_e164 = ANY(@phones)).
        customer.Property(value => value.PhoneE164)
            .HasColumnName("phone_e164")
            .HasMaxLength(16);
        customer.HasIndex(value => new { value.TenantId, value.PhoneE164 })
            .HasDatabaseName("IX_customers_tenant_phone_e164")
            .HasFilter("phone_e164 IS NOT NULL");
        customer.Property(value => value.Email)
            .HasColumnName("email")
            .HasMaxLength(CustomerContactInfo.EmailMaxLength);
        // El domicilio del cliente (spec 2026-09-18): vuelve a customers despues de CLI-DIR-01,
        // separado de la libreta. Misma FK blanda que customer_addresses.city_id: sin navegacion EF
        // hacia City, que vive en GeographyDbContext; la FK real (FK_customers_cities_city_id, ON
        // DELETE RESTRICT) la agrega a mano la migracion AddCustomerContactAddress, con el mismo
        // motivo que se explica en ConfigureCustomerAddress.
        customer.Property(value => value.Address)
            .HasColumnName("address")
            .HasMaxLength(CustomerContactInfo.AddressMaxLength);
        // El pais, ISO-3166-1 alpha-2, discriminante de cual de los dos carriles de ciudad de abajo
        // viene lleno. Obligatorio en una ficha completa (CK_customers_complete_fields); un
        // incompleto puede no tenerlo (spec 2026-10-10 §6.2).
        customer.Property(value => value.Country)
            .HasColumnName("country")
            .HasMaxLength(CustomerContactInfo.CountryLength);
        // city_id es nulo para un cliente que no es de Colombia: DIVIPOLA no describe ninguna
        // ciudad de afuera. La FK real sigue valiendo — Postgres admite NULL bajo una FK.
        customer.Property(value => value.CityId).HasColumnName("city_id");
        customer.HasIndex(value => value.CityId).HasDatabaseName("IX_customers_city");
        // Y city_name es el carril contrario: la ciudad escrita a mano de ese cliente de afuera.
        // Nulo para uno colombiano. Los dos nunca vienen juntos (Customer.EnsureValidLocation).
        customer.Property(value => value.CityName)
            .HasColumnName("city_name")
            .HasMaxLength(CustomerContactInfo.CityNameMaxLength);
        // La region (provincia) del domicilio de afuera: referencia blanda a geography.regions, sin
        // FK entre esquemas (igual que city_id antes de que se agregara a mano). Nula en Colombia.
        customer.Property(value => value.RegionId).HasColumnName("region_id");
        // La region escrita a mano de un pais sin catalogo de regiones (spec 2026-11-29): excluyente con region_id, nula en Colombia.
        // Lo garantiza el dominio (RegionNameRules); el CHECK de carril no se toca.
        customer.Property(value => value.RegionName)
            .HasColumnName("region_name")
            .HasMaxLength(CustomerContactInfo.RegionNameMaxLength);
        // La clasificacion, FK compuesta (tenant_id, classification_id) a
        // customers.client_classifications(tenant_id, id) — compuesta y no simple sobre id, para
        // que un cliente no pueda referenciar la clasificacion de otro tenant. A diferencia de la
        // ciudad, ClientClassification SI vive en este mismo DbContext, asi que la relacion se
        // modela con HasOne/HasForeignKey normal y EF genera la migracion completa.
        customer.Property(value => value.ClassificationId)
            .HasColumnName("classification_id")
            // Conversor del tipo no anulable: EF lo aplica a la propiedad anulable sin pasarle
            // nunca un null (un incompleto no tiene clasificación, spec 2026-10-10 §6.2).
            .HasConversion(new ValueConverter<ClientClassificationId, Guid>(
                id => id.Value, value => new ClientClassificationId(value)));
        customer.HasIndex(value => value.ClassificationId)
            .HasDatabaseName("IX_customers_classification");
        // Fusión (spec 2026-10-24 §7): a quién apunta un cliente fusionado y desde cuándo. Sin FK, el spec no la pide:
        // la fila a la que apunta nunca se borra. Conversor del tipo no anulable, como ClassificationId.
        customer.Property(value => value.MergedIntoId)
            .HasColumnName("merged_into_id")
            .HasConversion(new ValueConverter<CustomerId, Guid>(
                id => id.Value, value => new CustomerId(value)));
        customer.Property(value => value.MergedAt).HasColumnName("merged_at");
        // Parcial: sólo las filas fusionadas, que son pocas. Sirve la consulta «quiénes apuntan a este».
        customer.HasIndex(value => new { value.TenantId, value.MergedIntoId })
            .HasFilter("merged_into_id IS NOT NULL")
            .HasDatabaseName("IX_customers_tenant_merged_into");
        // Empresa de un contacto (spec 2026-11-10 §3.2, G3): un solo nivel, reglas en el agregado. A diferencia de MergedIntoId
        // sí lleva FK: la autorreferencia no puede quedar colgando, y SET NULL deja al contacto suelto si la empresa se borra.
        customer.Property(value => value.CompanyId)
            .HasColumnName("company_id")
            .HasConversion(new ValueConverter<CustomerId, Guid>(
                id => id.Value, value => new CustomerId(value)));
        customer.HasOne<Customer>()
            .WithMany()
            .HasForeignKey(value => value.CompanyId)
            .HasConstraintName("FK_customers_customers_company_id")
            .OnDelete(DeleteBehavior.SetNull);
        // Parcial: sólo los contactos. Sirve «los contactos de esta empresa» y su conteo.
        customer.HasIndex(value => new { value.TenantId, value.CompanyId })
            .HasFilter("company_id IS NOT NULL")
            .HasDatabaseName("IX_customers_tenant_company");
        customer.HasOne<ClientClassification>()
            .WithMany()
            .HasForeignKey(value => new { value.TenantId, value.ClassificationId })
            .HasPrincipalKey(value => new { value.TenantId, value.Id })
            .HasConstraintName("FK_customers_client_classifications_classification_id")
            .OnDelete(DeleteBehavior.Restrict);

        // Spec 2026-10-11 §4.1. El DEFAULT existe para las filas anteriores a la migración; el código siempre escribe
        // la columna.
        customer.Property(value => value.MarketingOptOut).HasColumnName("marketing_opt_out").HasDefaultValue(false);
        customer.Property(value => value.MarketingOptOutAt).HasColumnName("marketing_opt_out_at");
        customer.Property(value => value.MarketingOptOutSource)
            .HasColumnName("marketing_opt_out_source")
            .HasMaxLength(16)
            .HasConversion(new ValueConverter<MarketingConsentSource, string>(
                source => source.ToWireValue(), wire => MarketingConsentSourceParser.Parse(wire)));

        // Sombra hasta la migración de contrato (spec §11.5): la retención ya no es un booleano del dominio (son tasas
        // asignadas, customer_tax_rates), pero la columna es NOT NULL y el binario viejo todavía la lee y la escribe durante
        // el despliegue. El DEFAULT hace que el INSERT nuevo, que no la nombra, no falle.
        customer.Property<bool>("with_retention").HasColumnName("with_retention").HasDefaultValue(false);
        customer.Property(value => value.VatSurplus).HasColumnName("vat_surplus");
        customer.Property(value => value.Version)
            .HasColumnName("version")
            .IsConcurrencyToken();
        customer.Property(value => value.CreatedAt).HasColumnName("created_at");
        customer.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        // El DEFAULT existe sólo para el binario viejo durante el despliegue (spec 2026-10-10 D-A11). El centinela
        // inválido hace que EF nunca omita la columna en el INSERT: el código nuevo siempre la escribe, también
        // cuando vale Complete (el valor por defecto del enum).
        customer.Property(value => value.Completeness).HasColumnName("completeness").HasConversion<string>().HasMaxLength(16)
            .HasDefaultValue(CustomerCompleteness.Complete)
            .HasSentinel((CustomerCompleteness)(-1));
        customer.Ignore(value => value.IsComplete);
        customer.Property(value => value.WhatsAppUserId).HasColumnName("whatsapp_user_id").HasMaxLength(Customer.WhatsAppUserIdMaxLength);
        // Spec 2026-10-10 §7.2: la identidad de WhatsApp y el árbitro de la carrera de §9.4. CustomersUnitOfWork la
        // traduce por este nombre (T2).
        customer.HasIndex(value => new { value.TenantId, value.WhatsAppUserId }, "IX_customers_tenant_whatsapp_user_id")
            .IsUnique().HasFilter("whatsapp_user_id IS NOT NULL");
        customer.HasIndex(value => value.TenantId, "IX_customers_tenant_incomplete").HasFilter("completeness = 'Incomplete'");
        // Spec 2026-10-14 decisión 10: la identidad de Instagram, con el mismo esquema que la de WhatsApp. CustomersUnitOfWork la
        // traduce por este nombre.
        customer.Property(value => value.InstagramUserId).HasColumnName("instagram_user_id").HasMaxLength(Customer.InstagramUserIdMaxLength);
        customer.Property(value => value.InstagramUsername).HasColumnName("instagram_username").HasMaxLength(Customer.InstagramUsernameMaxLength);
        // Spec 2026-10-26: texto ("Natural" / "Juridica") y nulable; sin backfill, un cliente existente queda en NULL.
        customer.Property(value => value.PersonType).HasColumnName("person_type").HasConversion<string>().HasMaxLength(16);
        customer.HasIndex(value => new { value.TenantId, value.InstagramUserId }, "IX_customers_tenant_instagram_user_id")
            .IsUnique().HasFilter("instagram_user_id IS NOT NULL");

        // La coleccion se lee por el campo de respaldo: el agregado la expone como
        // IReadOnlyCollection y EF no puede escribir en ella.
        customer.Navigation(value => value.Addresses)
            .UsePropertyAccessMode(PropertyAccessMode.Field);
        customer.Navigation(value => value.BillingProfiles)
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        // Las retenciones asignadas: sólo el id de la tasa, sin FK a catalog (Customers nunca referencia Catalog). El
        // índice (tenant_id, tax_rate_id) responde «¿alguien usa esta tasa?» sin recorrer la tabla.
        customer.OwnsMany<CustomerTaxRate>("_withholdingTaxRates", rate =>
        {
            rate.ToTable("customer_tax_rates", "customers");
            rate.WithOwner().HasForeignKey("CustomerId");
            rate.Property<CustomerId>("CustomerId")
                .HasColumnName("customer_id")
                .HasConversion(id => id.Value, value => new CustomerId(value))
                .ValueGeneratedNever();
            rate.Property(value => value.TenantId).HasColumnName("tenant_id");
            // Clave asignada por el cliente: sin ValueGeneratedNever, EF toma una fila nueva con clave Guid ya puesta de una
            // coleccion de un cliente rastreado como Modified (UPDATE de 0 filas -> 412) en vez de Added.
            rate.Property(value => value.TaxRateId).HasColumnName("tax_rate_id").ValueGeneratedNever();
            rate.HasKey("CustomerId", nameof(CustomerTaxRate.TaxRateId)).HasName("PK_customer_tax_rates");
            rate.HasIndex(value => new { value.TenantId, value.TaxRateId })
                .HasDatabaseName("IX_customer_tax_rates_tenant_tax_rate");
        });

        // Los municipios donde el cliente es agente retenedor (spec ReteICA por empresa §7.4). La FK city_id →
        // geography.cities va escrita a mano en la migración AddCustomerWithholdingAgentCities, como la de la ciudad del
        // cliente: Customers no referencia Geography en el modelo. Customers migra después de Geography, así que sí puede.
        customer.OwnsMany(value => value.WithholdingAgentCities, city =>
        {
            city.ToTable("customer_withholding_agent_cities", "customers");
            city.WithOwner().HasForeignKey("CustomerId");
            city.Property<CustomerId>("CustomerId")
                .HasColumnName("customer_id")
                .HasConversion(id => id.Value, value => new CustomerId(value))
                .ValueGeneratedNever();
            city.Property(value => value.TenantId).HasColumnName("tenant_id");
            city.Property(value => value.Country)
                .HasColumnName("country")
                .HasMaxLength(2)
                .IsFixedLength()
                .ValueGeneratedNever();
            city.Property(value => value.Type)
                .HasColumnName("type")
                .HasMaxLength(32)
                .ValueGeneratedNever();
            // Clave asignada por el cliente, por el mismo motivo que tax_rate_id arriba.
            city.Property(value => value.CityId).HasColumnName("city_id").ValueGeneratedNever();
            city.HasKey(
                    "CustomerId",
                    nameof(CustomerWithholdingAgentCity.Country),
                    nameof(CustomerWithholdingAgentCity.Type),
                    nameof(CustomerWithholdingAgentCity.CityId))
                .HasName("PK_customer_withholding_agent_cities");
            city.HasIndex(value => value.CityId).HasDatabaseName("IX_customer_withholding_agent_cities_city");
        });
        customer.Navigation(value => value.WithholdingAgentCities)
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        // Con nombre: sin él, EF funde este índice con IX_customers_tenant_incomplete (misma columna) y
        // el segundo pisa el filtro del primero.
        customer.HasIndex(value => value.TenantId, "IX_customers_tenant");

        // La unicidad que promete la identificacion. Nombrado a proposito: la capa de
        // infraestructura discrimina la violacion de unicidad por nombre de indice y no solo por
        // SqlState, porque si no, otros indices unicos de esta base se reportarian con el codigo de
        // dominio equivocado. Esa fue la leccion de SDD-CT-06.
        //
        // Filtro parcial sobre los no fusionados (spec 2026-10-24 D-F11): inactivar un cliente no libera su
        // documento, de lo que depende que Customer.Activate no revalide unicidad, pero fusionarlo sí: el que queda
        // puede tomar el documento del fusionado. Un fusionado no se reactiva (Customer.Activate lo rechaza), así que
        // reactivar tampoco puede chocar.
        customer.HasIndex(value => new
        {
            value.TenantId,
            value.IdentificationType,
            value.IdentificationNumber
        })
            .IsUnique()
            .HasFilter("merged_into_id IS NULL")
            .HasDatabaseName("IX_customers_tenant_identification");

        // El CUC tambien es unico por tenant, y con su **propio** indice y su propio codigo de
        // dominio. Colapsarlo con el de identificacion en una sola rama de traduccion es
        // exactamente el defecto que SDD-CT-06 dejo documentado: el 23505 solo dice que se violo
        // alguno, y responder el codigo del otro manda a corregir el campo equivocado.
        customer.HasIndex(value => new { value.TenantId, value.Cuc })
            .IsUnique()
            .HasDatabaseName("IX_customers_tenant_cuc");

        // GIN trigram, no btree: CustomerRepository.SearchAsync filtra con
        // `ILIKE '%termino%'` (comodin a ambos lados), y un btree normal no acelera un
        // "contains" — solo sirve para prefijos. `pg_trgm` es la extension que hace posible este
        // tipo de indice; la migracion que lo crea la habilita con `CREATE EXTENSION IF NOT
        // EXISTS`. Solo en `Name`: `IdentificationNumber` y `Cuc` ya tienen su propio indice
        // unico por tenant, y las busquedas por esos dos campos suelen ser por el valor casi
        // completo, no por un fragmento en cualquier posicion.
        customer.HasIndex(value => value.Name)
            .HasDatabaseName("IX_customers_name_trgm")
            .HasMethod("gin")
            .HasOperators("gin_trgm_ops");

        // Lo mismo para la razón social: la búsqueda de empresas del listado compara BusinessName con ILIKE '%término%'.
        customer.HasIndex(value => value.BusinessName)
            .HasDatabaseName("IX_customers_business_name_trgm")
            .HasMethod("gin")
            .HasOperators("gin_trgm_ops");
    }

    private static void ConfigureCustomerAddress(ModelBuilder modelBuilder)
    {
        var address = modelBuilder.Entity<CustomerAddress>();
        address.ToTable("customer_addresses", "customers", table => table.HasCheckConstraint(
            "CK_customer_addresses_city_lane", CityLaneCheck));
        address.HasKey(value => value.Id);
        address.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new CustomerAddressId(value))
            .ValueGeneratedNever();
        address.Property(value => value.CustomerId)
            .HasColumnName("customer_id")
            .HasConversion(id => id.Value, value => new CustomerId(value));
        address.Property(value => value.Name)
            .HasColumnName("name")
            .HasMaxLength(CustomerAddress.NameMaxLength);
        address.Property(value => value.Address)
            .HasColumnName("address")
            .HasMaxLength(CustomerAddress.AddressMaxLength);
        address.Property(value => value.Phone)
            .HasColumnName("phone")
            .HasMaxLength(CustomerAddress.PhoneMaxLength);
        // La ciudad, FK al modulo Geography. Sin navegacion EF (HasOne<City>()) a proposito:
        // City vive en GeographyDbContext, un modelo distinto, y EF Core no modela relaciones
        // hacia una entidad que no esta en el mismo ModelBuilder. La restriccion real
        // (FK a geography.cities(id), ON DELETE RESTRICT) la agrega a mano la migracion, con
        // migrationBuilder.AddForeignKey — Postgres la impone igual, EF simplemente no la "ve".
        // Nulo en una direccion de afuera de Colombia (spec tienda publica 4.2): su ciudad es
        // texto libre. El carril lo respalda CK_customer_addresses_city_lane.
        address.Property(value => value.CityId).HasColumnName("city_id");
        address.Property(value => value.Country)
            .HasColumnName("country")
            .HasMaxLength(CustomerContactInfo.CountryLength)
            .HasDefaultValue(Customer.ColombiaCountryCode);
        address.Property(value => value.CityName)
            .HasColumnName("city_name")
            .HasMaxLength(CustomerContactInfo.CityNameMaxLength);
        // Referencia blanda a geography.regions; solo fuera de Colombia (lo respalda el CHECK de arriba).
        address.Property(value => value.RegionId).HasColumnName("region_id");
        address.Property(value => value.RegionName)
            .HasColumnName("region_name")
            .HasMaxLength(CustomerContactInfo.RegionNameMaxLength);
        address.Property(value => value.IsPrincipal).HasColumnName("is_principal");
        address.Property(value => value.CreatedAt).HasColumnName("created_at");
        address.Property(value => value.UpdatedAt).HasColumnName("updated_at");

        address.HasIndex(value => value.CustomerId)
            .HasDatabaseName("IX_customer_addresses_customer");
        address.HasIndex(value => value.CityId).HasDatabaseName("IX_customer_addresses_city");
        // Buscar la principal de un cliente es la lectura mas frecuente (la cotizacion la
        // propone por defecto). No es unico a proposito: ver el comentario largo en la migracion
        // AddCustomerAddresses — un unico parcial rechaza el cambio de principal, que es una
        // operacion legitima. El invariante vive en Customer.ApplyPrincipal.
        address.HasIndex(value => new { value.CustomerId, value.IsPrincipal })
            .HasDatabaseName("IX_customer_addresses_principal");

        // CASCADE: una direccion no tiene sentido sin su cliente, es parte del mismo agregado.
        address.HasOne<Customer>()
            .WithMany(customer => customer.Addresses)
            .HasForeignKey(value => value.CustomerId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    // La libreta de perfiles de facturación (spec 2026-11-24 §4), gemela de la de direcciones.
    private static void ConfigureCustomerBillingProfile(ModelBuilder modelBuilder)
    {
        var profile = modelBuilder.Entity<CustomerBillingProfile>();
        profile.ToTable("customer_billing_profiles", "customers", table => table.HasCheckConstraint(
            "CK_customer_billing_profiles_city_lane", CityLaneCheck));
        profile.HasKey(value => value.Id);
        // Clave asignada por el agregado: sin ValueGeneratedNever, EF toma un perfil nuevo de un cliente rastreado como
        // Modified (UPDATE de 0 filas) en vez de Added.
        profile.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new CustomerBillingProfileId(value))
            .ValueGeneratedNever();
        profile.Property(value => value.CustomerId)
            .HasColumnName("customer_id")
            .HasConversion(id => id.Value, value => new CustomerId(value));
        profile.Property(value => value.Name)
            .HasColumnName("name")
            .HasMaxLength(CustomerBillingProfile.NameMaxLength);
        profile.Property(value => value.PersonType).HasColumnName("person_type").HasMaxLength(16);
        profile.Property(value => value.IdentificationType).HasColumnName("identification_type").HasMaxLength(16);
        profile.Property(value => value.IdentificationNumber)
            .HasColumnName("identification_number")
            .HasMaxLength(CustomerBillingProfile.IdentificationNumberMaxLength);
        profile.Property(value => value.Phone)
            .HasColumnName("phone")
            .HasMaxLength(CustomerBillingProfile.PhoneMaxLength);
        profile.Property(value => value.Email)
            .HasColumnName("email")
            .HasMaxLength(CustomerBillingProfile.EmailMaxLength);
        profile.Property(value => value.Address)
            .HasColumnName("address")
            .HasMaxLength(CustomerBillingProfile.AddressMaxLength);
        profile.Property(value => value.Country)
            .HasColumnName("country")
            .HasMaxLength(CustomerContactInfo.CountryLength)
            .HasDefaultValue(Customer.ColombiaCountryCode);
        // FK real a geography.cities escrita a mano en la migración, como la de customer_addresses.
        profile.Property(value => value.CityId).HasColumnName("city_id");
        profile.Property(value => value.CityName)
            .HasColumnName("city_name")
            .HasMaxLength(CustomerContactInfo.CityNameMaxLength);
        profile.Property(value => value.RegionId).HasColumnName("region_id");
        profile.Property(value => value.RegionName)
            .HasColumnName("region_name")
            .HasMaxLength(CustomerContactInfo.RegionNameMaxLength);
        profile.Property(value => value.VatSurplus).HasColumnName("vat_surplus").HasDefaultValue(false);
        profile.Property(value => value.IsPrincipal).HasColumnName("is_principal");
        profile.Property(value => value.CreatedAt).HasColumnName("created_at");
        profile.Property(value => value.UpdatedAt).HasColumnName("updated_at");

        profile.HasIndex(value => value.CustomerId).HasDatabaseName("IX_customer_billing_profiles_customer");
        profile.HasIndex(value => value.CityId).HasDatabaseName("IX_customer_billing_profiles_city");
        // No único, por lo mismo que IX_customer_addresses_principal: el invariante vive en el agregado.
        profile.HasIndex(value => new { value.CustomerId, value.IsPrincipal })
            .HasDatabaseName("IX_customer_billing_profiles_principal");

        profile.HasOne<Customer>()
            .WithMany(customer => customer.BillingProfiles)
            .HasForeignKey(value => value.CustomerId)
            .OnDelete(DeleteBehavior.Cascade);

        // Como customer_tax_rates: sólo el id de la tasa, sin FK a catalog, con el índice «en uso».
        profile.OwnsMany<CustomerBillingProfileTaxRate>("_withholdingTaxRates", rate =>
        {
            rate.ToTable("customer_billing_profile_tax_rates", "customers");
            rate.WithOwner().HasForeignKey("BillingProfileId");
            rate.Property<CustomerBillingProfileId>("BillingProfileId")
                .HasColumnName("billing_profile_id")
                .HasConversion(id => id.Value, value => new CustomerBillingProfileId(value))
                .ValueGeneratedNever();
            rate.Property(value => value.TenantId).HasColumnName("tenant_id");
            rate.Property(value => value.TaxRateId).HasColumnName("tax_rate_id").ValueGeneratedNever();
            rate.HasKey("BillingProfileId", nameof(CustomerBillingProfileTaxRate.TaxRateId))
                .HasName("PK_customer_billing_profile_tax_rates");
            rate.HasIndex(value => new { value.TenantId, value.TaxRateId })
                .HasDatabaseName("IX_customer_billing_profile_tax_rates_tenant_tax_rate");
        });
    }

    // Spec 2026-10-11 §4.1. La nota es su propio agregado (no una colección de Customer): una nota no sube la versión
    // del cliente. La FK al cliente es CASCADE por completitud —los clientes no se borran—.
    private static void ConfigureCustomerNote(ModelBuilder modelBuilder)
    {
        var note = modelBuilder.Entity<CustomerNote>();
        note.ToTable("customer_notes", "customers");
        note.HasKey(value => value.Id);
        note.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new CustomerNoteId(value))
            .ValueGeneratedNever();
        note.Property(value => value.TenantId).HasColumnName("tenant_id");
        note.Property(value => value.CustomerId)
            .HasColumnName("customer_id")
            .HasConversion(id => id.Value, value => new CustomerId(value));
        note.Property(value => value.Body).HasColumnName("body").HasMaxLength(CustomerNote.BodyMaxLength);
        note.Property(value => value.AuthorUserId).HasColumnName("author_user_id");
        note.Property(value => value.Version).HasColumnName("version").IsConcurrencyToken();
        note.Property(value => value.CreatedAt).HasColumnName("created_at");
        note.Property(value => value.UpdatedAt).HasColumnName("updated_at");

        // La lista de la ficha: las notas de un cliente, de la más nueva a la más vieja.
        note.HasIndex(value => new { value.TenantId, value.CustomerId, value.CreatedAt })
            .IsDescending(false, false, true)
            .HasDatabaseName("IX_customer_notes_tenant_customer_created");
        note.HasOne<Customer>()
            .WithMany()
            .HasForeignKey(value => value.CustomerId)
            .HasConstraintName("FK_customer_notes_customers_customer_id")
            .OnDelete(DeleteBehavior.Cascade);
    }

    // Spec 2026-10-11 §4.1. La unicidad del nombre (lower(name)) NO está en el modelo: EF no modela índices por
    // expresión. La crea la migración a mano, con el nombre de TagNameIndex.
    private static void ConfigureTag(ModelBuilder modelBuilder)
    {
        var tag = modelBuilder.Entity<Tag>();
        tag.ToTable("tags", "customers", table => table.HasCheckConstraint(
            "CK_tags_color", "color IN ('gray', 'red', 'orange', 'yellow', 'green', 'teal', 'blue', 'purple')"));
        tag.HasKey(value => value.Id);
        tag.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new TagId(value))
            .ValueGeneratedNever();
        tag.Property(value => value.TenantId).HasColumnName("tenant_id");
        tag.Property(value => value.Name).HasColumnName("name").HasMaxLength(Tag.NameMaxLength);
        tag.Property(value => value.Color)
            .HasColumnName("color")
            .HasMaxLength(16)
            .HasConversion(new ValueConverter<TagColor, string>(color => color.ToWireValue(), wire => TagColorParser.Parse(wire)));
        tag.Property(value => value.Version).HasColumnName("version").IsConcurrencyToken();
        tag.Property(value => value.CreatedAt).HasColumnName("created_at");
        tag.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        tag.HasIndex(value => value.TenantId).HasDatabaseName("IX_tags_tenant");
    }

    // Spec 2026-10-11 §4.1: la clave (customer_id, tag_id) impide la repetida; borrar la etiqueta borra sus
    // asignaciones (CASCADE), y el índice (tenant_id, tag_id) sirve para contar y para armar audiencias.
    private static void ConfigureCustomerTagAssignment(ModelBuilder modelBuilder)
    {
        var assignment = modelBuilder.Entity<CustomerTagAssignment>();
        assignment.ToTable("customer_tags", "customers");
        assignment.HasKey(value => new { value.CustomerId, value.TagId }).HasName(CustomerTagPrimaryKey);
        assignment.Property(value => value.CustomerId)
            .HasColumnName("customer_id")
            .HasConversion(id => id.Value, value => new CustomerId(value));
        assignment.Property(value => value.TagId)
            .HasColumnName("tag_id")
            .HasConversion(id => id.Value, value => new TagId(value));
        assignment.Property(value => value.TenantId).HasColumnName("tenant_id");
        assignment.Property(value => value.AssignedAt).HasColumnName("assigned_at");
        assignment.Property(value => value.AssignedByUserId).HasColumnName("assigned_by_user_id");
        assignment.HasIndex(value => new { value.TenantId, value.TagId }).HasDatabaseName("IX_customer_tags_tenant_tag");
        assignment.HasOne<Customer>()
            .WithMany()
            .HasForeignKey(value => value.CustomerId)
            .HasConstraintName("FK_customer_tags_customers_customer_id")
            .OnDelete(DeleteBehavior.Cascade);
        assignment.HasOne<Tag>()
            .WithMany()
            .HasForeignKey(value => value.TagId)
            .HasConstraintName("FK_customer_tags_tags_tag_id")
            .OnDelete(DeleteBehavior.Cascade);
    }

    /// <summary>
    /// Spec 2026-10-26 D-5: el registro de consentimiento de datos (Ley 1581), sólo de inserción. Los siete CHECK son la
    /// garantía de que cada fila es prueba completa: las del bot llevan la evidencia y ninguna nota, una revocación lleva
    /// miembro, medio y nota, y la identidad falta sólo en una revocación por otro medio. <c>wa_id</c> es siempre opcional.
    ///
    /// Sin <c>HasOne&lt;Customer&gt;()</c> y sin FK en la base: el consentimiento es prueba legal y sobrevive al cliente
    /// borrado (spec 2026-11-10). Por eso la fila guarda <c>customer_name</c> y <c>customer_phone_e164</c>, que escribe el
    /// borrado. La FK que agregó a mano <c>AddCustomerDataConsents</c> la quita <c>DetachDataConsentsFromCustomers</c>.
    /// </summary>
    private static void ConfigureDataConsent(ModelBuilder modelBuilder)
    {
        var consent = modelBuilder.Entity<CustomerDataConsent>();
        consent.ToTable("data_consents", "customers", table =>
        {
            table.HasCheckConstraint("CK_data_consents_event", "event IN ('Accepted', 'Rejected', 'Revoked')");
            table.HasCheckConstraint("CK_data_consents_channel", "channel IS NULL OR channel IN ('WhatsApp', 'Instagram')");
            table.HasCheckConstraint("CK_data_consents_medium", "medium IS NULL OR medium IN ('ThisConversation', 'Other')");
            table.HasCheckConstraint(
                "CK_data_consents_actor",
                "(event IN ('Accepted', 'Rejected') AND actor_kind = 'Chatbot' AND actor_user_id IS NULL) "
                + "OR (event = 'Revoked' AND actor_kind = 'Member' AND actor_user_id IS NOT NULL)");
            table.HasCheckConstraint(
                "CK_data_consents_chatbot_fields",
                "(event = 'Revoked' AND shown_text IS NULL AND prompt_message_id IS NULL AND replied_to_message_id IS NULL "
                + "AND reply_message_id IS NULL "
                + "AND reply_wamid IS NULL AND chatbot_id IS NULL AND chatbot_name IS NULL AND chatbot_version_id IS NULL "
                + "AND chatbot_version_number IS NULL AND node_id IS NULL) "
                + "OR (event <> 'Revoked' AND shown_text IS NOT NULL AND reply_message_id IS NOT NULL AND chatbot_id IS NOT NULL "
                + "AND chatbot_name IS NOT NULL AND chatbot_version_id IS NOT NULL AND chatbot_version_number IS NOT NULL "
                + "AND node_id IS NOT NULL)");
            table.HasCheckConstraint(
                "CK_data_consents_revocation_fields",
                "(event = 'Revoked' AND medium IS NOT NULL AND note IS NOT NULL AND length(btrim(note)) BETWEEN 1 AND 500) "
                + "OR (event <> 'Revoked' AND medium IS NULL AND note IS NULL)");
            table.HasCheckConstraint(
                "CK_data_consents_identity",
                "(event = 'Revoked' AND medium = 'Other' AND conversation_id IS NULL AND channel IS NULL "
                + "AND channel_user_id IS NULL AND wa_id IS NULL) "
                + "OR ((event <> 'Revoked' OR medium = 'ThisConversation') AND conversation_id IS NOT NULL "
                + "AND channel IS NOT NULL AND channel_user_id IS NOT NULL)");
        });
        consent.HasKey(value => value.Id);
        consent.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        // Como http_calls.id (AutomationsDbContext): la da la base y desempata dos filas con el mismo occurred_at.
        consent.Property(value => value.Sequence).HasColumnName("sequence").UseIdentityAlwaysColumn().ValueGeneratedOnAdd();
        consent.Property(value => value.TenantId).HasColumnName("tenant_id");
        consent.Property(value => value.CustomerId)
            .HasColumnName("customer_id")
            .HasConversion(id => id.Value, value => new CustomerId(value));
        consent.Property(value => value.Event).HasColumnName("event").HasConversion<string>().HasMaxLength(16);
        consent.Property(value => value.OccurredAt).HasColumnName("occurred_at");
        consent.Property(value => value.Channel).HasColumnName("channel").HasConversion<string>().HasMaxLength(16);
        consent.Property(value => value.ChannelUserId).HasColumnName("channel_user_id").HasMaxLength(150);
        consent.Property(value => value.WaId).HasColumnName("wa_id").HasMaxLength(20);
        consent.Property(value => value.ConversationId).HasColumnName("conversation_id");
        consent.Property(value => value.ActorKind).HasColumnName("actor_kind").HasConversion<string>().HasMaxLength(16);
        consent.Property(value => value.ActorUserId).HasColumnName("actor_user_id");
        consent.Property(value => value.ShownText).HasColumnName("shown_text");
        consent.Property(value => value.PromptMessageId).HasColumnName("prompt_message_id");
        consent.Property(value => value.RepliedToMessageId).HasColumnName("replied_to_message_id");
        consent.Property(value => value.ReplyMessageId).HasColumnName("reply_message_id");
        consent.Property(value => value.ReplyWamid).HasColumnName("reply_wamid");
        consent.Property(value => value.ChatbotId).HasColumnName("chatbot_id");
        consent.Property(value => value.ChatbotName).HasColumnName("chatbot_name").HasMaxLength(80);
        consent.Property(value => value.ChatbotVersionId).HasColumnName("chatbot_version_id");
        consent.Property(value => value.ChatbotVersionNumber).HasColumnName("chatbot_version_number");
        consent.Property(value => value.NodeId).HasColumnName("node_id").HasMaxLength(64);
        consent.Property(value => value.Medium).HasColumnName("medium").HasConversion<string>().HasMaxLength(24);
        consent.Property(value => value.Note).HasColumnName("note").HasMaxLength(CustomerDataConsent.NoteMaxLength);
        consent.Property(value => value.CustomerName).HasColumnName("customer_name").HasMaxLength(160);
        consent.Property(value => value.CustomerPhoneE164).HasColumnName("customer_phone_e164").HasMaxLength(16);

        // La historia de la ficha y el estado vigente (la primera fila de este orden).
        consent.HasIndex(value => new { value.TenantId, value.CustomerId, value.OccurredAt, value.Sequence })
            .IsDescending(false, false, true, true)
            .HasDatabaseName("IX_data_consents_tenant_customer_order");
        consent.HasIndex(value => value.ReplyMessageId)
            .IsUnique()
            .HasFilter("reply_message_id IS NOT NULL")
            .HasDatabaseName(DataConsentReplyIndex);
    }

    private static void ConfigureClientClassification(ModelBuilder modelBuilder)
    {
        var classification = modelBuilder.Entity<ClientClassification>();
        classification.ToTable("client_classifications", "customers");
        classification.HasKey(value => value.Id);
        classification.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new ClientClassificationId(value))
            .ValueGeneratedNever();
        classification.Property(value => value.TenantId).HasColumnName("tenant_id");
        classification.Property(value => value.Name)
            .HasColumnName("name")
            .HasMaxLength(ClientClassification.NameMaxLength);
        classification.Property(value => value.Prefix)
            .HasColumnName("prefix")
            .HasMaxLength(ClientClassification.PrefixMaxLength);
        classification.Property(value => value.IsActive).HasColumnName("is_active");
        classification.Property(value => value.Version)
            .HasColumnName("version")
            .IsConcurrencyToken();
        classification.Property(value => value.CreatedAt).HasColumnName("created_at");
        classification.Property(value => value.UpdatedAt).HasColumnName("updated_at");

        classification.HasIndex(value => value.TenantId)
            .HasDatabaseName("IX_client_classifications_tenant");

        // Clave alterna sobre (tenant_id, id): id solo ya es unico como clave primaria, pero la
        // FK compuesta de Customer.ClassificationId necesita un target unico que incluya
        // tenant_id, para que la base misma impida que un cliente referencie la clasificacion de
        // otro tenant.
        classification.HasAlternateKey(value => new { value.TenantId, value.Id })
            .HasName("AK_client_classifications_tenant_id_id");

        // La unicidad que promete el nombre. Nombrado a proposito: la capa de infraestructura
        // discrimina la violacion de unicidad por nombre de indice y no solo por SqlState, mismo
        // criterio que TaxRate y Customer — la leccion de SDD-CT-06.
        classification.HasIndex(value => new { value.TenantId, value.Name })
            .IsUnique()
            .HasDatabaseName("IX_client_classifications_tenant_name");

        // Su propio indice y su propio codigo de dominio, nunca colapsado con el de arriba: dos
        // indices unicos en el mismo esquema que se traducen con la misma rama mandan a corregir
        // el campo equivocado.
        classification.HasIndex(value => new { value.TenantId, value.Prefix })
            .IsUnique()
            .HasDatabaseName("IX_client_classifications_tenant_prefix");
    }

    /// <summary>
    /// El consecutivo del CUC, una fila por tenant.
    ///
    /// Tabla propia y no un <c>MAX(cuc) + 1</c> sobre customers: dos altas concurrentes que lean
    /// el maximo emiten el mismo codigo, y el indice unico las rechaza a las dos con un 500 que el
    /// usuario no puede accionar. Con una fila por tenant, el <c>UPDATE ... RETURNING</c> la
    /// bloquea y serializa la emision — que es exactamente lo que un consecutivo necesita.
    /// </summary>
    private static void ConfigureCucCounter(ModelBuilder modelBuilder)
    {
        var counter = modelBuilder.Entity<CustomerCucCounter>();
        counter.ToTable("cuc_counters", "customers");
        counter.HasKey(value => value.TenantId);
        counter.Property(value => value.TenantId).HasColumnName("tenant_id");
        counter.Property(value => value.NextValue).HasColumnName("next_value");
    }

    private static void ConfigureOutboxProjection(ModelBuilder modelBuilder)
    {
        var outbox = modelBuilder.Entity<CustomersOutboxMessage>();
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

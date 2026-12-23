using BuildingBlocks.Domain.Catalog;
using BuildingBlocks.Domain.Taxes;
using Microsoft.EntityFrameworkCore;
using Modules.Catalog.Domain;

namespace Modules.Catalog.Infrastructure.Persistence;

public sealed class CatalogDbContext(DbContextOptions<CatalogDbContext> options)
    : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();

    public DbSet<TaxRate> TaxRates => Set<TaxRate>();

    public DbSet<TaxUnitValue> TaxUnitValues => Set<TaxUnitValue>();

    public DbSet<ProductCategory> ProductCategories => Set<ProductCategory>();

    internal DbSet<PriceScale> PriceScales => Set<PriceScale>();

    /// <summary>
    /// Las variantes se leen por el agregado <see cref="Product"/>; este set existe para las
    /// consultas que buscan por un dato de la variante (código, código de barras, id) y para
    /// los adaptadores que la leen sin cargar el producto entero.
    /// </summary>
    public DbSet<ProductVariant> ProductVariants => Set<ProductVariant>();

    public DbSet<OptionDefinition> OptionDefinitions => Set<OptionDefinition>();

    /// <summary>
    /// Público, a diferencia de <see cref="PriceScales"/>: el histórico de precios no se lee a
    /// través del agregado <c>Product</c> —no es parte de él— y el reporte que lo consume vive
    /// fuera de este módulo, así que necesita un adaptador que pueda consultarlo.
    /// </summary>
    public DbSet<ProductPriceChange> ProductPriceChanges => Set<ProductPriceChange>();

    internal DbSet<CatalogOutboxMessage> Outbox => Set<CatalogOutboxMessage>();

    /// <summary>Spec 2026-11-22: las listas de precios. Públicos para el lector cruzado de Bootstrapper (Mayorista).</summary>
    public DbSet<PriceList> PriceLists => Set<PriceList>();

    public DbSet<PriceListOverride> PriceListOverrides => Set<PriceListOverride>();

    public DbSet<ChannelPriceList> ChannelPriceLists => Set<ChannelPriceList>();

    internal DbSet<BasePriceListSeed> BasePriceListSeeds => Set<BasePriceListSeed>();

    /// <summary>La llave del índice único del nombre de una lista: <c>lower(name)</c>, calculada por la base.</summary>
    internal const string PriceListNormalizedName = "NormalizedName";

    internal const string PriceListNameIndex = "IX_price_lists_tenant_normalized_name";

    internal const string ChannelPriceListForeignKey = "FK_channel_price_lists_price_lists_price_list_id";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ConfigureProduct(modelBuilder);
        ConfigureGalleryImage(modelBuilder);
        ConfigureProductVariant(modelBuilder);
        ConfigureOptionDefinition(modelBuilder);
        ConfigureOptionValue(modelBuilder);
        ConfigureTaxRate(modelBuilder);
        ConfigureTaxUnitValue(modelBuilder);
        ConfigureProductCategory(modelBuilder);
        ConfigurePriceScale(modelBuilder);
        ConfigureProductPriceChange(modelBuilder);
        ConfigurePriceLists(modelBuilder);
        ConfigureOutboxProjection(modelBuilder);
    }

    // Spec 2026-11-22. Calca el mapeo de wholesale.price_lists (enums como texto de 16, arreglos uuid[], version bigint a mano),
    // más el ajuste con signo y las dos tablas nuevas.
    private static void ConfigurePriceLists(ModelBuilder modelBuilder)
    {
        const string categoryIds = "_categoryIds";
        const string excludedCategoryIds = "_excludedCategoryIds";
        const string excludedProductIds = "_excludedProductIds";

        var list = modelBuilder.Entity<PriceList>();
        list.ToTable("price_lists", "catalog");
        list.HasKey(value => value.Id);
        list.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new PriceListId(value))
            .ValueGeneratedNever();
        list.Property(value => value.TenantId).HasColumnName("tenant_id");
        list.Property(value => value.Name).HasColumnName("name").HasMaxLength(PriceList.NameMaxLength);
        list.Property<string>(PriceListNormalizedName)
            .HasColumnName("normalized_name")
            .HasMaxLength(PriceList.NameMaxLength)
            .HasComputedColumnSql("lower(name)", stored: true);
        list.Property(value => value.AdjustmentPercent).HasColumnName("adjustment_percent").HasPrecision(5, 2);
        list.Property(value => value.Visibility).HasColumnName("visibility").HasConversion<string>().HasMaxLength(16);
        list.Ignore(value => value.CategoryIds);
        list.Property<List<Guid>>(categoryIds)
            .HasField(categoryIds)
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("category_ids")
            .HasColumnType("uuid[]");
        list.Ignore(value => value.Exclusions);
        list.Ignore(value => value.ExcludedCategoryIds);
        list.Ignore(value => value.ExcludedProductIds);
        list.Property<List<Guid>>(excludedCategoryIds)
            .HasField(excludedCategoryIds)
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("excluded_category_ids")
            .HasColumnType("uuid[]");
        list.Property<List<Guid>>(excludedProductIds)
            .HasField(excludedProductIds)
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("excluded_product_ids")
            .HasColumnType("uuid[]");
        list.Property(value => value.ShowPrices).HasColumnName("show_prices");
        list.Property(value => value.CreatedAt).HasColumnName("created_at");
        list.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        list.Property(value => value.Version).HasColumnName("version").HasColumnType("bigint").IsConcurrencyToken();
        list.HasIndex(nameof(PriceList.TenantId), PriceListNormalizedName).IsUnique().HasDatabaseName(PriceListNameIndex);

        // Una fila por tenant ya sembrado con «Lista base» (spec 2026-12-22, tarjeta 596). Sin FK: el tenant vive en otro módulo.
        var seed = modelBuilder.Entity<BasePriceListSeed>();
        seed.ToTable("base_price_list_seeds", "catalog");
        seed.HasKey(value => value.TenantId).HasName("PK_base_price_list_seeds");
        seed.Property(value => value.TenantId)
            .HasColumnName("tenant_id")
            .ValueGeneratedNever();
        seed.Property(value => value.SeededAt).HasColumnName("seeded_at");

        var item = modelBuilder.Entity<PriceListOverride>();
        item.ToTable("price_list_overrides", "catalog", table =>
            table.HasCheckConstraint("CK_price_list_overrides_amount_positive", "amount > 0"));
        item.HasKey(value => new { value.PriceListId, value.VariantId, value.Currency });
        item.Property(value => value.PriceListId)
            .HasColumnName("price_list_id")
            .HasConversion(id => id.Value, value => new PriceListId(value));
        item.Property(value => value.TenantId).HasColumnName("tenant_id");
        item.Property(value => value.VariantId)
            .HasColumnName("variant_id")
            .HasConversion(id => id.Value, value => new VariantId(value));
        item.Property(value => value.Currency).HasColumnName("currency").HasColumnType("character(3)");
        item.Property(value => value.Amount).HasColumnName("amount").HasPrecision(14, 2);
        // CASCADE en las dos: borrar la lista o la variante se lleva sus precios fijos, como el historial de precios.
        item.HasOne<PriceList>().WithMany().HasForeignKey(value => value.PriceListId).OnDelete(DeleteBehavior.Cascade);
        item.HasOne<ProductVariant>().WithMany().HasForeignKey(value => value.VariantId).OnDelete(DeleteBehavior.Cascade);
        item.HasIndex(value => value.VariantId).HasDatabaseName("IX_price_list_overrides_variant_id");

        var channel = modelBuilder.Entity<ChannelPriceList>();
        channel.ToTable("channel_price_lists", "catalog");
        channel.HasKey(value => new { value.TenantId, value.Channel });
        channel.Property(value => value.TenantId).HasColumnName("tenant_id");
        channel.Property(value => value.Channel).HasColumnName("channel").HasConversion<string>().HasMaxLength(16);
        channel.Property(value => value.PriceListId)
            .HasColumnName("price_list_id")
            .HasConversion(id => id.Value, value => new PriceListId(value));
        // RESTRICT: una lista asignada a un canal no se borra; el handler lo dice antes con 409 y la FK cierra la carrera.
        channel.HasOne<PriceList>()
            .WithMany()
            .HasForeignKey(value => value.PriceListId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName(ChannelPriceListForeignKey);
        channel.HasIndex(value => value.PriceListId).HasDatabaseName("IX_channel_price_lists_price_list_id");
    }

    private static void ConfigureProduct(ModelBuilder modelBuilder)
    {
        var product = modelBuilder.Entity<Product>();
        product.ToTable("products", "catalog");
        product.HasKey(value => value.Id);
        product.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new ProductId(value))
            .ValueGeneratedNever();
        product.Property(value => value.TenantId).HasColumnName("tenant_id");
        product.Property(value => value.Name)
            .HasColumnName("name")
            .HasMaxLength(Product.NameMaxLength);
        product.Property(value => value.IsActive).HasColumnName("is_active");
        // Oculto por defecto, también para las filas de antes de la tienda: publicar es decisión del
        // tenant. El default de base es lo que hace que la migración no publique nada.
        product.Property(value => value.VisibleInStore)
            .HasColumnName("visible_in_store")
            .HasDefaultValue(false);
        // Maneja inventario (spec 2026-12-15). Default de base true: es lo que son los productos de
        // antes y lo que toma el INSERT de un pod viejo. Sin ValueGeneratedNever, EF omite el false
        // (el default CLR) y la base guarda true.
        product.Property(value => value.TracksInventory)
            .HasField("_tracksInventory")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("tracks_inventory")
            .HasDefaultValue(true)
            .ValueGeneratedNever();
        // Productos desde Shopify (spec 2026-11-17 §5.4). Nullable: null es un producto propio, que
        // es lo que son todos los de antes de la importación.
        product.Property(value => value.ExternalSource)
            .HasColumnName("external_source")
            .HasMaxLength(Product.ExternalSourceMaxLength);
        // Spec 2026-11-18 §3.1-§3.2: por nombre, text not null. El default de la base es el valor de
        // todo producto de antes, y coincide con el default CLR: no hace falta sentinel.
        product.Property(value => value.Kind)
            .HasColumnName("kind")
            .HasConversion<string>()
            .HasDefaultValue(ProductKind.Physical);
        product.Property(value => value.SalesUnit)
            .HasColumnName("sales_unit")
            .HasConversion<string>()
            .HasDefaultValue(SalesUnit.Unit);
        // El predicado de las lecturas de la tienda: sólo los publicados y activos. Incluye el nombre
        // porque la tienda ordena por él; con sólo tenant_id EF lo fundiría con IX_products_tenant.
        product.HasIndex(value => new { value.TenantId, value.Name })
            .HasDatabaseName("IX_products_tenant_store_visible")
            .HasFilter("visible_in_store AND is_active");
        // CAT-04. Nullable: hay productos ya cargados y una columna NOT NULL sin default los
        // rompe.
        product.Property(value => value.Description)
            .HasColumnName("description")
            .HasMaxLength(ProductDetails.DescriptionMaxLength);
        product.Property(value => value.TaxRateId)
            .HasColumnName("tax_rate_id")
            .HasConversion(
                id => id.HasValue ? id.Value.Value : (Guid?)null,
                value => value.HasValue ? new TaxRateId(value.Value) : null);
        // Acá sí hay FK: las dos tablas viven en el esquema catalog, del mismo módulo. RESTRICT y
        // no CASCADE — borrar una tasa no debe borrar productos.
        //
        // Pero la FK NO sabe de tenants: garantiza que la fila exista, no que sea del tenant del
        // producto. Eso lo verifica ProductTaxRateResolver en el handler, y lo cubre
        // CA-CAT-04-07.
        product.HasOne<TaxRate>()
            .WithMany()
            .HasForeignKey(value => value.TaxRateId)
            .OnDelete(DeleteBehavior.Restrict);
        product.Property(value => value.CategoryId)
            .HasColumnName("category_id")
            .HasConversion(
                id => id.HasValue ? id.Value.Value : (Guid?)null,
                value => value.HasValue ? new ProductCategoryId(value.Value) : null);
        // RESTRICT y no CASCADE; la FK no sabe de tenants, eso lo verifica ProductCategoryResolver.
        product.HasOne<ProductCategory>()
            .WithMany()
            .HasForeignKey(value => value.CategoryId)
            .OnDelete(DeleteBehavior.Restrict);
        product.HasIndex(value => value.CategoryId).HasDatabaseName("IX_products_category");
        product.Property(value => value.Version)
            .HasColumnName("version")
            .IsConcurrencyToken();
        product.Property(value => value.CreatedAt).HasColumnName("created_at");
        product.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        product.HasIndex(value => value.TenantId).HasDatabaseName("IX_products_tenant");

        // GIN trigram: ProductRepository.SearchAsync filtra `Name` con `ILIKE '%termino%'`
        // (comodín a ambos lados) — mismo razonamiento que `IX_customers_name_trgm`. El de Code
        // se mudó con la columna a IX_product_variants_code_trgm.
        product.HasIndex(value => value.Name)
            .HasDatabaseName("IX_products_name_trgm")
            .HasMethod("gin")
            .HasOperators("gin_trgm_ops");

        // Variantes (spec 2026-10-20): código, precios, escalas, empaques e imagen viven en la
        // variante o en la galería. ImageFileId y OptionIds son derivados y no se mapean.
        product.Ignore(value => value.ImageFileId);
        product.Ignore(value => value.OptionIds);

        // Tabla propia con FK a option_definitions, RESTRICT: una opción que algún producto usa no
        // se puede borrar ni por SQL (spec §3.1: se desactiva). Clave (producto, posición): las
        // filas se reemplazan en el lugar (Product.ReplaceOptions).
        product.OwnsMany<ProductOption>("_options", option =>
        {
            option.ToTable("product_options", "catalog");
            option.WithOwner().HasForeignKey("ProductId");
            option.Property<ProductId>("ProductId")
                .HasColumnName("product_id")
                .HasConversion(id => id.Value, value => new ProductId(value));
            option.Property(value => value.Position).HasColumnName("position").ValueGeneratedNever();
            option.Property(value => value.OptionDefinitionId)
                .HasColumnName("option_definition_id")
                .HasConversion(id => id.Value, value => new OptionDefinitionId(value));
            option.HasKey("ProductId", nameof(ProductOption.Position));
            option.HasOne<OptionDefinition>()
                .WithMany()
                .HasForeignKey(value => value.OptionDefinitionId)
                .OnDelete(DeleteBehavior.Restrict);
            option.HasIndex(value => value.OptionDefinitionId)
                .HasDatabaseName("IX_product_options_option_definition");
        });

        product.HasMany(value => value.Variants)
            .WithOne()
            .HasForeignKey(variant => variant.ProductId)
            .OnDelete(DeleteBehavior.Cascade);
        product.Navigation(value => value.Variants)
            .HasField("_variants")
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        product.HasMany(value => value.Gallery)
            .WithOne()
            .HasForeignKey("ProductId")
            .OnDelete(DeleteBehavior.Cascade);
        product.Navigation(value => value.Gallery)
            .HasField("_gallery")
            .UsePropertyAccessMode(PropertyAccessMode.Field);
    }

    private static void ConfigureGalleryImage(ModelBuilder modelBuilder)
    {
        var image = modelBuilder.Entity<ProductGalleryImage>();
        image.ToTable("product_gallery_images", "catalog");
        image.HasKey(value => value.Id);
        image.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        image.Property<ProductId>("ProductId")
            .HasColumnName("product_id")
            .HasConversion(id => id.Value, value => new ProductId(value));
        // Sin FK: apunta a storage.file_resources, y catalog no referencia las tablas de otro
        // módulo. Es un Guid suelto, como lo era products.image_file_id.
        image.Property(value => value.FileId).HasColumnName("file_id");
        image.Property(value => value.Position).HasColumnName("position");
        // Sin índice único sobre (producto, posición) ni (producto, archivo): la galería se reordena
        // en el lugar y dos filas intercambian posición en el mismo guardado. La unicidad la
        // garantiza el agregado (catalog.product.gallery_duplicate) bajo la Version del producto.
        image.HasIndex("ProductId").HasDatabaseName("IX_product_gallery_images_product");
        // Para ProductGalleryFileReferenceProbe: saber si algún producto todavía tiene el archivo.
        image.HasIndex(value => value.FileId).HasDatabaseName("IX_product_gallery_images_file");
    }

    private static void ConfigureProductVariant(ModelBuilder modelBuilder)
    {
        var variant = modelBuilder.Entity<ProductVariant>();
        variant.ToTable("product_variants", "catalog");
        variant.HasKey(value => value.Id);
        variant.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new VariantId(value))
            .ValueGeneratedNever();
        variant.Property(value => value.ProductId)
            .HasColumnName("product_id")
            .HasConversion(id => id.Value, value => new ProductId(value));
        variant.Property(value => value.TenantId).HasColumnName("tenant_id");
        variant.Property(value => value.Code)
            .HasColumnName("code")
            .HasMaxLength(ProductVariant.CodeMaxLength);
        variant.Property(value => value.Barcode)
            .HasColumnName("barcode")
            .HasMaxLength(ProductVariant.BarcodeMaxLength);
        // integer[] de PostgreSQL y no una tabla hija: es un puñado de números sin identidad
        // propia, que se reemplaza entero con la variante y nunca se consulta por separado.
        variant.PrimitiveCollection(value => value.PackagingUnits)
            .HasColumnName("packaging_units")
            .IsRequired()
            .HasDefaultValueSql("'{}'");
        variant.Property(value => value.GalleryImageId).HasColumnName("gallery_image_id");
        variant.Property(value => value.IsActive).HasColumnName("is_active");
        variant.Property(value => value.Position).HasColumnName("position");
        variant.Property(value => value.CombinationKey)
            .HasColumnName("combination_key")
            .IsRequired();
        variant.Ignore(value => value.OptionValueIds);
        variant.Ignore(value => value.PricedCurrencies);

        // SET NULL y no CASCADE: quitar la foto de la galería no borra la variante, que vuelve a
        // la principal del producto. El agregado ya lo evita (image_not_in_gallery); la FK es la
        // red para el SQL a mano.
        variant.HasOne<ProductGalleryImage>()
            .WithMany()
            .HasForeignKey(value => value.GalleryImageId)
            .OnDelete(DeleteBehavior.SetNull);

        // Spec D3. Owned, not an entity of its own: a price has no identity outside its variant and
        // always loads with it. This collection is the only price: the legacy price_base_usd and
        // price_base_cop columns of products were dropped by DropLegacyProductPriceColumns (deploy N+1).
        variant.OwnsMany(value => value.Prices, price =>
        {
            price.ToTable("product_prices", "catalog", table =>
                table.HasCheckConstraint("CK_product_prices_amount_not_negative", "amount >= 0"));
            price.WithOwner().HasForeignKey("VariantId");
            price.Property<VariantId>("VariantId")
                .HasColumnName("variant_id")
                .HasConversion(id => id.Value, value => new VariantId(value));
            price.Property(value => value.Currency)
                .HasColumnName("currency")
                .HasColumnType("character(3)")
                .HasMaxLength(3);
            price.Property(value => value.Amount).HasColumnName("amount").HasPrecision(18, 2);
            price.HasKey("VariantId", nameof(ProductPrice.Currency));
        });
        variant.Navigation(value => value.Prices).UsePropertyAccessMode(PropertyAccessMode.Field);

        // Costo unitario manual (spec 2026-11-10): tabla propia y no una columna de product_prices,
        // porque no es parte del precio y su ausencia (sin fila) significa «costo desconocido». El
        // CHECK es > 0: un cero se confundiría con «gratis» en el reporte de margen.
        variant.OwnsMany(value => value.Costs, cost =>
        {
            cost.ToTable("product_variant_costs", "catalog", table =>
                table.HasCheckConstraint("CK_product_variant_costs_amount_positive", "amount > 0"));
            cost.WithOwner().HasForeignKey("VariantId");
            cost.Property<VariantId>("VariantId")
                .HasColumnName("variant_id")
                .HasConversion(id => id.Value, value => new VariantId(value));
            cost.Property(value => value.Currency)
                .HasColumnName("currency")
                .HasColumnType("character(3)")
                .HasMaxLength(3);
            cost.Property(value => value.Amount).HasColumnName("amount").HasPrecision(18, 2);
            cost.HasKey("VariantId", nameof(ProductVariantCost.Currency));
        });
        variant.Navigation(value => value.Costs).UsePropertyAccessMode(PropertyAccessMode.Field);

        // Mismo criterio que product_options: FK RESTRICT a option_values, para que un valor en
        // uso no se borre ni por SQL; y el índice por valor sirve la pregunta «¿está en uso?».
        variant.OwnsMany<ProductVariantOptionValue>("_optionValues", value =>
        {
            value.ToTable("product_variant_option_values", "catalog");
            value.WithOwner().HasForeignKey("VariantId");
            value.Property<VariantId>("VariantId")
                .HasColumnName("variant_id")
                .HasConversion(id => id.Value, id => new VariantId(id));
            value.Property(row => row.Position).HasColumnName("position").ValueGeneratedNever();
            value.Property(row => row.OptionValueId).HasColumnName("option_value_id");
            value.HasKey("VariantId", nameof(ProductVariantOptionValue.Position));
            value.HasOne<OptionValue>()
                .WithMany()
                .HasForeignKey(row => row.OptionValueId)
                .OnDelete(DeleteBehavior.Restrict);
            value.HasIndex(row => row.OptionValueId)
                .HasDatabaseName("IX_product_variant_option_values_option_value");
        });

        variant.HasMany(value => value.PriceScales)
            .WithOne()
            .HasForeignKey(scale => scale.VariantId)
            .OnDelete(DeleteBehavior.Cascade);
        variant.Navigation(value => value.PriceScales)
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        // La unicidad que promete el código (spec §3.3): por tenant entre **todas** las variantes,
        // sin filtro parcial —desactivar no libera el código, como antes con
        // IX_products_tenant_code—, y con mayúsculas, igual que el índice de antes y que la
        // comparación ordinal del agregado. Nombrado a propósito: CatalogUnitOfWork traduce la
        // violación por nombre de índice (lección de SDD-CT-06).
        variant.HasIndex(value => new { value.TenantId, value.Code })
            .IsUnique()
            .HasDatabaseName("IX_product_variants_tenant_code");
        // Opcional y único cuando existe: parcial, así las variantes sin código de barras no chocan.
        variant.HasIndex(value => new { value.TenantId, value.Barcode })
            .IsUnique()
            .HasFilter("barcode IS NOT NULL")
            .HasDatabaseName("IX_product_variants_tenant_barcode");
        // **No** único: la combinación es única sólo entre variantes activas (§3.3.1), y aun así
        // un índice único parcial chocaría cuando un PUT intercambia combinaciones entre dos
        // variantes (PostgreSQL revisa fila por fila). La unicidad la hace cumplir el agregado
        // (catalog.variant.combination_duplicate) bajo la Version del producto; este índice sirve
        // para buscar la variante de un producto por su combinación.
        variant.HasIndex(value => new { value.ProductId, value.CombinationKey })
            .HasDatabaseName("IX_product_variants_product_combination");
        // El buscador filtra Code con ILIKE '%término%'; mismo motivo que IX_products_name_trgm.
        variant.HasIndex(value => value.Code)
            .HasDatabaseName("IX_product_variants_code_trgm")
            .HasMethod("gin")
            .HasOperators("gin_trgm_ops");
    }

    private static void ConfigureOptionDefinition(ModelBuilder modelBuilder)
    {
        var option = modelBuilder.Entity<OptionDefinition>();
        option.ToTable("option_definitions", "catalog");
        option.HasKey(value => value.Id);
        option.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new OptionDefinitionId(value))
            .ValueGeneratedNever();
        option.Property(value => value.TenantId).HasColumnName("tenant_id");
        option.Property(value => value.Name)
            .HasColumnName("name")
            .HasMaxLength(OptionDefinition.NameMaxLength);
        option.Property(value => value.IsActive).HasColumnName("is_active");
        option.Property(value => value.Version)
            .HasColumnName("version")
            .IsConcurrencyToken();
        option.Property(value => value.CreatedAt).HasColumnName("created_at");
        option.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        // El único por (tenant, lower(name)) lo crea AddProductVariants con SQL a mano
        // (IX_option_definitions_tenant_name), como IX_tags_tenant_name: EF no modela índices
        // sobre expresiones. Éste es el de listar la biblioteca de un tenant.
        option.HasIndex(value => value.TenantId).HasDatabaseName("IX_option_definitions_tenant");

        // Entidad y no owned: product_variant_option_values la referencia con FK, y un tipo owned
        // no puede ser principal de una relación con otro.
        option.HasMany(value => value.Values)
            .WithOne()
            .HasForeignKey("OptionDefinitionId")
            .OnDelete(DeleteBehavior.Cascade);
        option.Navigation(value => value.Values)
            .HasField("_values")
            .UsePropertyAccessMode(PropertyAccessMode.Field);
    }

    private static void ConfigureOptionValue(ModelBuilder modelBuilder)
    {
        var value = modelBuilder.Entity<OptionValue>();
        value.ToTable("option_values", "catalog");
        value.HasKey(row => row.Id);
        value.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
        value.Property<OptionDefinitionId>("OptionDefinitionId")
            .HasColumnName("option_definition_id")
            .HasConversion(id => id.Value, id => new OptionDefinitionId(id));
        value.Property(row => row.Value)
            .HasColumnName("value")
            .HasMaxLength(OptionDefinition.ValueMaxLength);
        value.Property(row => row.Position).HasColumnName("position");
        value.Property(row => row.IsActive).HasColumnName("is_active");
        // Sin índice único sobre el valor: un PUT puede intercambiar dos nombres en el mismo
        // guardado. La unicidad sin mayúsculas la hace cumplir OptionDefinition bajo su Version.
        value.HasIndex("OptionDefinitionId").HasDatabaseName("IX_option_values_option_definition");
    }

    private static void ConfigureTaxRate(ModelBuilder modelBuilder)
    {
        var taxRate = modelBuilder.Entity<TaxRate>();
        taxRate.ToTable("tax_rates", "catalog");
        taxRate.HasKey(value => value.Id);
        taxRate.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new TaxRateId(value))
            .ValueGeneratedNever();
        taxRate.Property(value => value.TenantId).HasColumnName("tenant_id");
        taxRate.Property(value => value.Name)
            .HasColumnName("name")
            .HasMaxLength(TaxRate.NameMaxLength);
        taxRate.Property(value => value.Percentage)
            .HasColumnName("percentage")
            .HasPrecision(6, 3);
        taxRate.Property(value => value.Type)
            .HasColumnName("type")
            .HasMaxLength(TaxRate.TypeMaxLength);
        taxRate.Property(value => value.Country)
            .HasColumnName("country")
            .HasMaxLength(TaxRate.CountryLength)
            .IsFixedLength();
        taxRate.Property(value => value.MinimumBase)
            .HasColumnName("minimum_base")
            .HasPrecision(14, 2);
        // Sin FK a geography.cities a propósito: Catalog migra antes que Geography (spec ReteICA por empresa, A9). Que la
        // ciudad exista lo revisa CreateTaxRateHandler.
        taxRate.Property(value => value.CityId).HasColumnName("city_id");
        // Spec 2026-11-18 §4.2: por nombre, text not null. El default es el de toda tasa de antes y coincide con el
        // default CLR, así que no hace falta sentinel.
        taxRate.Property(value => value.AppliesTo)
            .HasColumnName("applies_to")
            .HasConversion<string>()
            .HasDefaultValue(WithholdingScope.All);
        taxRate.Ignore(value => value.Behavior);
        taxRate.Ignore(value => value.Scope);
        taxRate.Ignore(value => value.Withholds);
        taxRate.Ignore(value => value.VatPercentage);
        taxRate.Property(value => value.IsActive).HasColumnName("is_active");
        taxRate.Property(value => value.Version)
            .HasColumnName("version")
            .IsConcurrencyToken();
        taxRate.Property(value => value.CreatedAt).HasColumnName("created_at");
        taxRate.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        taxRate.HasIndex(value => value.TenantId).HasDatabaseName("IX_tax_rates_tenant");
        // Mismo criterio que IX_products_tenant_code, y el mismo nombre explícito: la traducción
        // de la violación de unicidad discrimina por nombre de índice, no sólo por SqlState.
        // Con dos índices únicos en el mismo esquema, confundirlos manda al llamador a corregir
        // el campo equivocado — la lección de SDD-CT-06.
        //
        // Owner, 2026-11-15: el nombre se puede repetir; lo que no se repite es nombre + porcentaje + base mínima.
        // NULLS NOT DISTINCT porque minimum_base es nullable: sin él, dos tasas iguales sin base no chocarían.
        // Spec 2026-11-18 §4.2: el alcance también distingue. Cambiar el alcance es crear otra tasa, así que la misma
        // Retefuente para bienes y para servicios tiene que poder convivir. El nombre del índice no cambia: es el que
        // CatalogUnitOfWork traduce a catalog.tax_rate.name_taken.
        taxRate.HasIndex(value => new { value.TenantId, value.Name, value.Percentage, value.MinimumBase, value.AppliesTo })
            .IsUnique()
            .AreNullsDistinct(false)
            .HasDatabaseName("IX_tax_rates_tenant_name_percentage_base");
        // No único: un municipio puede tener varias tarifas (una por actividad CIIU) y la empresa elige una.
        taxRate.HasIndex(value => new { value.TenantId, value.Type, value.CityId })
            .HasDatabaseName("IX_tax_rates_tenant_type_city");
    }

    // Sin tenant_id a propósito: la UVT es un dato de la plataforma, como las ciudades de Geography.
    private static void ConfigureTaxUnitValue(ModelBuilder modelBuilder)
    {
        var unit = modelBuilder.Entity<TaxUnitValue>();
        unit.ToTable("tax_unit_values", "catalog");
        unit.HasKey(value => new { value.Country, value.Year });
        unit.Property(value => value.Country)
            .HasColumnName("country")
            .HasMaxLength(TaxUnitValue.CountryLength)
            .IsFixedLength();
        unit.Property(value => value.Year).HasColumnName("year");
        unit.Property(value => value.Value)
            .HasColumnName("value")
            .HasPrecision(14, 2);
        unit.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        unit.Property(value => value.UpdatedBy).HasColumnName("updated_by");
    }

    private static void ConfigureProductCategory(ModelBuilder modelBuilder)
    {
        var category = modelBuilder.Entity<ProductCategory>();
        category.ToTable("product_categories", "catalog");
        category.HasKey(value => value.Id);
        category.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new ProductCategoryId(value))
            .ValueGeneratedNever();
        category.Property(value => value.TenantId).HasColumnName("tenant_id");
        category.Property(value => value.Name)
            .HasColumnName("name")
            .HasMaxLength(ProductCategory.NameMaxLength);
        category.Property(value => value.ParentId)
            .HasColumnName("parent_id")
            .HasConversion(
                id => id.HasValue ? id.Value.Value : (Guid?)null,
                value => value.HasValue ? new ProductCategoryId(value.Value) : null);
        // RESTRICT: borrar una categoría con hijas no debe arrastrarlas.
        category.HasOne<ProductCategory>()
            .WithMany()
            .HasForeignKey(value => value.ParentId)
            .OnDelete(DeleteBehavior.Restrict);
        category.Property(value => value.Version)
            .HasColumnName("version")
            .IsConcurrencyToken();
        category.Property(value => value.CreatedAt).HasColumnName("created_at");
        category.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        // Quick access of the register (spec 2026-10-26-categorias-pos-acceso-rapido D-4): a column
        // here and not a POS table, because POS has no settings table and the aggregate is Catalog's.
        // No unique index on (tenant_id, position): EF writes a reorder row by row, and a swap
        // would trip a non-deferrable index halfway. Contiguity is ProductCategoryQuickAccess's job.
        category.Property(value => value.PosQuickAccessPosition).HasColumnName("pos_quick_access_position");
        category.HasIndex(value => value.TenantId).HasDatabaseName("IX_product_categories_tenant");
        category.HasIndex(value => value.ParentId).HasDatabaseName("IX_product_categories_parent");
        // El índice único (tenant_id, parent_id, lower(name)) NULLS NOT DISTINCT no se modela acá:
        // EF no expresa índices sobre expresiones. Se crea a mano en la migración
        // AddProductCategories, y CatalogUnitOfWork lo traduce por nombre.
    }

    private static void ConfigurePriceScale(ModelBuilder modelBuilder)
    {
        var scale = modelBuilder.Entity<PriceScale>();
        scale.ToTable("product_price_scales", "catalog");
        scale.HasKey(value => value.Id);
        scale.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new PriceScaleId(value))
            .ValueGeneratedNever();
        // De la variante desde AddProductVariants (antes product_id); la relación, con CASCADE,
        // la declara ConfigureProductVariant.
        scale.Property(value => value.VariantId)
            .HasColumnName("variant_id")
            .HasConversion(id => id.Value, value => new VariantId(value));
        scale.Property(value => value.TenantId).HasColumnName("tenant_id");
        scale.Property(value => value.FromUnit).HasColumnName("from_unit");
        scale.Property(value => value.ToUnit).HasColumnName("to_unit");
        scale.Property(value => value.Discount).HasColumnName("discount").HasPrecision(5, 2);
        // Como texto y no como el entero por defecto de EF: una fila legible a simple vista en
        // sql vale más que los cuatro bytes que ahorra un smallint acá. Nullable desde
        // MakePriceScaleRestrictionNullable: la copia de escalas deja tramos sin restricción.
        scale.Property(value => value.Restriction)
            .HasColumnName("restriction")
            .HasConversion<string>()
            .HasMaxLength(20);
        scale.Property(value => value.Multiple).HasColumnName("multiple");
        scale.Property(value => value.AllowGrouping).HasColumnName("allow_grouping");
        // No stored finals: DropLegacyProductPriceColumns dropped final_usd/final_cop, and a final is
        // always PriceScale.FinalFor over the variant's price.
        scale.HasIndex(value => value.VariantId).HasDatabaseName("IX_product_price_scales_variant");
    }

    private static void ConfigureProductPriceChange(ModelBuilder modelBuilder)
    {
        var change = modelBuilder.Entity<ProductPriceChange>();
        change.ToTable("product_price_changes", "catalog");
        change.HasKey(value => value.Id);
        change.Property(value => value.Id)
            .HasColumnName("id")
            .HasConversion(id => id.Value, value => new ProductPriceChangeId(value))
            .ValueGeneratedNever();
        change.Property(value => value.TenantId).HasColumnName("tenant_id");
        change.Property(value => value.ProductId)
            .HasColumnName("product_id")
            .HasConversion(id => id.Value, value => new ProductId(value));
        // Spec §3.5: el cambio es de una variante. product_id se queda para que el reporte agrupe
        // por producto sin juntar product_variants.
        change.Property(value => value.VariantId)
            .HasColumnName("variant_id")
            .HasConversion(id => id.Value, value => new VariantId(value));
        // Como texto, mismo criterio que PriceScale.Restriction: una fila del histórico se lee a
        // mano cuando alguien discute un precio, y "ScaleDiscount" se entiende donde un 2 no.
        change.Property(value => value.Field)
            .HasColumnName("field")
            .HasConversion<string>()
            .HasMaxLength(20);
        // Spec D5: which currency a PriceBase row talks about; null for ScaleDiscount.
        change.Property(value => value.Currency)
            .HasColumnName("currency")
            .HasColumnType("character(3)")
            .HasMaxLength(3);
        // Nullable de verdad: sólo las filas de ScaleDiscount los llenan. Ver
        // ProductPriceChange.ScaleFromUnit.
        change.Property(value => value.ScaleFromUnit).HasColumnName("scale_from_unit");
        change.Property(value => value.ScaleToUnit).HasColumnName("scale_to_unit");
        // The same precision as product_prices.amount: the history has to hold any value the
        // source column accepted, or it would round the evidence.
        change.Property(value => value.PreviousValue)
            .HasColumnName("previous_value")
            .HasPrecision(18, 2);
        change.Property(value => value.NewValue)
            .HasColumnName("new_value")
            .HasPrecision(18, 2);
        change.Property(value => value.ChangedBy).HasColumnName("changed_by");
        change.Property(value => value.ChangedAt).HasColumnName("changed_at");

        // CASCADE, igual que product_price_scales y a diferencia de la FK de TaxRate: el
        // histórico de precios de un producto que ya no existe no tiene a quién describir, y
        // dejarlo con RESTRICT haría que ningún producto se pueda borrar nunca.
        change.HasOne<Product>()
            .WithMany()
            .HasForeignKey(value => value.ProductId)
            .OnDelete(DeleteBehavior.Cascade);
        // CASCADE por el mismo motivo: borrar una variante sin uso (spec §3.3) se lleva su historia.
        change.HasOne<ProductVariant>()
            .WithMany()
            .HasForeignKey(value => value.VariantId)
            .OnDelete(DeleteBehavior.Cascade);
        change.HasIndex(value => value.VariantId)
            .HasDatabaseName("IX_product_price_changes_variant");

        change.HasIndex(value => value.TenantId)
            .HasDatabaseName("IX_product_price_changes_tenant");
        // El reporte pregunta "qué cambió en este tenant entre estas dos fechas", y ése es un
        // recorrido de rango sobre changed_at dentro de un tenant. Con sólo el índice de arriba
        // la consulta trae todo el histórico del tenant y filtra la fecha en memoria.
        change.HasIndex(value => new { value.TenantId, value.ChangedAt })
            .HasDatabaseName("IX_product_price_changes_tenant_changed_at");
    }

    private static void ConfigureOutboxProjection(ModelBuilder modelBuilder)
    {
        var outbox = modelBuilder.Entity<CatalogOutboxMessage>();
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

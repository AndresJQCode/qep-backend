using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Catalog.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Catalog en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class CatalogRegistration
{
    /// <summary>Casos de uso y validadores de Catalog, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddCatalogModule(this IServiceCollection services)
    {
        services.AddScoped<
            IQueryHandler<ListProductsQuery, ProductPage>,
            ListProductsHandler>();
        services.AddScoped<
            IQueryHandler<GetProductQuery, ProductDto>,
            GetProductHandler>();
        services.AddScoped<
            ICommandHandler<ExportProductsCommand, ExportProductsResult>,
            ExportProductsHandler>();
        // Tarjeta 549: la importación de productos desde Excel. La vista previa y la confirmación comparten el analizador; el validador de
        // fila entra con AddValidatorsFromAssemblyContaining de abajo.
        services.AddScoped<
            IQueryHandler<GetProductImportTemplateQuery, ProductImportTemplateFile>,
            GetProductImportTemplateHandler>();
        services.AddScoped<
            ICommandHandler<PreviewProductImportCommand, ProductImportPreviewDto>,
            PreviewProductImportHandler>();
        services.AddScoped<
            ICommandHandler<ImportProductsCommand, ProductImportResultDto>,
            ImportProductsHandler>();
        services.AddScoped<ProductImportAnalyzer>();
        services.AddScoped<
            IQueryHandler<GetCurrenciesInUseQuery, IReadOnlyList<string>>,
            GetCurrenciesInUseHandler>();
        services.AddScoped<
            IQueryHandler<GetProductIdentifierAvailabilityQuery, ProductIdentifierAvailabilityDto>,
            GetProductIdentifierAvailabilityHandler>();
        services.AddScoped<
            ICommandHandler<CreateProductCommand, ProductDto>,
            CreateProductHandler>();
        services.AddScoped<
            ICommandHandler<UpdateProductCommand, ProductDto>,
            UpdateProductHandler>();
        services.AddScoped<
            ICommandHandler<DeleteProductCommand, ProductDeletedResult>,
            DeleteProductHandler>();
        services.AddScoped<
            ICommandHandler<CopyPriceScalesCommand, IReadOnlyList<ProductDto>>,
            CopyPriceScalesHandler>();
        services.AddScoped<
            ICommandHandler<SetProductsStoreVisibilityCommand, ProductStoreVisibilityResult>,
            SetProductsStoreVisibilityHandler>();
        services.AddScoped<
            ICommandHandler<DeactivateProductCommand, ProductDto>,
            DeactivateProductHandler>();
        services.AddScoped<
            ICommandHandler<ActivateProductCommand, ProductDto>,
            ActivateProductHandler>();
        // Los handlers se registran uno por uno, no por escaneo de ensamblado. Un caso de uso
        // nuevo que se olvide acá compila, mapea su endpoint y falla recién en runtime con 500
        // al no poder resolverlo el dispatcher — el mismo modo de falla que un permiso sin su
        // AddPolicy. Los cinco de tasas costaron una corrida entera de las pruebas de
        // integración: 18 de 18 en rojo con InternalServerError.
        services.AddScoped<
            IQueryHandler<ListTaxRatesQuery, IReadOnlyList<TaxRateDto>>,
            ListTaxRatesHandler>();
        services.AddScoped<
            IQueryHandler<GetTaxRateQuery, TaxRateDto>,
            GetTaxRateHandler>();
        services.AddScoped<
            IQueryHandler<GetTaxRateOptionsQuery, TaxRateOptionsDto>,
            GetTaxRateOptionsHandler>();
        services.AddScoped<
            ICommandHandler<CreateTaxRateCommand, TaxRateDto>,
            CreateTaxRateHandler>();
        services.AddScoped<
            ICommandHandler<UpdateTaxRateCommand, TaxRateDto>,
            UpdateTaxRateHandler>();
        services.AddScoped<
            ICommandHandler<DeactivateTaxRateCommand, TaxRateDto>,
            DeactivateTaxRateHandler>();
        services.AddScoped<
            ICommandHandler<ActivateTaxRateCommand, TaxRateDto>,
            ActivateTaxRateHandler>();
        // CAT-06. Los handlers se registran a mano, uno por uno: olvidarse de esta línea deja el
        // endpoint mapeado y el dispatcher sin a quién llamar, y el síntoma es **500, no 404** —
        // no se parece en nada a la causa. Es el mismo defecto que el README documenta para las
        // políticas de permiso.
        services.AddScoped<
            ICommandHandler<DeleteTaxRateCommand, TaxRateDeletedResult>,
            DeleteTaxRateHandler>();
        // La consola de la unidad tributaria del operador: también a mano, y sin el registro el síntoma es 500.
        services.AddScoped<IQueryHandler<ListTaxUnitsQuery, TaxUnitsDto>, ListTaxUnitsHandler>();
        services.AddScoped<ICommandHandler<SetTaxUnitValueCommand, TaxUnitValueDto>, SetTaxUnitValueHandler>();
        // La biblioteca de opciones de Catalog. Mismo registro a mano que las tasas.
        services.AddScoped<IQueryHandler<ListOptionsQuery, OptionsResponse>, ListOptionsHandler>();
        services.AddScoped<ICommandHandler<CreateOptionCommand, OptionResponse>, CreateOptionHandler>();
        services.AddScoped<ICommandHandler<UpdateOptionCommand, OptionResponse>, UpdateOptionHandler>();
        services.AddScoped<ICommandHandler<DeleteOptionCommand, OptionDeletedResult>, DeleteOptionHandler>();
        services.AddScoped<IQueryHandler<ListCategoriesQuery, IReadOnlyList<CategoryDto>>, ListCategoriesHandler>();
        services.AddScoped<ICommandHandler<CreateCategoryCommand, CategoryDto>, CreateCategoryHandler>();
        services.AddScoped<ICommandHandler<UpdateCategoryCommand, CategoryDto>, UpdateCategoryHandler>();
        services.AddScoped<ICommandHandler<DeleteCategoryCommand, CategoryDeletedResult>, DeleteCategoryHandler>();
        services.AddScoped<
            ICommandHandler<ReplacePosQuickAccessCommand, IReadOnlyList<CategoryDto>>,
            ReplacePosQuickAccessHandler>();
        // Spec 2026-11-22 (listas de precios por canal). Los validadores entran con AddValidatorsFromAssemblyContaining del módulo.
        services.AddScoped<IQueryHandler<ListPriceListsQuery, PriceListsResponse>, ListPriceListsHandler>();
        services.AddScoped<IQueryHandler<GetPriceListQuery, PriceListDetailDto>, GetPriceListHandler>();
        services.AddScoped<ICommandHandler<CreatePriceListCommand, PriceListDetailDto>, CreatePriceListHandler>();
        services.AddScoped<ICommandHandler<UpdatePriceListCommand, PriceListDetailDto>, UpdatePriceListHandler>();
        services.AddScoped<ICommandHandler<DeletePriceListCommand, bool>, DeletePriceListHandler>();
        services.AddScoped<
            IQueryHandler<ListPriceListOverridesQuery, PriceListOverridesPageDto>, ListPriceListOverridesHandler>();
        services.AddScoped<
            ICommandHandler<UpdatePriceListOverridesCommand, PriceListOverridesWriteDto>, UpdatePriceListOverridesHandler>();
        services.AddScoped<IQueryHandler<GetChannelPricesQuery, ChannelPricesDto>, GetChannelPricesHandler>();
        services.AddScoped<ICommandHandler<UpdateChannelPricesCommand, ChannelPricesDto>, UpdateChannelPricesHandler>();
        services.AddScoped<IPriceListUsage, CatalogPriceListUsage>();
        services.AddScoped<IPriceListPricing, PriceListPricing>();
        services.AddValidatorsFromAssemblyContaining<CreateProductValidator>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Catalog: conectan el módulo con otros módulos o con el host, que Catalog no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddCatalogModuleAdapters(this IServiceCollection services)
    {
        // CAT-05 — el único punto donde `catalog` y `storage` se tocan, y es acá a propósito:
        // ningún módulo referencia al otro, el composition root los cablea. Va después de los
        // dos AddXInfrastructure porque el adaptador depende de servicios que ellos registran.
        services.AddScoped<IProductImageLookup, ProductImageLookup>();
        // Variantes: «¿alguna línea vende esta variante?» mira Quotations y Pos, que
        // Catalog no referencia. Scoped como el CatalogDbContext sobre el que corre, para que la
        // consulta comparta la transacción del PUT.
        services.AddScoped<IVariantUsageChecker, CatalogVariantUsageChecker>();
        services.AddScoped<IVariantWmsUsageChecker, CatalogVariantUsageChecker>();
        // Productos desde Shopify (spec 2026-11-17 §5.4): el camino de sistema de Catalog, sin miembro. Scoped como el
        // CatalogDbContext sobre el que guarda, para que el adaptador de Shopify lo enrole en su transacción.
        services.AddScoped<IExternalProductWriter, ExternalProductWriter>();
        // Borrado de producto (spec 2026-11-08): congelar y quitar las líneas de Quotations y las de las solicitudes
        // nuevas de la tienda, que Catalog no referencia. Scoped como el CatalogDbContext sobre el que corre, para que
        // todo comparta la transacción del DELETE.
        services.AddScoped<IProductDeletionCleanup, CatalogProductDeletionCleanup>();

        services.AddScoped<IProductExportStorage, ProductExportStorage>();
        // Impuestos por tipo (spec 2026-11-10 §7.2): Catalog verifica el país de una tasa contra las empresas del tenant.
        services.AddScoped<ITaxRateCountrySource, TaxRateCountrySource>();
        services.AddScoped<ITaxRateCustomerUsage, TaxRateCustomerUsage>();
        // ReteICA por empresa (spec 2026-11-12 §7.2): Catalog valida y pinta el municipio de una tasa municipal.
        services.AddScoped<ITaxRateGeographyLookup, TaxRateGeographyLookup>();
        services.AddScoped<ITaxRateCompanyUsage, TaxRateCompanyUsage>();
        return services;
    }

    /// <summary>Los permisos de Catalog, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddCatalogModulePermissions(this IServiceCollection services)
    {
        services.AddSingleton(new PermissionDefinition(
            CatalogPermissions.ProductRead,
            "Leer productos",
            "Permite consultar el catálogo de productos del tenant.",
            "Catalog",
            "low",
            RequiredModules: [ModuleKeys.Catalog])
        {
            Shape = new("catalog.product", "Productos", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            CatalogPermissions.ProductManage,
            "Gestionar productos",
            "Permite crear, editar e inactivar productos.",
            "Catalog",
            "medium",
            RequiredModules: [ModuleKeys.Catalog])
        {
            Shape = new("catalog.product", "Productos", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            CatalogPermissions.TaxRateRead,
            "Leer tasas de impuesto",
            "Permite consultar las tasas de impuesto del tenant.",
            "Catalog",
            "low",
            RequiredModules: [ModuleKeys.Catalog])
        {
            Shape = new("catalog.tax_rate", "Tasas de impuesto", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            CatalogPermissions.TaxRateManage,
            "Gestionar tasas de impuesto",
            "Permite crear, editar e inactivar tasas de impuesto.",
            "Catalog",
            "high",
            RequiredModules: [ModuleKeys.Catalog])
        {
            Shape = new("catalog.tax_rate", "Tasas de impuesto", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            CatalogPermissions.ProductCostRead,
            "Ver costos de productos",
            "Permite ver el costo unitario de las variantes.",
            "Catalog",
            "medium",
            RequiredModules: [ModuleKeys.Catalog])
        {
            Shape = new("catalog.product_cost", "Costos", "read"),
        });
        // Spec 2026-11-22 (D-10): sin [wholesale]: el POS, la tienda y las cotizaciones usan listas sin el módulo mayorista.
        services.AddSingleton(new PermissionDefinition(
            CatalogPermissions.PriceListManage,
            "Gestionar listas de precios",
            "Permite crear, editar y borrar listas de precios, sus precios fijos y asignarlas a los canales.",
            "Catalog",
            "medium",
            RequiredModules: [ModuleKeys.Catalog])
        {
            Shape = new("catalog.price_list", "Listas de precios", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            CatalogPermissions.ProductCostManage,
            "Gestionar costos de productos",
            "Permite escribir y borrar el costo unitario de las variantes.",
            "Catalog",
            "medium",
            RequiredModules: [ModuleKeys.Catalog])
        {
            Shape = new("catalog.product_cost", "Costos", "manage"),
        });
        return services;
    }

    /// <summary>Los permisos de la consola de operador que son de Catalog. Van en su tramo del catálogo, entre los de los otros módulos: el orden es el de hoy.</summary>
    internal static IServiceCollection AddCatalogModuleOperatorPermissions(this IServiceCollection services)
    {
        // Spec 2026-11-10: la unidad tributaria. Cargar un valor mueve el umbral de las retenciones de todos los tenants: "high".
        services.AddSingleton(new PermissionDefinition(
            CatalogOperatorPermissions.TaxUnitsRead,
            "Ver la unidad tributaria",
            "Permite ver el valor de la unidad tributaria (UVT) cargado por país y año.",
            "Operator",
            "medium",
            RequiredModules: [])
        {
            Shape = new("operator.tax_units", "Unidad tributaria", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            CatalogOperatorPermissions.TaxUnitsManage,
            "Gestionar la unidad tributaria",
            "Permite cargar y corregir el valor de la unidad tributaria de un año, que fija desde qué base se retiene en todos los tenants.",
            "Operator",
            "high",
            RequiredModules: [])
        {
            Shape = new("operator.tax_units", "Unidad tributaria", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Catalog: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddCatalogModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddCatalogModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            .AddPolicy(
                CatalogPermissions.ProductRead,
                policy => AddPermissionRequirement(policy, CatalogPermissions.ProductRead))
            .AddPolicy(
                CatalogPermissions.ProductManage,
                policy => AddPermissionRequirement(policy, CatalogPermissions.ProductManage))
            .AddPolicy(
                CatalogPermissions.ProductCostRead,
                policy => AddPermissionRequirement(policy, CatalogPermissions.ProductCostRead))
            .AddPolicy(
                CatalogPermissions.ProductCostManage,
                policy => AddPermissionRequirement(policy, CatalogPermissions.ProductCostManage))
            // Spec 2026-11-22: sin esta política, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                CatalogPermissions.PriceListManage,
                policy => AddPermissionRequirement(policy, CatalogPermissions.PriceListManage))
            // La otra mitad del permiso. Sin esta política RequireAuthorization no resuelve y el
            // síntoma es 500, no 403 — un error que no se parece en nada a su causa. Por eso
            // CA-CAT-03-10 verifica que la política resuelva, y no sólo que el permiso figure en
            // el catálogo.
            .AddPolicy(
                CatalogPermissions.TaxRateRead,
                policy => AddPermissionRequirement(policy, CatalogPermissions.TaxRateRead))
            .AddPolicy(
                CatalogPermissions.TaxRateManage,
                policy => AddPermissionRequirement(policy, CatalogPermissions.TaxRateManage))
            // Sin estas dos, RequireAuthorization de la consola de la unidad tributaria no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                CatalogOperatorPermissions.TaxUnitsRead,
                policy => AddPermissionRequirement(policy, CatalogOperatorPermissions.TaxUnitsRead))
            .AddPolicy(
                CatalogOperatorPermissions.TaxUnitsManage,
                policy => AddPermissionRequirement(policy, CatalogOperatorPermissions.TaxUnitsManage));
}

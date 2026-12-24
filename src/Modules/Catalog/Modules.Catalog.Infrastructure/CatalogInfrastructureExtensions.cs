using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Catalog.Application;
using Modules.Catalog.Infrastructure.Excel;
using Modules.Catalog.Infrastructure.Persistence;

namespace Modules.Catalog.Infrastructure;

public static class CatalogInfrastructureExtensions
{
    public static IServiceCollection AddCatalogInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("QepDatabase")
            ?? throw new InvalidOperationException(
                "Connection string 'QepDatabase' is required.");

        services.AddDbContext<CatalogDbContext>(options =>
            options.UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable(
                    "__ef_migrations_history",
                    "catalog")));

        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<ICurrenciesInUse, CurrenciesInUse>();
        services.AddScoped<ITaxRateRepository, TaxRateRepository>();
        services.AddScoped<ITaxUnitValueRepository, TaxUnitValueRepository>();
        services.AddScoped<IProductCategoryRepository, ProductCategoryRepository>();
        services.AddScoped<IOptionDefinitionRepository, OptionDefinitionRepository>();
        services.AddScoped<IPriceListRepository, PriceListRepository>();
        // Spec 2026-12-18: la lista base que el sistema crea al prender Mayorista.
        services.AddScoped<IBasePriceListProvisioning, BasePriceListProvisioning>();
        services.AddScoped<IBasePriceListSeedStore, BasePriceListSeedStore>();
        services.AddScoped<IOptionLibraryProvisioner, OptionLibraryProvisioner>();
        services.AddScoped<IProductExportWorkbookBuilder, ClosedXmlProductExportBuilder>();
        // Tarjeta 549: la importación de productos desde Excel.
        services.AddScoped<IExcelProductImporter, ClosedXmlProductImporter>();
        services.AddScoped<IProductImportTemplateBuilder, ClosedXmlProductImportTemplateBuilder>();
        services.AddScoped<IProductExportEventPublisher, ProductExportEventPublisher>();
        services.AddScoped<IProductImageReleasePublisher, ProductImageReleasePublisher>();
        services.AddScoped<ICatalogUnitOfWork, CatalogUnitOfWork>();

        // Spec 2026-12-09: eliminar una empresa.
        services.AddScoped<ITenantDataPurger, CatalogTenantDataPurger>();
        services.AddScoped<ICatalogAuditPublisher, CatalogAuditPublisher>();
        // Sonda que Identity consulta antes de borrar un usuario huérfano (OrphanUserCleanupWorker).
        services.AddScoped<IUserReferenceProbe, ProductPriceChangeUserReferenceProbe>();
        // Storage la consulta antes de purgar una foto liberada. También la ven
        // StagingCleanupProcessor, PaymentProofDetachProcessor y PaymentProofGuard, y para ellos
        // sólo puede retener, nunca borrar (spec, «Restricciones»).
        services.AddScoped<IFileReferenceProbe, ProductGalleryFileReferenceProbe>();

        return services;
    }
}

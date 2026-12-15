using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Invoicing.Application;
using Modules.Invoicing.Infrastructure.Persistence;

namespace Modules.Invoicing.Infrastructure;

public static class InvoicingInfrastructureExtensions
{
    public static IServiceCollection AddInvoicingInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("QepDatabase")
            ?? throw new InvalidOperationException(
                "Connection string 'QepDatabase' is required.");

        services.AddDbContext<InvoicingDbContext>(options =>
            options.UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable(
                    "__ef_migrations_history",
                    InvoicingDbContext.Schema)));

        services.AddScoped<ICompanyInvoicingProviderRepository, CompanyInvoicingProviderRepository>();
        services.AddScoped<IInvoiceRepository, InvoiceRepository>();
        services.AddScoped<IInvoiceBatchRepository, InvoiceBatchRepository>();
        services.AddScoped<IInvoicingUnitOfWork, InvoicingUnitOfWork>();
        services.AddScoped<IInvoicingAuditPublisher, InvoicingAuditPublisher>();

        // Lo de la empresa que se elimina (borrado de tenant).
        services.AddScoped<ITenantDataPurger, InvoicingTenantDataPurger>();

        return services;
    }
}

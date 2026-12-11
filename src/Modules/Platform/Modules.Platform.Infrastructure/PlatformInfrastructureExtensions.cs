using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modules.Platform.Application;
using Modules.Platform.Infrastructure.Persistence;
using Modules.Platform.Infrastructure.Retention;

namespace Modules.Platform.Infrastructure;

public static class PlatformInfrastructureExtensions
{
    public static IServiceCollection AddPlatformInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("QepDatabase")
            ?? throw new InvalidOperationException(
                "Connection string 'QepDatabase' is required.");

        services.AddDbContext<PlatformDbContext>(options =>
            options.UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable(
                    "__ef_migrations_history",
                    "platform")));

        services.AddScoped<IRequestFailureRepository, RequestFailureRepository>();
        // Escribe fuera de la transaccion del request, con un DbContext propio que arma con los
        // DbContextOptions que registro AddDbContext. Ver IRequestFailureLog.
        services.AddScoped<IRequestFailureLog, RequestFailureLog>();
        services.AddScoped<ITenantDataPurger, PlatformTenantDataPurger>();
        // Purga diaria de los fallos con más de 15 días, de todos los tenants (tarjeta fuV7Sk3V).
        services.AddHostedService<RequestFailurePurgeWorker>();

        return services;
    }
}

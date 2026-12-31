using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Infrastructure.Persistence;
using Modules.Pos.Infrastructure.Persistence.Restaurant;
using Modules.Pos.Infrastructure.Realtime;

namespace Modules.Pos.Infrastructure;

public static class PosInfrastructureExtensions
{
    public static IServiceCollection AddPosInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Mismo guard que los demás módulos: sin la cadena el host no arranca, en vez de fallar
        // en el primer request con un error de Npgsql que no explica nada.
        var connectionString = configuration.GetConnectionString("QepDatabase")
            ?? throw new InvalidOperationException(
                "Connection string 'QepDatabase' is required.");

        services.AddDbContext<PosDbContext>(options =>
            options.UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", "pos")));

        services.AddScoped<ICashSessionRepository, CashSessionRepository>();
        services.AddScoped<IPosSaleRepository, PosSaleRepository>();
        services.AddScoped<IPosSaleNumberGenerator, PosSaleNumberGenerator>();
        services.AddScoped<IPosUnitOfWork, PosUnitOfWork>();
        services.AddScoped<IPosSaleIdLock, PosSaleIdLock>();
        services.AddScoped<IPosAuditPublisher, PosAuditPublisher>();
        services.AddScoped<IPosSaleEventPublisher, PosSaleEventPublisher>();
        services.AddScoped<IFloorRepository, FloorRepository>();
        services.AddScoped<ITableCheckRepository, TableCheckRepository>();
        services.AddScoped<IRestaurantSettingsRepository, RestaurantSettingsRepository>();
        services.AddScoped<IKitchenBoardReader, KitchenBoardReader>();
        services.AddScoped<ICheckItemEventPublisher, CheckItemEventPublisher>();
        services.AddScoped<IReadyItemsReader, ReadyItemsReader>();
        services.AddScoped<IRestaurantRealtime, RestaurantRealtimeNotifier>();
        // Spec 980: el tope del borrador con IA y su registro. Application recibe el objeto, no IOptions.
        services.AddScoped<IRoundDraftRequestRepository, RoundDraftRequestRepository>();
        services.AddOptions<PosRoundDraftOptions>()
            .Bind(configuration.GetSection(PosRoundDraftOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<PosRoundDraftOptions>, PosRoundDraftOptionsValidator>();
        services.AddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IOptions<PosRoundDraftOptions>>().Value;
            return new RoundDraftLimits(options.RequestsPerHour, options.RequestsPerDay, options.MaxMenuProducts);
        });
        services.AddScoped<IUserReferenceProbe, PosUserReferenceProbe>();
        // Spec 2026-12-09: eliminar una empresa.
        services.AddScoped<ITenantDataPurger, PosTenantDataPurger>();

        return services;
    }
}

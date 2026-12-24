using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Audit.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Infrastructure.Messaging;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Modules.Tenancy.Infrastructure;

public static class TenancyInfrastructureExtensions
{
    public static IServiceCollection AddTenancyInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("QepDatabase")
            ?? throw new InvalidOperationException(
                "Connection string 'QepDatabase' is required.");

        services.AddDbContext<TenancyDbContext>(options =>
            options.UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable(
                    "__ef_migrations_history",
                    "platform")));
        services.AddScoped<ITenantRepository, TenantRepository>();
        services.AddScoped<ITenantModules, TenantModules>();
        services.AddScoped<ITenantModuleMenuVisibility, TenantModuleMenuVisibility>();
        services.AddScoped<ITenantModuleRepository, TenantModuleRepository>();
        services.AddScoped<ITenantProviders, TenantProviders>();
        services.AddScoped<ITenantProviderRepository, TenantProviderRepository>();
        services.AddScoped<ITenantChangeRepository, TenantChangeRepository>();
        services.AddScoped<IOperatorTenantReader, OperatorTenantReader>();
        // Spec 2026-12-08: la eliminación de una empresa.
        services.AddScoped<ITenantDeletionRepository, TenantDeletionRepository>();
        services.AddScoped<ITenantDeletionQueue, TenantDeletionQueue>();
        services.AddScoped<TenantDeletionProcessor>();
        services.AddScoped<TenantDeletionCompletion>();
        services.AddHostedService<TenantDeletionWorker>();
        // Spec 2026-12-09 §2.5: la guarda de los webhooks y de las colas, sin caché.
        services.AddScoped<ITenantDeletionState, TenantDeletionStateReader>();
        // Tarjeta 594: las dos guardas de los workers periódicos (eliminación pedida y módulo prendido) en un solo puerto.
        services.AddScoped<ITenantWorkGuard, TenantWorkGuard>();
        services.AddScoped<ITenantDirectory, TenantDirectory>();
        // Spec 2026-09-17: el día de negocio es el del tenant. Scoped para memorizar el huso por
        // request (TenantClock).
        services.AddScoped<ITenantClock, TenantClock>();
        services.AddScoped<ITenantDefaultCurrency, TenantDefaultCurrency>();
        // Spec 2026-10-27: la regla de redondeo por moneda. El lector es el puerto que usan los módulos
        // de negocio; el repositorio, el que usa el PUT (con tracking).
        services.AddScoped<ITenantPriceRoundingRepository, TenantPriceRoundingRepository>();
        services.AddScoped<ITenantPriceRounding, TenantPriceRoundingReader>();
        services.AddScoped<IMembershipRepository, MembershipRepository>();
        services.AddScoped<IMembershipActivation, MembershipActivationService>();
        services.AddScoped<IInvitationService, InvitationService>();
        services.AddScoped<ITenantSlugAvailability, TenantSlugAvailability>();
        services.AddScoped<ITenantSlugDirectory, TenantSlugDirectory>();
        services.AddScoped<PublicTenantResolver>();
        services.AddScoped<ITenantRegistration, TenantRegistrationService>();
        // Spec 2026-12-02: crear un workspace desde una sesión activa.
        services.AddScoped<ITenantWorkspaceCreation, TenantWorkspaceCreation>();
        services.AddScoped<INewTenantProvisioningLog, NewTenantProvisioningLog>();
        // Spec 2026-11-17 (mayorista): prender módulos al vincular un tenant y listar los que el usuario administra.
        services.AddScoped<ITenantModuleGrants, TenantModuleGrantService>();
        services.AddScoped<ITenantOwnership, TenantOwnershipQuery>();
        // Spec 2026-11-19 (onboarding por link): el slug del tenant del distribuidor lo genera el servidor.
        services.AddScoped<ITenantSlugSuggestions, TenantSlugSuggestions>();
        // Spec 2026-10-07: ValidateOnStart, como Notifications, para que un valor que no es
        // booleano tumbe el arranque en vez del primer signup.
        services.AddOptions<EntitlementsOptions>()
            .Bind(configuration.GetSection(EntitlementsOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<ITenantModuleDefaults, TenantModuleDefaults>();
        // Spec 2026-10-08 §1: opcional, pero nunca Guid.Empty. ValidateOnStart, como Entitlements,
        // para que un valor que no es Guid tumbe el arranque y no el primer request.
        services.AddOptions<OperatorTenantOptions>()
            .Bind(configuration.GetSection(OperatorTenantOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<OperatorTenantOptions>, OperatorTenantOptionsValidator>();
        services.AddSingleton<IOperatorTenant, OperatorTenant>();
        services.AddHostedService<OperatorTenantStartupWarning>();
        services.AddScoped<IMembershipDirectory, MembershipDirectory>();
        services.AddScoped<IMembershipRoleUsage, MembershipRoleUsage>();
        services.AddScoped<IActiveTenantsQuery, ActiveTenantsQuery>();
        services.AddScoped<ITenancyUnitOfWork, TenancyUnitOfWork>();
        services.AddScoped<IAuditRecorder, TenancyAuditRecorder>();
        services.AddScoped<IOutboxWriter, OutboxWriter>();
        // Sonda que Identity consulta antes de borrar un usuario huérfano (OrphanUserCleanupWorker).
        services.AddScoped<IUserReferenceProbe, MembershipUserReferenceProbe>();
        // Y lo que ese worker le pide borrar cuando la sonda no lo retiene (spec 2026-10-02).
        services.AddScoped<IUserReferencePurger, MembershipUserReferencePurger>();

        services.AddScoped<IIntegrationEventHandler, TenantSettingsChangeLogProjection>();
        services.AddScoped<IIntegrationEventDispatcher, IntegrationEventDispatcher>();
        services.AddScoped<IOutboxProcessor, OutboxProcessor>();
        services.AddHostedService<OutboxPublisherWorker>();
        return services;
    }
}

using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Pipeline.Application;
using Modules.Pipeline.Infrastructure.Messaging;
using Modules.Pipeline.Infrastructure.Persistence;

namespace Modules.Pipeline.Infrastructure;

public static class PipelineInfrastructureExtensions
{
    public static IServiceCollection AddPipelineInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("QepDatabase")
            ?? throw new InvalidOperationException("Connection string 'QepDatabase' is required.");

        services.AddDbContext<PipelineDbContext>(options =>
            options.UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", PipelineDbContext.Schema)));

        // Spec 2026-12-09: eliminar una empresa.
        services.AddScoped<ITenantDataPurger, PipelineTenantDataPurger>();

        // Spec 2026-10-13 D4: el embudo y sus semillas en el primer acceso.
        services.AddScoped<IPipelineProvisioner, PipelineProvisioner>();
        services.AddScoped<IDealRepository, DealRepository>();
        services.AddScoped<IDealQuotationRepository, DealQuotationRepository>();
        services.AddScoped<IDealOrderRepository, DealOrderRepository>();
        services.AddScoped<IPipelineReasonRepository, PipelineReasonRepository>();
        services.AddScoped<ITriageDecisionRepository, TriageDecisionRepository>();
        // D33 y P9: las consultas del tablero (agregados y tarjetas) se resuelven en la base.
        services.AddScoped<IPipelineBoardQueries, PipelineBoardQueries>();
        // P4 del plan: la unidad de trabajo guarda el historial pendiente de cada negocio.
        services.AddScoped<IPipelineUnitOfWork, PipelineUnitOfWork>();
        // §6.3: auditoría atómica propia (nunca el IAuditRecorder de Tenancy).
        services.AddScoped<IPipelineAuditRecorder, PipelineAuditRecorder>();
        // La membresía de quien llama, una vez por request; el detalle del negocio, los pasos comunes de sus escrituras y el único
        // camino para crear uno (API y triage).
        services.AddScoped<PipelineCaller>();
        services.AddScoped<DealDetailBuilder>();
        services.AddScoped<DealCommandSteps>();
        services.AddScoped<DealCreator>();
        // Spec 2026-10-13 §4.4: las reglas de los eventos de Quotations; lo usa el worker (Task 11) en su scope por mensaje.
        services.AddScoped<QuotationEventApplier>();
        // Tarjeta 719: el candado por pedido y la marca de «ya eliminado» que lee del outbox.
        services.AddScoped<IOrderDeletionGate, OrderDeletionGate>();
        // Chatbot CRM action spec (2026-11-19): the chatbot moves the conversation's deal as the system.
        services.AddScoped<IChatbotDealMover, ChatbotDealMover>();
        // ...and its editor lists the open stages without provisioning the pipeline.
        services.AddScoped<IPipelineStageLookup, PipelineStageLookup>();
        // Spec 2026-10-13 D6: el consumidor de los eventos de Quotations, con reclamo e inbox propio.
        services.AddSingleton<QuotationEventsProcessor>();
        services.AddHostedService<QuotationEventsWorker>();
        return services;
    }
}

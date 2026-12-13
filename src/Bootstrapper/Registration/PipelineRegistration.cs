using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Pipeline.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Pipeline en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class PipelineRegistration
{
    /// <summary>Casos de uso y validadores de Pipeline, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddPipelineModule(this IServiceCollection services)
    {
        // Pipeline (spec 2026-10-13 §6): ajustes. Cada handler a mano: sin registro, 500 (CompositionRootTests).
        services.AddValidatorsFromAssemblyContaining<ReplacePipelineStagesValidator>();
        services.AddScoped<IQueryHandler<GetPipelineStagesQuery, PipelineStagesDto>, GetPipelineStagesHandler>();
        services.AddScoped<ICommandHandler<ReplacePipelineStagesCommand, PipelineStagesDto>, ReplacePipelineStagesHandler>();
        services.AddScoped<IQueryHandler<GetPipelineReasonsQuery, ReasonListDto>, GetPipelineReasonsHandler>();
        services.AddScoped<ICommandHandler<ReplacePipelineReasonsCommand, ReasonListDto>, ReplacePipelineReasonsHandler>();
        // Pipeline (spec 2026-10-13 §6): negocios.
        services.AddScoped<IQueryHandler<GetDealQuery, DealDetailDto>, GetDealHandler>();
        services.AddScoped<ICommandHandler<CreateDealCommand, DealDetailDto>, CreateDealHandler>();
        services.AddScoped<ICommandHandler<UpdateDealCommand, DealDetailDto>, UpdateDealHandler>();
        services.AddScoped<ICommandHandler<MoveDealCommand, DealDetailDto>, MoveDealHandler>();
        services.AddScoped<ICommandHandler<WinDealCommand, DealDetailDto>, WinDealHandler>();
        services.AddScoped<ICommandHandler<LoseDealCommand, DealDetailDto>, LoseDealHandler>();
        services.AddScoped<ICommandHandler<ReopenDealCommand, DealDetailDto>, ReopenDealHandler>();
        services.AddScoped<ICommandHandler<LinkDealQuotationCommand, DealDetailDto>, LinkDealQuotationHandler>();
        services.AddScoped<ICommandHandler<LinkDealOrderCommand, DealDetailDto>, LinkDealOrderHandler>();
        services.AddScoped<ICommandHandler<SetPrimaryQuotationCommand, DealDetailDto>, SetPrimaryQuotationHandler>();
        // Pipeline (D21 del spec del frontend): los posibles dueños de un negocio, para el selector del formulario.
        services.AddScoped<IQueryHandler<GetDealOwnersQuery, IReadOnlyList<DealOwnerDto>>, GetDealOwnersHandler>();
        // Pipeline (spec 2026-10-13 §6): el tablero.
        services.AddScoped<IQueryHandler<GetBoardQuery, PipelineBoardDto>, GetBoardHandler>();
        // Pipeline (spec 2026-10-13 §5.1): la decisión de triage.
        services.AddScoped<ICommandHandler<DecideTriageCommand, TriageResultDto>, DecideTriageHandler>();
        // Pipeline (spec 2026-10-13 D36): el resumen de negocios de la ficha del cliente.
        services.AddScoped<IQueryHandler<GetCustomerDealsSummaryQuery, CustomerDealsSummaryDto>, GetCustomerDealsSummaryHandler>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Pipeline: conectan el módulo con otros módulos o con el host, que Pipeline no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddPipelineModuleAdapters(this IServiceCollection services)
    {
        // Pipeline (spec 2026-10-13 D9): conversaciones por el DbContext de Messaging, clientes por Customers y nombres de
        // miembros con el mismo adaptador que Messaging (una sola copia de «DisplayName ?? correo»). El único punto donde Pipeline
        // toca esos módulos.
        services.AddScoped<IPipelineConversationDirectory, PipelineConversationDirectory>();
        services.AddScoped<IPipelineCustomerDirectory, PipelineCustomerDirectory>();
        services.AddScoped<IPipelineMemberNames, MessagingMemberNames>();
        // Quién puede ser dueño de un negocio: sólo membresías Active (los nombres de arriba son sólo para mostrar).
        services.AddScoped<IPipelineActiveMembers, PipelineActiveMembers>();
        return services;
    }

    /// <summary>Los permisos de Pipeline, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddPipelineModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-10-13 D23 y P1 del plan: categoría "Pipeline" y núcleo (RequiredModules vacío), para que el enmascarado por
        // módulos no las toque y el 403 con la capacidad apagada salga con su código.
        services.AddSingleton(new PermissionDefinition(
            PipelinePermissions.DealRead,
            "Ver el embudo de ventas",
            "Permite ver el tablero, los negocios del tenant, el triage de conversaciones y los ajustes del embudo.",
            "Pipeline",
            "low",
            RequiredModules: [])
        {
            Shape = new("pipeline.deal", "Negocios", "read"),
            OfferedWith = [ModuleKeys.Pipeline],
        });
        services.AddSingleton(new PermissionDefinition(
            PipelinePermissions.DealManage,
            "Gestionar negocios",
            "Permite crear, editar, mover, ganar, perder y reabrir negocios, enlazar cotizaciones y decidir el triage.",
            "Pipeline",
            "medium",
            RequiredModules: [])
        {
            Shape = new("pipeline.deal", "Negocios", "manage"),
            OfferedWith = [ModuleKeys.Pipeline],
        });
        services.AddSingleton(new PermissionDefinition(
            PipelinePermissions.SettingsManage,
            "Configurar el embudo",
            "Permite cambiar las etapas del embudo y los motivos de pérdida y de descarte.",
            "Pipeline",
            "medium",
            RequiredModules: [])
        {
            Shape = new("pipeline.settings", "Configuración del embudo", "manage"),
            OfferedWith = [ModuleKeys.Pipeline],
        });
        return services;
    }

    /// <summary>Las políticas de Pipeline: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddPipelineModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddPipelineModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec 2026-10-13: sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403 (CLAUDE.md).
            .AddPolicy(
                PipelinePermissions.DealRead,
                policy => AddPermissionRequirement(policy, PipelinePermissions.DealRead))
            .AddPolicy(
                PipelinePermissions.DealManage,
                policy => AddPermissionRequirement(policy, PipelinePermissions.DealManage))
            .AddPolicy(
                PipelinePermissions.SettingsManage,
                policy => AddPermissionRequirement(policy, PipelinePermissions.SettingsManage));
}

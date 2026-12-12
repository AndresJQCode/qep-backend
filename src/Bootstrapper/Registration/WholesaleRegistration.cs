using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Wholesale.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Wholesale en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class WholesaleRegistration
{
    /// <summary>Casos de uso y validadores de Wholesale, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddWholesaleModule(this IServiceCollection services)
    {
        services.AddScoped<Modules.Wholesale.Application.IWholesalePriceLists, WholesalePriceLists>();

        // Wholesale, spec 2026-11-17. A mano: un handler olvidado responde 500.
        // Spec 2026-11-22: las listas pasaron a Catalog; queda la vista previa del distribuidor.
        services.AddScoped<
            ICommandHandler<Modules.Wholesale.Application.PreviewPriceListCommand, Modules.Wholesale.Application.PriceListPreviewDto>,
            Modules.Wholesale.Application.PreviewPriceListHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wholesale.Application.ListWholesaleCategoriesQuery, Modules.Wholesale.Application.WholesaleCategoriesResponse>,
            Modules.Wholesale.Application.ListWholesaleCategoriesHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wholesale.Application.ListWholesaleProductsQuery, Modules.Wholesale.Application.WholesaleProductsResponse>,
            Modules.Wholesale.Application.ListWholesaleProductsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wholesale.Application.ListDistributorsQuery, Modules.Wholesale.Application.DistributorsResponse>,
            Modules.Wholesale.Application.ListDistributorsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wholesale.Application.GetDistributorQuery, Modules.Wholesale.Application.DistributorDetailDto>,
            Modules.Wholesale.Application.GetDistributorHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wholesale.Application.GetDistributorOptionsQuery, Modules.Wholesale.Application.DistributorOptionsDto>,
            Modules.Wholesale.Application.GetDistributorOptionsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wholesale.Application.InviteDistributorCommand, Modules.Wholesale.Application.DistributorDetailDto>,
            Modules.Wholesale.Application.InviteDistributorHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wholesale.Application.UpdateDistributorCommand, Modules.Wholesale.Application.DistributorDetailDto>,
            Modules.Wholesale.Application.UpdateDistributorHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wholesale.Application.TransitionDistributorCommand, Modules.Wholesale.Application.DistributorDetailDto>,
            Modules.Wholesale.Application.TransitionDistributorHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wholesale.Application.DeleteDistributorCommand, bool>,
            Modules.Wholesale.Application.DeleteDistributorHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wholesale.Application.RotateInvitationLinkCommand, Modules.Wholesale.Application.DistributorDetailDto>,
            Modules.Wholesale.Application.RotateInvitationLinkHandler>();
        services.AddScoped<Modules.Wholesale.Application.DistributorComposer>();
        // La invitación vista desde el link: sin IExecutionContext, el tenant del mayorista sale de la invitación.
        services.AddScoped<Modules.Wholesale.Application.IDistributorInvitationService, Modules.Wholesale.Application.DistributorInvitationService>();
        // Fase 3: la única puerta entre tenants al catálogo del mayorista (relación, visibilidad y precio de lista).
        services.AddScoped<Modules.Wholesale.Application.WholesaleOffers>();
        services.AddValidatorsFromAssemblyContaining<Modules.Wholesale.Application.PreviewPriceListValidator>();
        return services;
    }

    /// <summary>Los permisos de Wholesale, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddWholesaleModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-11-17 (mayorista): con [wholesale], ModuleEntitlementMask quita el permiso al apagar el módulo y el editor de
        // roles no lo ofrece; la API responde un 403 pelado, sin tenancy.module_not_enabled.
        services.AddSingleton(new PermissionDefinition(
            WholesalePermissions.DistributorRead,
            "Ver distribuidores",
            "Permite ver los distribuidores, su lista de precios y su asesor.",
            "Mayorista",
            "low",
            RequiredModules: [ModuleKeys.Wholesale])
        {
            Shape = new("wholesale.distributor", "Distribuidores", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            WholesalePermissions.DistributorManage,
            "Gestionar distribuidores",
            "Permite invitar, editar, bloquear y desbloquear distribuidores.",
            "Mayorista",
            "medium",
            RequiredModules: [ModuleKeys.Wholesale])
        {
            Shape = new("wholesale.distributor", "Distribuidores", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Wholesale: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddWholesaleModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddWholesaleModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec 2026-11-17 (mayorista): sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                WholesalePermissions.DistributorRead,
                policy => AddPermissionRequirement(policy, WholesalePermissions.DistributorRead))
            .AddPolicy(
                WholesalePermissions.DistributorManage,
                policy => AddPermissionRequirement(policy, WholesalePermissions.DistributorManage));
}

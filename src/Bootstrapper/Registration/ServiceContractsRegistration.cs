using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Messaging.Application;
using Modules.Scheduling.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using ServiceContractsPermissions = Modules.ServiceContracts.Application.ServiceContractsPermissions;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo ServiceContracts en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class ServiceContractsRegistration
{
    /// <summary>Casos de uso y validadores de ServiceContracts, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddServiceContractsModule(this IServiceCollection services)
    {
        // ServiceContracts, spec cobros-recurrentes 2026-10-29. A mano y con ruta completa: importar el namespace
        // choca con Messaging (AssigneesDto, entre otros). Un handler olvidado compila y responde 500.
        services.AddScoped<
            IQueryHandler<Modules.ServiceContracts.Application.GetCustomerProfileQuery, Modules.ServiceContracts.Application.ProfileDto>,
            Modules.ServiceContracts.Application.GetCustomerProfileHandler>();
        services.AddScoped<
            ICommandHandler<Modules.ServiceContracts.Application.UpsertCustomerProfileCommand, Modules.ServiceContracts.Application.ProfileDto>,
            Modules.ServiceContracts.Application.UpsertCustomerProfileHandler>();
        services.AddScoped<
            IQueryHandler<Modules.ServiceContracts.Application.ListAssigneesQuery, Modules.ServiceContracts.Application.AssigneesDto>,
            Modules.ServiceContracts.Application.ListAssigneesHandler>();
        services.AddScoped<
            IQueryHandler<Modules.ServiceContracts.Application.ListServicesQuery, Modules.ServiceContracts.Application.ServicePageDto>,
            Modules.ServiceContracts.Application.ListServicesHandler>();
        services.AddScoped<
            IQueryHandler<Modules.ServiceContracts.Application.GetServiceQuery, Modules.ServiceContracts.Application.ServiceDetailDto>,
            Modules.ServiceContracts.Application.GetServiceHandler>();
        services.AddScoped<
            IQueryHandler<Modules.ServiceContracts.Application.PreviewServiceChargesQuery, Modules.ServiceContracts.Application.ChargesPreviewDto>,
            Modules.ServiceContracts.Application.PreviewServiceChargesHandler>();
        services.AddScoped<
            ICommandHandler<Modules.ServiceContracts.Application.CreateServiceCommand, Modules.ServiceContracts.Application.ServiceDetailDto>,
            Modules.ServiceContracts.Application.CreateServiceHandler>();
        services.AddScoped<
            ICommandHandler<Modules.ServiceContracts.Application.UpdateServiceCommand, Modules.ServiceContracts.Application.ServiceDetailDto>,
            Modules.ServiceContracts.Application.UpdateServiceHandler>();
        services.AddScoped<
            ICommandHandler<Modules.ServiceContracts.Application.ChangeServiceStatusCommand, Modules.ServiceContracts.Application.ServiceDetailDto>,
            Modules.ServiceContracts.Application.ChangeServiceStatusHandler>();
        services.AddScoped<
            ICommandHandler<Modules.ServiceContracts.Application.DeleteServiceCommand, bool>,
            Modules.ServiceContracts.Application.DeleteServiceHandler>();
        services.AddScoped<
            ICommandHandler<Modules.ServiceContracts.Application.UpdatePriceReviewCommand, Modules.ServiceContracts.Application.ServiceDetailDto>,
            Modules.ServiceContracts.Application.UpdatePriceReviewHandler>();
        services.AddScoped<
            ICommandHandler<Modules.ServiceContracts.Application.SchedulePriceChangeCommand, Modules.ServiceContracts.Application.ServiceDetailDto>,
            Modules.ServiceContracts.Application.SchedulePriceChangeHandler>();
        services.AddScoped<
            ICommandHandler<Modules.ServiceContracts.Application.CancelPriceScheduleCommand, Modules.ServiceContracts.Application.ServiceDetailDto>,
            Modules.ServiceContracts.Application.CancelPriceScheduleHandler>();
        services.AddScoped<
            ICommandHandler<Modules.ServiceContracts.Application.KeepPriceCommand, Modules.ServiceContracts.Application.ServiceDetailDto>,
            Modules.ServiceContracts.Application.KeepPriceHandler>();
        services.AddScoped<
            IQueryHandler<Modules.ServiceContracts.Application.ListPriceReviewsQuery, Modules.ServiceContracts.Application.PriceReviewPageDto>,
            Modules.ServiceContracts.Application.ListPriceReviewsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.ServiceContracts.Application.ConfirmIpcReviewsCommand, Modules.ServiceContracts.Application.ConfirmIpcResponseDto>,
            Modules.ServiceContracts.Application.ConfirmIpcReviewsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.ServiceContracts.Application.ListIpcRatesQuery, Modules.ServiceContracts.Application.IpcRateListDto>,
            Modules.ServiceContracts.Application.ListIpcRatesHandler>();
        services.AddScoped<
            ICommandHandler<Modules.ServiceContracts.Application.SaveIpcRateCommand, Modules.ServiceContracts.Application.IpcRateDto>,
            Modules.ServiceContracts.Application.SaveIpcRateHandler>();
        services.AddScoped<
            IQueryHandler<Modules.ServiceContracts.Application.ListChargesQuery, Modules.ServiceContracts.Application.ChargePageDto>,
            Modules.ServiceContracts.Application.ListChargesHandler>();
        services.AddScoped<
            IQueryHandler<Modules.ServiceContracts.Application.GetChargeQuery, Modules.ServiceContracts.Application.ChargeDto>,
            Modules.ServiceContracts.Application.GetChargeHandler>();
        services.AddScoped<
            ICommandHandler<Modules.ServiceContracts.Application.PayChargeCommand, Modules.ServiceContracts.Application.ChargeDto>,
            Modules.ServiceContracts.Application.PayChargeHandler>();
        services.AddScoped<
            ICommandHandler<Modules.ServiceContracts.Application.UpdateChargePaymentCommand, Modules.ServiceContracts.Application.ChargeDto>,
            Modules.ServiceContracts.Application.UpdateChargePaymentHandler>();
        // Los armadores de DTO que comparten los handlers de servicios y (Tarea 8) los de cobros.
        services.AddScoped<
            IQueryHandler<Modules.ServiceContracts.Application.GetServiceContractsSettingsQuery, Modules.ServiceContracts.Application.ServiceContractsSettingsDto>,
            Modules.ServiceContracts.Application.GetServiceContractsSettingsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.ServiceContracts.Application.UpdateServiceContractsSettingsCommand, Modules.ServiceContracts.Application.ServiceContractsSettingsDto>,
            Modules.ServiceContracts.Application.UpdateServiceContractsSettingsHandler>();
        services.AddScoped<Modules.ServiceContracts.Application.ChargeDtoComposer>();
        services.AddScoped<Modules.ServiceContracts.Application.ServiceDetailComposer>();
        services.AddScoped<Modules.ServiceContracts.Application.PriceReviewReader>();
        // Importación desde Excel (§3.2b): la vista previa y la importación comparten el analizador.
        services.AddScoped<
            ICommandHandler<Modules.ServiceContracts.Application.PreviewServiceContractsImportCommand, Modules.ServiceContracts.Application.ImportPreviewDto>,
            Modules.ServiceContracts.Application.PreviewServiceContractsImportHandler>();
        services.AddScoped<
            ICommandHandler<Modules.ServiceContracts.Application.ImportServiceContractsCommand, Modules.ServiceContracts.Application.ImportResultDto>,
            Modules.ServiceContracts.Application.ImportServiceContractsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.ServiceContracts.Application.GetServiceContractsImportTemplateQuery, Modules.ServiceContracts.Application.ServiceContractsImportTemplateFile>,
            Modules.ServiceContracts.Application.GetServiceContractsImportTemplateHandler>();
        services.AddScoped<Modules.ServiceContracts.Application.ServiceContractsImportAnalyzer>();
        services.AddValidatorsFromAssemblyContaining<Modules.ServiceContracts.Application.UpsertCustomerProfileValidator>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de ServiceContracts: conectan el módulo con otros módulos o con el host, que ServiceContracts no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddServiceContractsModuleAdapters(this IServiceCollection services)
    {
        // Mismo patrón para `billing` (spec cobros-recurrentes §3.3): guarda clientes y encargados como ids sueltos y el
        // composition root cablea sus puertos contra Customers, Tenancy, Identity y Authorization. Con ruta completa porque
        // importar el namespace choca con Messaging (AssigneesDto, entre otros).
        services.AddScoped<Modules.ServiceContracts.Application.IServiceContractsCustomerLookup, ServiceContractsCustomerLookup>();
        services.AddScoped<Modules.ServiceContracts.Application.IServiceContractsMemberDirectory, ServiceContractsMemberDirectory>();
        services.AddSingleton<Modules.ServiceContracts.Application.IServiceContractsConsentGate, ServiceContractsConsentGate>();
        services.AddSingleton<Modules.ServiceContracts.Application.IServiceContractsPhoneNormalizer, ServiceContractsPhoneNormalizer>();
        services.AddSingleton<Modules.ServiceContracts.Application.IServiceContractsIdentificationTypes, ServiceContractsIdentificationTypes>();
        services.AddScoped<Modules.ServiceContracts.Application.IServiceContractsCustomerProvisioning, ServiceContractsCustomerProvisioning>();
        services.AddScoped<ServiceContractsEmailSender>();
        services.AddScoped<Modules.ServiceContracts.Application.IServiceContractsCustomerEmail>(provider => provider.GetRequiredService<ServiceContractsEmailSender>());
        services.AddScoped<Modules.ServiceContracts.Application.IServiceContractsStaffEmail>(provider => provider.GetRequiredService<ServiceContractsEmailSender>());
        services.AddScoped<Modules.ServiceContracts.Application.IServiceContractsWhatsAppOutbound, ServiceContractsMetaWhatsAppSender>();
        return services;
    }

    /// <summary>Los permisos de ServiceContracts, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddServiceContractsModulePermissions(this IServiceCollection services)
    {
        // Spec cobros-recurrentes (owner, 2026-10-29): nunca se muestran opciones ni permisos que el tenant no tiene. Con
        // [billing], ModuleEntitlementMask quita el permiso al apagar el módulo y el editor de roles no lo ofrece; la API
        // responde un 403 pelado, sin tenancy.module_not_enabled (la revisión de ServiceContractsAuthorization queda de respaldo).
        services.AddSingleton(new PermissionDefinition(
            ServiceContractsPermissions.Read,
            "Ver contratos de servicio",
            "Permite ver los contratos de servicio, los cobros por cobrar y los encargados.",
            "Contratos de servicio",
            "low",
            RequiredModules: [ModuleKeys.ServiceContracts])
        {
            Shape = new("billing.service", "Contratos de servicio", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            ServiceContractsPermissions.Manage,
            "Gestionar contratos de servicio",
            "Permite crear y editar contratos, marcar pagos, definir el perfil de cobro, importar y configurar los avisos.",
            "Contratos de servicio",
            "medium",
            RequiredModules: [ModuleKeys.ServiceContracts])
        {
            Shape = new("billing.service", "Contratos de servicio", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de ServiceContracts: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddServiceContractsModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddServiceContractsModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec cobros-recurrentes: sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                ServiceContractsPermissions.Read,
                policy => AddPermissionRequirement(policy, ServiceContractsPermissions.Read))
            .AddPolicy(
                ServiceContractsPermissions.Manage,
                policy => AddPermissionRequirement(policy, ServiceContractsPermissions.Manage));
}

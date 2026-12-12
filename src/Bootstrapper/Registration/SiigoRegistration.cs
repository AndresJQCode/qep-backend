using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Siigo.Application;
using Modules.Siigo.Application.CallFailures;
using Modules.Siigo.Application.Invoicing;
using Modules.Siigo.Application.Products;
using Modules.Siigo.Application.Settings;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Siigo en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class SiigoRegistration
{
    /// <summary>Casos de uso y validadores de Siigo, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddSiigoModule(this IServiceCollection services)
    {
        // §5.3 y §7 (Tarea 6): la configuración de cada conexión (siigo.settings.manage, política ya registrada abajo) y las listas de
        // Siigo que sus selectores leen en vivo. Los puertos de Siigo hacia Integrations, Companies y Catalog (SiigoPorts.cs) se unen acá:
        // Siigo no referencia ninguno de esos módulos (SiigoLayerTests).
        services.AddScoped<IQueryHandler<GetSiigoSettingsQuery, SiigoSettingsDto>, GetSiigoSettingsHandler>();
        services.AddScoped<ICommandHandler<AssignSiigoCompanyCommand, SiigoSettingsDto>, AssignSiigoCompanyHandler>();
        services.AddScoped<ICommandHandler<UpdateSiigoDocumentCommand, SiigoSettingsDto>, UpdateSiigoDocumentHandler>();
        services.AddScoped<ICommandHandler<UpdateSiigoTaxesCommand, SiigoSettingsDto>, UpdateSiigoTaxesHandler>();
        services.AddScoped<ICommandHandler<UpdateSiigoPaymentsCommand, SiigoSettingsDto>, UpdateSiigoPaymentsHandler>();
        // Spec 2026-11-20: el paso «Vendedores» (vínculo asesor → usuario de Siigo) y su vinculación por correo.
        services.AddScoped<ICommandHandler<UpdateSiigoSellersCommand, SiigoSettingsDto>, UpdateSiigoSellersHandler>();
        services.AddScoped<ICommandHandler<AutoLinkSiigoSellersByEmailCommand, SiigoSellerAutoLinkResultDto>, AutoLinkSiigoSellersByEmailHandler>();
        services.AddScoped<IQueryHandler<ListSiigoOptionsQuery, IReadOnlyList<SiigoOptionDto>>, ListSiigoOptionsHandler>();
        // Paso 6 (Tarea 7): los vínculos de las variantes con los productos de Siigo.
        services.AddScoped<IQueryHandler<ListSiigoVariantLinksQuery, SiigoVariantLinksPageDto>, ListSiigoVariantLinksHandler>();
        services.AddScoped<IQueryHandler<SearchSiigoProductsQuery, SiigoProductCandidatesPageDto>, SearchSiigoProductsHandler>();
        services.AddScoped<ICommandHandler<LinkSiigoVariantCommand, SiigoVariantLinkDto>, LinkSiigoVariantHandler>();
        services.AddScoped<ICommandHandler<UnlinkSiigoVariantCommand, SiigoCoverageDto>, UnlinkSiigoVariantHandler>();
        services.AddScoped<ICommandHandler<AutoLinkSiigoVariantsByCodeCommand, SiigoAutoLinkResultDto>, AutoLinkSiigoVariantsByCodeHandler>();
        services.AddValidatorsFromAssemblyContaining<UpdateSiigoDocumentValidator>();
        // Tareas 8 a 10: vista previa, generar, consultar, estampar y resolver la factura de un pedido.
        services.AddScoped<IQueryHandler<PreviewSiigoInvoiceQuery, SiigoInvoicePreviewDto>, PreviewSiigoInvoiceHandler>();
        services.AddScoped<IQueryHandler<SiigoInvoiceAvailabilityQuery, SiigoInvoiceAvailabilityDto>, SiigoInvoiceAvailabilityHandler>();
        services.AddScoped<IQueryHandler<GetSiigoInvoicesQuery, IReadOnlyList<SiigoInvoiceDto>>, GetSiigoInvoicesHandler>();
        // Spec 2026-11-21: las llamadas a Siigo que fallaron. El validador entra con AddValidatorsFromAssemblyContaining del módulo.
        services.AddScoped<IQueryHandler<ListSiigoCallFailuresQuery, SiigoCallFailurePageDto>, ListSiigoCallFailuresHandler>();
        services.AddScoped<IQueryHandler<GetSiigoCallFailureQuery, SiigoCallFailureDetailDto>, GetSiigoCallFailureHandler>();
        services.AddScoped<IQueryHandler<GetSiigoInvoicePdfQuery, SiigoInvoicePdfDto>, GetSiigoInvoicePdfHandler>();
        services.AddScoped<ICommandHandler<IssueSiigoInvoiceCommand, IReadOnlyList<SiigoInvoiceDto>>, IssueSiigoInvoiceHandler>();
        services.AddScoped<ICommandHandler<StampSiigoInvoiceCommand, SiigoInvoiceDto>, StampSiigoInvoiceHandler>();
        services.AddScoped<ICommandHandler<ResolveSiigoInvoiceCommand, SiigoInvoiceDto>, ResolveSiigoInvoiceHandler>();
        services.AddScoped<ICommandHandler<ConfirmSiigoAnnulmentCommand, IReadOnlyList<SiigoInvoiceDto>>, ConfirmSiigoAnnulmentHandler>();
        services.AddScoped<ICommandHandler<SendSiigoInvoiceWhatsAppCommand, SiigoInvoiceWhatsAppSent>, SendSiigoInvoiceWhatsAppHandler>();
        // Spec 2026-11-21: la tanda de facturación. El invocador corre el handler de arriba como quien la pidió.
        services.AddScoped<ICommandHandler<CreateSiigoInvoiceBatchCommand, SiigoInvoiceBatchDto>, CreateSiigoInvoiceBatchHandler>();
        services.AddScoped<IQueryHandler<GetSiigoInvoiceBatchQuery, SiigoInvoiceBatchDto>, GetSiigoInvoiceBatchHandler>();
        services.AddScoped<IQueryHandler<ListSiigoInvoiceBatchesQuery, SiigoInvoiceBatchPageDto>, ListSiigoInvoiceBatchesHandler>();
        return services;
    }

    /// <summary>Los permisos de Siigo, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddSiigoModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-11-18 (integración Siigo) §5.7: con [siigo], ModuleEntitlementMask quita el permiso al apagar el módulo y el
        // editor de roles no lo ofrece; la API responde un 403 pelado, sin tenancy.module_not_enabled.
        services.AddSingleton(new PermissionDefinition(
            SiigoPermissions.SettingsManage,
            "Configurar Siigo",
            "Permite configurar las conexiones de Siigo: empresa, comprobante, impuestos, formas de pago y productos.",
            "Siigo",
            "high",
            RequiredModules: [ModuleKeys.Siigo])
        {
            Shape = new("siigo.settings", "Configuración de Siigo", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            SiigoPermissions.InvoiceIssue,
            "Facturar en Siigo",
            "Permite generar y reintentar la factura electrónica de un pedido en Siigo.",
            "Siigo",
            "high",
            RequiredModules: [ModuleKeys.Siigo])
        {
            Shape = new("siigo.invoice", "Facturas en Siigo", "invoice"),
        });
        // Spec 2026-11-21: con [siigo], ModuleEntitlementMask la quita al apagar el módulo y el editor de roles no la ofrece.
        services.AddSingleton(new PermissionDefinition(
            SiigoPermissions.CallsRead,
            "Ver las fallas de Siigo",
            "Permite ver las llamadas a Siigo que fallaron, con la petición y la respuesta: incluyen datos del cliente.",
            "Siigo",
            "high",
            RequiredModules: [ModuleKeys.Siigo])
        {
            Shape = new("siigo.calls", "Fallas de las llamadas a Siigo", "read"),
        });
        return services;
    }

    /// <summary>Las políticas de Siigo: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddSiigoModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddSiigoModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec 2026-11-18 (integración Siigo): sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                SiigoPermissions.SettingsManage,
                policy => AddPermissionRequirement(policy, SiigoPermissions.SettingsManage))
            .AddPolicy(
                SiigoPermissions.InvoiceIssue,
                policy => AddPermissionRequirement(policy, SiigoPermissions.InvoiceIssue))
            .AddPolicy(
                SiigoPermissions.CallsRead,
                policy => AddPermissionRequirement(policy, SiigoPermissions.CallsRead));
}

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
        services.AddScoped<ICommandHandler<StampSiigoInvoiceCommand, SiigoInvoiceDto>, StampSiigoInvoiceHandler>();
        services.AddScoped<ICommandHandler<ResolveSiigoInvoiceCommand, SiigoInvoiceDto>, ResolveSiigoInvoiceHandler>();
        services.AddScoped<ICommandHandler<ConfirmSiigoAnnulmentCommand, IReadOnlyList<SiigoInvoiceDto>>, ConfirmSiigoAnnulmentHandler>();
        services.AddScoped<ICommandHandler<SendSiigoInvoiceWhatsAppCommand, SiigoInvoiceWhatsAppSent>, SendSiigoInvoiceWhatsAppHandler>();
        // Spec 2026-11-21: la tanda de facturación. Las rutas responden desde Facturación electrónica (ISiigoInvoicing).
        services.AddScoped<ICommandHandler<CreateSiigoInvoiceBatchCommand, SiigoInvoiceBatchDto>, CreateSiigoInvoiceBatchHandler>();
        services.AddScoped<IQueryHandler<GetSiigoInvoiceBatchQuery, SiigoInvoiceBatchDto>, GetSiigoInvoiceBatchHandler>();
        services.AddScoped<IQueryHandler<ListSiigoInvoiceBatchesQuery, SiigoInvoiceBatchPageDto>, ListSiigoInvoiceBatchesHandler>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Siigo: conectan el módulo con otros módulos o con el host, que Siigo no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddSiigoModuleAdapters(this IServiceCollection services)
    {
        services.AddScoped<ISiigoMemberDirectory, SiigoMemberDirectory>();
        services.AddScoped<ISiigoVariantCatalog, SiigoVariantCatalog>();
        services.AddScoped<ISiigoConnectionDirectory, SiigoConnectionDirectory>();
        // Tarjeta 0pQhlDt5: editar la conexión con las credenciales de otra cuenta de Siigo. Siigo compara y borra su configuración;
        // el adaptador de Bootstrapper une las dos bases en una transacción (Integrations no ve Siigo).
        services.AddScoped<ISiigoAccountChange, SiigoAccountChange>();
        services.AddScoped<ISiigoCompanyDirectory, SiigoCompanyDirectory>();
        services.AddScoped<ISiigoTaxRateDirectory, SiigoTaxRateDirectory>();
        // Spec 2026-11-18 §5.5: el pedido para el armador de la factura, con la ciudad en códigos DANE.
        services.AddScoped<ISiigoGeographyLookup, SiigoGeographyLookup>();
        services.AddScoped<ISiigoOrderSource, SiigoOrderSource>();
        // La parte facturada es la misma para un pedido y para un cobro de proyecto (tarjeta 676).
        services.AddScoped<SiigoBilledPartyReader>();
        services.AddScoped<ProjectChargeInvoiceSource>();
        services.AddScoped<ISiigoProjectChargeSource, SiigoProjectChargeSource>();
        // Spec 2026-11-26: anotar en la bandeja del operador la ciudad del exterior sin vincular. Escribe; sólo la vista previa y la
        // emisión lo reciben (la disponibilidad no).
        services.AddScoped<ISiigoForeignCityInbox, SiigoForeignCityInbox>();
        // Spec 2026-12-15 (facturas y tandas): las rutas viejas de facturas y tandas leen y escriben en Facturación electrónica.
        services.AddScoped<ISiigoInvoicing, SiigoInvoicingGateway>();
        // Spec 2026-12-16: las llamadas fallidas del cliente de Siigo se guardan en Facturación electrónica.
        services.AddScoped<ISiigoCallFailureLog, SiigoInvoicingCallFailureLog>();
        // Spec 2026-12-15: Siigo como proveedor de Facturación electrónica (SiigoInvoicingProvider): lo que cuenta y el espejo de la
        // empresa en siigo.settings.company_id.
        services.AddScoped<SiigoInvoicingFacts>();
        services.AddScoped<SiigoInvoicingOperations>();
        services.AddScoped<SiigoCompanyMirror>();
        // La ruta vieja PUT …/company y la emisión leen y escriben la asignación de Invoicing por este puerto.
        services.AddScoped<ISiigoCompanyAssignments, SiigoCompanyAssignments>();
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
            // Spec 2026-12-15 (facturación electrónica), hasta la rebanada 7: el nombre de cada política no cambia (SiigoEndpoints no se
            // toca), pero acepta el permiso de Siigo o su equivalente de Invoicing. CompositionRootTests lo amarra.
            .AddPolicy(
                SiigoPermissions.SettingsManage,
                policy => AddAnyPermissionRequirement(policy, SiigoPermissions.SettingsManage, SiigoPermissions.SettingsManageEquivalent))
            .AddPolicy(
                SiigoPermissions.InvoiceIssue,
                policy => AddAnyPermissionRequirement(policy, SiigoPermissions.InvoiceIssue, SiigoPermissions.InvoiceIssueEquivalent))
            .AddPolicy(
                SiigoPermissions.CallsRead,
                policy => AddAnyPermissionRequirement(policy, SiigoPermissions.CallsRead, SiigoPermissions.CallsReadEquivalent));
}

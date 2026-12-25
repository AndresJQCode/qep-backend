using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Modules.Siigo.Application;
using Modules.Siigo.Application.Invoicing;
using Modules.Siigo.Application.Products;
using Modules.Siigo.Application.Settings;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Siigo en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class SiigoRegistration
{
    /// <summary>Casos de uso y validadores de Siigo, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddSiigoModule(this IServiceCollection services)
    {
        // §5.3 y §7 (Tarea 6): la configuración de cada conexión (invoicing.settings.manage, cuya política registra Invoicing) y las listas de
        // Siigo que sus selectores leen en vivo. Los puertos de Siigo hacia Integrations, Companies y Catalog (SiigoPorts.cs) se unen acá:
        // Siigo no referencia ninguno de esos módulos (SiigoLayerTests).
        services.AddScoped<IQueryHandler<GetSiigoSettingsQuery, SiigoSettingsDto>, GetSiigoSettingsHandler>();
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
        services.AddScoped<SiigoProjectChargeInput>();
        // Spec 2026-11-26: anotar en la bandeja del operador la ciudad del exterior sin vincular. Escribe; sólo la vista previa y la
        // emisión lo reciben (la disponibilidad no).
        services.AddScoped<ISiigoForeignCityInbox, SiigoForeignCityInbox>();
        // Spec 2026-12-16: las llamadas fallidas del cliente de Siigo se guardan en Facturación electrónica.
        services.AddScoped<ISiigoCallFailureLog, SiigoInvoicingCallFailureLog>();
        // Spec 2026-12-15: Siigo como proveedor de Facturación electrónica (SiigoInvoicingProvider): lo que cuenta y el espejo de la
        // empresa en siigo.settings.company_id.
        services.AddScoped<SiigoInvoicingFacts>();
        services.AddScoped<SiigoInvoicingOperations>();
        services.AddScoped<SiigoCompanyMirror>();
        return services;
    }
}

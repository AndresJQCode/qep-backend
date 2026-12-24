using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Invoicing.Application;
using Modules.Projects.Application;
using Modules.Siigo.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Invoicing (facturación electrónica, spec 2026-12-15) en el composition root. `AddQepPlatform` llama cada método
/// en el orden que fija su propio comentario. Por ahora sólo los permisos y sus políticas; los casos de uso y los adaptadores llegan con
/// la asignación de proveedor.
/// </summary>
internal static class InvoicingRegistration
{
    /// <summary>Casos de uso y validadores de Invoicing, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su
    /// endpoint y responde 500, no 404. <c>AssignmentWriter</c> e <c>InvoicingAssignments</c> son los servicios que comparten el <c>PUT</c> y
    /// la ruta vieja de Siigo.</summary>
    internal static IServiceCollection AddInvoicingModule(this IServiceCollection services)
    {
        services.AddScoped<IQueryHandler<ListInvoicingCompaniesQuery, InvoicingCompaniesDto>, ListInvoicingCompaniesHandler>();
        services.AddScoped<IQueryHandler<GetInvoicingOptionsQuery, InvoicingOptionsDto>, GetInvoicingOptionsHandler>();
        services.AddScoped<ICommandHandler<AssignInvoicingProviderCommand, InvoicingCompanyDto>, AssignInvoicingProviderHandler>();
        services.AddValidatorsFromAssemblyContaining<AssignInvoicingProviderValidator>();
        services.AddScoped<InvoicingStoredCodes>();
        services.AddScoped<InvoiceDtoReader>();
        services.AddScoped<AssignmentWriter>();
        services.AddScoped<InvoicingAssignments>();

        // Lo que la pantalla del pedido lee antes de facturar.
        services.AddScoped<IQueryHandler<GetInvoiceAvailabilityQuery, InvoiceAvailabilityDto>, GetInvoiceAvailabilityHandler>();

        services.AddScoped<IQueryHandler<PreviewInvoiceQuery, InvoicePreviewDto>, PreviewInvoiceHandler>();

        // Tarjeta 676: la factura de un cobro de proyecto, sólo para consultarla.
        services.AddScoped<ProjectChargeInvoiceReader>();
        services.AddScoped<
            IQueryHandler<GetProjectChargeInvoiceAvailabilityQuery, ProjectChargeInvoiceAvailabilityDto>,
            GetProjectChargeInvoiceAvailabilityHandler>();
        services.AddScoped<
            IQueryHandler<PreviewProjectChargeInvoiceQuery, ProjectChargeInvoicePreviewDto>, PreviewProjectChargeInvoiceHandler>();

        // Las facturas: emitir (lo corre el worker), leer, sellar, resolver, confirmar la anulación, PDF y WhatsApp.
        services.AddScoped<ICommandHandler<IssueInvoiceCommand, IReadOnlyList<InvoiceDto>>, IssueInvoiceHandler>();
        services.AddScoped<IQueryHandler<GetInvoicesQuery, IReadOnlyList<InvoiceDto>>, GetInvoicesHandler>();
        services.AddScoped<ICommandHandler<StampInvoiceCommand, InvoiceDto>, StampInvoiceHandler>();
        services.AddScoped<ICommandHandler<ResolveInvoiceCommand, InvoiceDto>, ResolveInvoiceHandler>();
        services.AddScoped<ICommandHandler<ConfirmInvoiceAnnulmentCommand, IReadOnlyList<InvoiceDto>>, ConfirmInvoiceAnnulmentHandler>();
        services.AddScoped<IQueryHandler<GetInvoicePdfQuery, InvoicePdfDto>, GetInvoicePdfHandler>();
        services.AddScoped<ICommandHandler<SendInvoiceWhatsAppCommand, InvoiceWhatsAppSent>, SendInvoiceWhatsAppHandler>();

        // Las tandas.
        services.AddScoped<ICommandHandler<CreateInvoiceBatchCommand, InvoiceBatchDto>, CreateInvoiceBatchHandler>();
        services.AddScoped<IQueryHandler<GetInvoiceBatchQuery, InvoiceBatchDto>, GetInvoiceBatchHandler>();
        services.AddScoped<IQueryHandler<ListInvoiceBatchesQuery, InvoiceBatchPageDto>, ListInvoiceBatchesHandler>();

        // Las llamadas fallidas.
        services.AddScoped<IQueryHandler<ListInvoicingCallFailuresQuery, InvoicingCallFailurePageDto>, ListInvoicingCallFailuresHandler>();
        services.AddScoped<IQueryHandler<GetInvoicingCallFailureQuery, InvoicingCallFailureDetailDto>, GetInvoicingCallFailureHandler>();

        // La factura de un cobro de proyecto.
        services.AddScoped<ProjectChargeInvoiceView>();
        services.AddScoped<ICommandHandler<IssueProjectChargeInvoiceCommand, InvoiceDto>, IssueProjectChargeInvoiceHandler>();
        services.AddScoped<IValidator<ResolveProjectChargeInvoiceCommand>, ResolveProjectChargeInvoiceValidator>();
        services.AddScoped<ICommandHandler<StampProjectChargeInvoiceCommand, InvoiceDto>, StampProjectChargeInvoiceHandler>();
        services.AddScoped<ICommandHandler<ResolveProjectChargeInvoiceCommand, InvoiceDto>, ResolveProjectChargeInvoiceHandler>();
        services.AddScoped<
            ICommandHandler<ConfirmProjectChargeInvoiceAnnulmentCommand, InvoiceDto>, ConfirmProjectChargeInvoiceAnnulmentHandler>();
        services.AddScoped<IQueryHandler<GetProjectChargeInvoicePdfQuery, InvoicePdfDto>, GetProjectChargeInvoicePdfHandler>();
        services.AddScoped<IQueryHandler<GetProjectChargeInvoiceQuery, ProjectChargeInvoiceStateDto>, GetProjectChargeInvoiceHandler>();

        services.AddScoped<InvoicingAccess>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Invoicing: las empresas (Companies) y cada proveedor de facturación. Invoicing no ve
    /// ninguno de esos módulos (<c>InvoicingLayerTests</c>).</summary>
    internal static IServiceCollection AddInvoicingModuleAdapters(this IServiceCollection services)
    {
        services.AddScoped<IInvoicingCompanyDirectory, InvoicingCompanyDirectory>();
        services.AddScoped<IInvoicingProvider, SiigoInvoicingProvider>();
        services.AddScoped<IInvoicingOrders, InvoicingOrders>();
        services.AddScoped<IInvoicingProjectCharges, InvoicingProjectCharges>();
        services.AddScoped<IInvoicingProjectChargeLabels, InvoicingProjectChargeLabels>();
        services.AddScoped<IInvoiceWhatsApp, InvoicingInvoiceWhatsApp>();
        services.AddScoped<IInvoiceBatchItemInvoker, InvoicingBatchItemInvoker>();

        // Hasta que se retire lo viejo, un rol con sólo el permiso de Siigo y un tenant con sólo el módulo siigo prendido no pierden el acceso
        // a las facturas, las tandas ni las llamadas fallidas, que ahora son de Facturación electrónica. El de emitir lo consultan
        // InvoiceSupport.AuthorizeAsync y el worker de tandas (InvoicingBatchItemInvoker); el de las llamadas, sus dos casos de uso (la ruta
        // vieja llega a ellos por el gateway); el del módulo, la misma autorización. No se registra un alias sin consumidor.
        services.AddSingleton(new InvoicingAccessAlias(InvoicingPermissions.InvoiceIssue, SiigoPermissions.InvoiceIssue));
        services.AddSingleton(new InvoicingAccessAlias(InvoicingPermissions.CallsRead, SiigoPermissions.CallsRead));
        services.AddSingleton(new InvoicingModuleAlias(ModuleKeys.Siigo));
        // Las filas guardadas con un código de Siigo se leen con el neutro.
        foreach (var alias in SiigoLegacyCodes.StoredAliases())
        {
            services.AddSingleton(alias);
        }

        return services;
    }

    /// <summary>Los permisos de Invoicing, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddInvoicingModulePermissions(this IServiceCollection services)
    {
        // Con [invoicing], ModuleEntitlementMask quita el permiso al apagar el módulo y el editor de roles no lo ofrece; la API responde
        // un 403 pelado, sin tenancy.module_not_enabled. Son los equivalentes de los tres de Siigo y comparten su riesgo.
        // La descripción de invoicing.settings.manage nombra la configuración de Siigo a propósito (tarjeta 516): mientras la política
        // siigo.settings.manage acepte este permiso como equivalente (SiigoRegistration, SiigoAuthorization: transitorio hasta la rebanada
        // 7), quien lo tiene configura TODO el grupo de Siigo, no sólo elige proveedor y conexión. Cuando la rebanada 7 retire la
        // equivalencia, la descripción vuelve a decir sólo lo de la asignación (la prueba
        // TheInvoicingSettingsPermissionNamesTheSiigoSettingsWhileThePoliciesAreEquivalent deja de exigirlo).
        services.AddSingleton(new PermissionDefinition(
            InvoicingPermissions.SettingsManage,
            "Configurar la facturación electrónica",
            "Permite elegir con qué proveedor de facturación y con qué conexión factura cada empresa y, mientras Siigo se configure por su "
            + "lado, toda la configuración de Siigo: empresa, documento, impuestos, formas de pago, vendedores y vínculos de productos.",
            "Facturación electrónica",
            "high",
            RequiredModules: [ModuleKeys.Invoicing])
        {
            Shape = new("invoicing.settings", "Configuración de la facturación electrónica", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            InvoicingPermissions.InvoiceIssue,
            "Emitir facturas electrónicas",
            "Permite generar y reintentar la factura electrónica de un pedido con el proveedor de facturación de su empresa.",
            "Facturación electrónica",
            "high",
            RequiredModules: [ModuleKeys.Invoicing])
        {
            Shape = new("invoicing.invoice", "Facturas electrónicas", "invoice"),
        });
        services.AddSingleton(new PermissionDefinition(
            InvoicingPermissions.CallsRead,
            "Ver las fallas del proveedor de facturación",
            "Permite ver las llamadas al proveedor de facturación que fallaron, con la petición y la respuesta: incluyen datos del cliente.",
            "Facturación electrónica",
            "high",
            RequiredModules: [ModuleKeys.Invoicing])
        {
            Shape = new("invoicing.calls", "Fallas de las llamadas al proveedor de facturación", "read"),
        });
        return services;
    }

    /// <summary>Las políticas de Invoicing: una por permiso. La otra mitad de cada permiso de `AddInvoicingModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddInvoicingModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            .AddPolicy(
                InvoicingPermissions.SettingsManage,
                policy => AddPermissionRequirement(policy, InvoicingPermissions.SettingsManage))
            .AddPolicy(
                InvoicingPermissions.InvoiceIssue,
                policy => AddPermissionRequirement(policy, InvoicingPermissions.InvoiceIssue))
            .AddPolicy(
                InvoicingPermissions.CallsRead,
                policy => AddPermissionRequirement(policy, InvoicingPermissions.CallsRead))
            // La factura de un cobro de proyecto pide los dos (tarjeta 676): no es un permiso y no se asigna a roles. Dos requisitos, no uno
            // con los dos valores, que se satisface con cualquiera.
            .AddPolicy(
                InvoicingPolicies.ProjectChargeInvoice,
                policy =>
                {
                    AddPermissionRequirement(policy, InvoicingPermissions.InvoiceIssue);
                    AddPermissionRequirement(policy, ProjectsPermissions.BillingManage);
                });
}

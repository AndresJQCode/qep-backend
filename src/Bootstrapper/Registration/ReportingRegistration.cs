using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Reporting.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Reporting en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class ReportingRegistration
{
    /// <summary>Casos de uso y validadores de Reporting, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddReportingModule(this IServiceCollection services)
    {
        // Reporting. Los diez van aca por la misma razon que el resto: el dispatcher resuelve por
        // registro explicito, y un caso de uso que se olvide compila, mapea su endpoint y falla
        // recien en runtime con 500 al no encontrar handler.
        services.AddScoped<
            IQueryHandler<ListOrdersReportQuery, ReportPage<OrdersReportItemDto>>,
            ListOrdersReportHandler>();
        services.AddScoped<
            IQueryHandler<GetOrdersReportSummaryQuery, OrdersReportSummaryDto>,
            GetOrdersReportSummaryHandler>();
        services.AddScoped<
            IQueryHandler<GetQuotationsReportSummaryQuery, QuotationsReportSummaryDto>,
            GetQuotationsReportSummaryHandler>();
        services.AddScoped<
            IQueryHandler<ListQuotationsReportQuery, ReportPage<QuotationsReportItemDto>>,
            ListQuotationsReportHandler>();
        services.AddScoped<
            IQueryHandler<ListPriceChangeReportQuery, ReportPage<PriceChangeReportItemDto>>,
            ListPriceChangeReportHandler>();
        services.AddScoped<
            IQueryHandler<GetPriceChangeReportSummaryQuery, PriceChangeReportSummaryDto>,
            GetPriceChangeReportSummaryHandler>();
        services.AddScoped<
            IQueryHandler<ListCustomerReportQuery, ReportPage<CustomerReportItemDto>>,
            ListCustomerReportHandler>();
        services.AddScoped<
            IQueryHandler<GetCustomerReportSummaryQuery, CustomerReportSummaryDto>,
            GetCustomerReportSummaryHandler>();
        services.AddScoped<
            IQueryHandler<ListMarginReportQuery, ReportPage<MarginReportProductDto>>,
            ListMarginReportHandler>();
        services.AddScoped<
            IQueryHandler<GetMarginReportSummaryQuery, MarginReportSummaryDto>,
            GetMarginReportSummaryHandler>();
        services.AddValidatorsFromAssemblyContaining<OrdersReportFilterValidator>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Reporting: conectan el módulo con otros módulos o con el host, que Reporting no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddReportingModuleAdapters(this IServiceCollection services)
    {
        // Reporting es el caso extremo del mismo patron (CAT-05): el modulo no tiene tablas
        // propias, asi que **todos** sus origenes de datos cruzan una frontera de modulo. Van
        // despues de AddQuotationsInfrastructure, AddCustomersInfrastructure,
        // AddCatalogInfrastructure, AddIdentityInfrastructure y AddTenancyInfrastructure, porque
        // los adaptadores dependen de los DbContext que esos registran — y despues del
        // ICustomerGeographyLookup de arriba, que el de clientes reusa.
        services.AddScoped<ReportingPeopleLookup>();
        services.AddScoped<ReportingClientLookup>();
        services.AddScoped<IOrdersReportSource, OrdersReportSource>();
        services.AddScoped<IQuotationsReportSource, QuotationsReportSource>();
        services.AddScoped<IPriceChangeReportSource, PriceChangeReportSource>();
        services.AddScoped<ICustomerReportSource, CustomerReportSource>();
        services.AddScoped<IMarginReportSource, MarginReportSource>();
        return services;
    }

    /// <summary>Los permisos de Reporting, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddReportingModulePermissions(this IServiceCollection services)
    {
        services.AddSingleton(new PermissionDefinition(
            ReportingPermissions.OrdersRead,
            "Reporte de pedidos",
            "Permite consultar y exportar el reporte de ventas del tenant: pedidos convertidos, ventas del punto de venta y cobros de proyecto.",
            "Reporting",
            "low",
            RequiredModules: [ModuleKeys.Reporting, ModuleKeys.Orders])
        {
            Shape = new("reporting.order", "Pedidos", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            ReportingPermissions.QuotationRead,
            "Reporte de cotizaciones",
            "Permite consultar y exportar el reporte de cotizaciones del tenant.",
            "Reporting",
            "low",
            RequiredModules: [ModuleKeys.Reporting, ModuleKeys.Quotations])
        {
            Shape = new("reporting.quotation", "Cotizaciones", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            ReportingPermissions.PriceChangeRead,
            "Reporte de cambios de precio",
            "Permite consultar y exportar el historico de cambios de precio del catalogo.",
            "Reporting",
            // Medio y no bajo: el historico completo de precios de un catalogo es el margen del
            // negocio visto de costado, y por eso queda solo en admin.
            "medium",
            RequiredModules: [ModuleKeys.Reporting, ModuleKeys.Catalog])
        {
            Shape = new("reporting.price_change", "Cambios de precio", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            ReportingPermissions.CustomerRead,
            "Reporte de clientes",
            "Permite consultar y exportar el padron de clientes (Clientes CUC) del tenant.",
            "Reporting",
            "low",
            RequiredModules: [ModuleKeys.Reporting, ModuleKeys.Customers])
        {
            Shape = new("reporting.customer", "Clientes", "read"),
        });
        // Medio y no bajo, mismo criterio que PriceChangeRead: es la venta de cada asesor vista
        // por otro. No abre ningún reporte por sí solo; amplía el alcance de los de pedidos y
        // cotizaciones, que sin él muestran sólo lo de quien consulta. Spec 2026-10-07: exige sólo
        // reporting, porque esos reportes ya quedan enmascarados por su fuente.
        services.AddSingleton(new PermissionDefinition(
            ReportingPermissions.AllAdvisorsRead,
            "Ver reportes de todos los asesores",
            "Permite ver en los reportes de pedidos y cotizaciones los datos de todos los asesores, no sólo los propios.",
            "Reporting",
            "medium",
            RequiredModules: [ModuleKeys.Reporting])
        {
            Shape = new("reporting.all_advisors", "Datos de todos los asesores", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            ReportingPermissions.MarginRead,
            "Reporte de margen",
            "Permite consultar ventas netas, costo y margen bruto por producto.",
            "Reporting",
            "medium",
            RequiredModules: [ModuleKeys.Reporting, ModuleKeys.Catalog])
        {
            Shape = new("reporting.margin", "Margen", "read"),
        });
        return services;
    }

    /// <summary>Las políticas de Reporting: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddReportingModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddReportingModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // La otra mitad del permiso, para los cuatro de Reporting. Sin esta politica
            // RequireAuthorization no resuelve y el sintoma es 500, no 403 -- mismo gotcha que
            // TaxRateRead/TaxRateManage, ClassificationRead/ClassificationManage y los de
            // Quotations/Orders.
            .AddPolicy(
                ReportingPermissions.OrdersRead,
                policy => AddPermissionRequirement(policy, ReportingPermissions.OrdersRead))
            .AddPolicy(
                ReportingPermissions.QuotationRead,
                policy => AddPermissionRequirement(policy, ReportingPermissions.QuotationRead))
            .AddPolicy(
                ReportingPermissions.PriceChangeRead,
                policy => AddPermissionRequirement(policy, ReportingPermissions.PriceChangeRead))
            .AddPolicy(
                ReportingPermissions.CustomerRead,
                policy => AddPermissionRequirement(policy, ReportingPermissions.CustomerRead))
            // Hoy ningún endpoint la pide con RequireAuthorization —el permiso lo miran los
            // handlers para acotar el alcance—, pero todo permiso del catálogo tiene su política:
            // el día que un endpoint la use, no aparece un 500 que no se parece a su causa.
            .AddPolicy(
                ReportingPermissions.AllAdvisorsRead,
                policy => AddPermissionRequirement(policy, ReportingPermissions.AllAdvisorsRead))
            .AddPolicy(
                ReportingPermissions.MarginRead,
                policy => AddPermissionRequirement(policy, ReportingPermissions.MarginRead));
}

using Bootstrapper.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Quotations.Application;
using Modules.Tenancy.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Quotations en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class QuotationsRegistration
{
    /// <summary>Los permisos de Quotations, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddQuotationsModulePermissions(this IServiceCollection services)
    {
        services.AddSingleton(new PermissionDefinition(
            QuotationsPermissions.QuotationRead,
            "Leer cotizaciones",
            "Permite consultar el listado y el detalle de las cotizaciones del tenant.",
            "Quotations",
            "low",
            RequiredModules: [ModuleKeys.Quotations])
        {
            Shape = new("quotations.quotation", "Cotizaciones", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            QuotationsPermissions.QuotationManage,
            "Gestionar cotizaciones",
            "Permite crear y editar cotizaciones en borrador, incluidas sus lineas de producto.",
            "Quotations",
            "medium",
            RequiredModules: [ModuleKeys.Quotations])
        {
            Shape = new("quotations.quotation", "Cotizaciones", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            OrdersPermissions.OrderRead,
            "Leer pedidos",
            "Permite consultar el pedido convertido de una cotización.",
            "Quotations",
            "low",
            RequiredModules: [ModuleKeys.Orders])
        {
            Shape = new("quotations.order", "Pedidos", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            OrdersPermissions.OrderManage,
            "Gestionar pedidos",
            "Permite convertir una cotización enviada en pedido, con sus comprobantes de pago.",
            "Quotations",
            "medium",
            RequiredModules: [ModuleKeys.Orders])
        {
            Shape = new("quotations.order", "Pedidos", "manage"),
        });
        // Aparte de OrderManage: quien carga los comprobantes (el asesor) no es quien verifica la plata.
        // Spec 2026-11-10 §7: la constante y el valor siguen; cambia lo que significa y su nombre visible.
        services.AddSingleton(new PermissionDefinition(
            OrdersPermissions.OrderApprove,
            "Marcar pedidos como pagados",
            "Permite marcar un pedido como pagado, deshacerlo y quitar comprobantes de un pedido pagado.",
            "Quotations",
            "medium",
            RequiredModules: [ModuleKeys.Orders])
        {
            Shape = new("quotations.order", "Pedidos", "mark_paid"),
        });
        // High y sólo en admin, mismo criterio que TaxRateManage: revierte un pedido que otra
        // persona ya registró (spec 2026-11-10: abierto, sin preparar ni facturar).
        services.AddSingleton(new PermissionDefinition(
            OrdersPermissions.OrderCancel,
            "Anular pedidos",
            "Permite anular un pedido abierto que no esté preparado ni facturado, con un motivo obligatorio.",
            "Quotations",
            "high",
            RequiredModules: [ModuleKeys.Orders])
        {
            Shape = new("quotations.order", "Pedidos", "void"),
        });
        // Medium, igual que marcar pagado: sólo cambia la marca del pedido, no emite ni anula nada fuera
        // de QEP (spec 2026-10-05). Exigir el pago antes es el ajuste RequireFullPaymentToInvoice (spec 2026-11-10).
        services.AddSingleton(new PermissionDefinition(
            OrdersPermissions.OrderInvoice,
            "Facturar pedidos",
            "Permite marcar un pedido como facturado y revertir esa marca. Si antes debe estar pagado lo decide el ajuste del pedido de cada tenant.",
            "Quotations",
            "medium",
            RequiredModules: [ModuleKeys.Orders])
        {
            Shape = new("quotations.order", "Pedidos", "invoice"),
        });
        return services;
    }

    /// <summary>Las políticas de Quotations: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddQuotationsModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddQuotationsModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Leer los canales de WhatsApp: gestionar cotizaciones o pedidos (spec 2026-11-09 D8: quien manda pedidos pregunta por el
            // canal) o actualizar la configuración (decisión del owner 2026-10-25). RequireClaim con varios valores deja pasar a quien
            // tenga cualquiera.
            .AddPolicy(
                QuotationsPolicies.WhatsAppChannelsRead,
                policy =>
                {
                    policy.RequireAuthenticatedUser();
                    policy.RequireClaim(
                        QepClaimTypes.Permission, QuotationsPermissions.QuotationManage, OrdersPermissions.OrderManage, TenancyPermissions.SettingsUpdate);
                })
            // Leer las opciones de envio: leer cotizaciones o leer pedidos. Un tenant que oculta cotizaciones pierde
            // QuotationRead por el modulo (ModuleEntitlementMask), asi que sin OrderRead aqui su formulario de pedido
            // no podria dibujar la entrega.
            .AddPolicy(
                QuotationsPolicies.ShippingOptionsRead,
                policy =>
                {
                    policy.RequireAuthenticatedUser();
                    policy.RequireClaim(
                        QepClaimTypes.Permission, QuotationsPermissions.QuotationRead, OrdersPermissions.OrderRead);
                })
            // La otra mitad del permiso, para los dos de Quotations. Sin esta politica
            // RequireAuthorization no resuelve y el sintoma es 500, no 403 — mismo gotcha que
            // TaxRateRead/TaxRateManage y ClassificationRead/ClassificationManage.
            .AddPolicy(
                QuotationsPermissions.QuotationRead,
                policy => AddPermissionRequirement(policy, QuotationsPermissions.QuotationRead))
            .AddPolicy(
                QuotationsPermissions.QuotationManage,
                policy => AddPermissionRequirement(policy, QuotationsPermissions.QuotationManage))
            // La otra mitad del permiso, para los de Orders -- mismo gotcha.
            .AddPolicy(
                OrdersPermissions.OrderRead,
                policy => AddPermissionRequirement(policy, OrdersPermissions.OrderRead))
            .AddPolicy(
                OrdersPermissions.OrderManage,
                policy => AddPermissionRequirement(policy, OrdersPermissions.OrderManage))
            .AddPolicy(
                OrdersPermissions.OrderApprove,
                policy => AddPermissionRequirement(policy, OrdersPermissions.OrderApprove))
            .AddPolicy(
                OrdersPermissions.OrderCancel,
                policy => AddPermissionRequirement(policy, OrdersPermissions.OrderCancel))
            .AddPolicy(
                OrdersPermissions.OrderInvoice,
                policy => AddPermissionRequirement(policy, OrdersPermissions.OrderInvoice));
}

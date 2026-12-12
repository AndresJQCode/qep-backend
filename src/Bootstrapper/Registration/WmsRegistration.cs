using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using WmsPermissions = Modules.Wms.Application.WmsPermissions;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Wms en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class WmsRegistration
{
    /// <summary>Los permisos de Wms, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddWmsModulePermissions(this IServiceCollection services)
    {
        // Spec WMS 2026-10-31 §11.5: nunca se muestran permisos que el tenant no tiene. Con [wms], ModuleEntitlementMask quita el
        // permiso al apagar el módulo y el editor de roles no lo ofrece; la API responde un 403 pelado, sin tenancy.module_not_enabled.
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.WarehouseManage,
            "Gestionar bodegas",
            "Permite crear y editar bodegas y sus ubicaciones.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.warehouse", "Bodegas y ubicaciones", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.OwnerManage,
            "Gestionar dueños del inventario",
            "Permite crear y editar los dueños a los que pertenece el inventario.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.owner", "Dueños del inventario", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.ProfileManage,
            "Gestionar perfiles de variante",
            "Permite definir cómo se maneja cada variante en bodega: unidad de medida, seguimiento, conversiones e identificadores.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.profile", "Perfiles de variante", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.DocumentRead,
            "Ver bodegas y documentos de inventario",
            "Permite consultar bodegas, ubicaciones, documentos y tareas del inventario.",
            "Bodegas",
            "low",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.document", "Documentos de inventario", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.StockRead,
            "Ver existencias",
            "Permite consultar las existencias por variante, ubicación y dueño.",
            "Bodegas",
            "low",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.stock", "Existencias", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.StockExport,
            "Exportar existencias",
            "Permite descargar las existencias del inventario a un archivo.",
            "Bodegas",
            "high",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.stock", "Existencias", "export"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.AdjustmentPropose,
            "Proponer ajustes de inventario",
            "Permite proponer un ajuste para corregir las existencias de una ubicación.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.adjustment", "Ajustes de inventario", "propose"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.AdjustmentApprove,
            "Aprobar ajustes de inventario",
            "Permite aprobar los ajustes propuestos, que modifican las existencias.",
            "Bodegas",
            "high",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.adjustment", "Ajustes de inventario", "approve"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.PurchaseOrderManage,
            "Gestionar órdenes de compra",
            "Permite crear y gestionar las órdenes de compra a proveedores.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.purchase_order", "Órdenes de compra", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.TransferManage,
            "Gestionar traslados",
            "Permite crear y gestionar traslados entre bodegas y ubicaciones.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.transfer", "Traslados", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.TransferDispatch,
            "Despachar traslados",
            "Permite despachar un traslado y sacar la mercancía de su ubicación de origen.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.transfer", "Traslados", "dispatch"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.ReceiptPerform,
            "Recibir mercancía",
            "Permite registrar la recepción de mercancía en la bodega.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.receipt", "Recepción de mercancía", "perform"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.ReceiptManage,
            "Gestionar recepciones",
            "Permite abrir, iniciar, confirmar y descartar una recepción de mercancía. Contar es del permiso de recibir mercancía.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.receipt", "Recepción de mercancía", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.PutawayPerform,
            "Ubicar mercancía recibida",
            "Permite llevar la mercancía recibida a su ubicación de almacenamiento.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.putaway", "Ubicación de mercancía", "perform"),
        });
        // T6 §6.5 (V-8): los atributos de `wms.putaway.perform`, riesgo incluido.
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.PickPerform,
            "Recoger pedidos (picking)",
            "Permite tomar del bin y entregar en empaque los pedidos de salida.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.pick", "Picking de pedidos", "perform"),
        });
        // T7 §6.5: copia de `wms.pick.perform`, riesgo incluido.
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.PackPerform,
            "Empacar y alistar pedidos",
            "Permite verificar y empacar en placas los pedidos de salida y llevarlas al carril de despacho.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.pack", "Empaque de pedidos", "perform"),
        });
        // T7 §6.5: despachar, mismo riesgo que empacar.
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.ShipmentDispatch,
            "Despachar pedidos",
            "Permite despachar las placas de un pedido de salida empacado y registrar su salida de la bodega.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.shipment", "Despacho de pedidos", "dispatch"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.DiscrepancyResolve,
            "Resolver discrepancias de recepción",
            "Permite resolver las diferencias entre lo pedido y lo recibido.",
            "Bodegas",
            "high",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.discrepancy", "Discrepancias de recepción", "resolve"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.CountPerform,
            "Contar inventario",
            "Permite registrar los conteos físicos de una ubicación.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.count", "Conteos", "perform"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.CountApprove,
            "Aprobar conteos",
            "Permite aprobar los conteos, que ajustan las existencias a lo contado.",
            "Bodegas",
            "high",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.count", "Conteos", "approve"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.TaskManage,
            "Supervisar tareas de bodega",
            "Permite crear, asignar, priorizar y cancelar las tareas de los operarios de bodega.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.task", "Tareas de bodega", "manage"),
        });
        // Riesgo alto: son datos del rendimiento de personas con nombre (spec 2026-12-02 de productividad del supervisor §8.1).
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.ProductivityRead,
            "Ver la productividad de los operarios",
            "Permite ver las cifras de trabajo de cada operario de bodega: tareas, líneas por hora, tiempo trabajado y pausas.",
            "Bodegas",
            "high",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.productivity", "Productividad de operarios", "read"),
        });
        // Spec 2026-12-07 (perfil operativo, D3 aprobado por el owner): ver y configurar el perfil operativo de la bodega.
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.IntelligenceRead,
            "Ver el perfil operativo de las bodegas",
            "Permite ver cómo está configurada la operación de cada bodega y las cifras que QEP calcula de su historial.",
            "Bodegas",
            "low",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.intelligence", "Inteligencia de bodega", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.IntelligenceManage,
            "Configurar el perfil operativo de las bodegas",
            "Permite guardar y activar versiones del perfil operativo de cada bodega.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.intelligence", "Inteligencia de bodega", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.InventoryEventsManage,
            "Gestionar eventos de inventario detenidos",
            "Permite ver los eventos de inventario que dejaron de aplicarse, reintentarlos o descartarlos (descartar deja su inventario sin aplicar).",
            "Bodegas",
            "high",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.inventory_event", "Eventos de inventario detenidos", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.OutboundManage,
            "Gestionar pedidos de salida",
            "Permite liberar, asignar y cancelar los pedidos de salida de la bodega y decidir por fuente si se liberan y asignan solos.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.outbound", "Pedidos de salida", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Wms: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddWmsModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddWmsModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec WMS 2026-10-31 §11.5: la otra mitad de los dieciséis permisos wms.*; sin ellas el síntoma es 500, no 403.
            .AddPolicy(
                WmsPermissions.WarehouseManage,
                policy => AddPermissionRequirement(policy, WmsPermissions.WarehouseManage))
            .AddPolicy(
                WmsPermissions.OwnerManage,
                policy => AddPermissionRequirement(policy, WmsPermissions.OwnerManage))
            .AddPolicy(
                WmsPermissions.ProfileManage,
                policy => AddPermissionRequirement(policy, WmsPermissions.ProfileManage))
            .AddPolicy(
                WmsPermissions.DocumentRead,
                policy => AddPermissionRequirement(policy, WmsPermissions.DocumentRead))
            .AddPolicy(
                WmsPermissions.StockRead,
                policy => AddPermissionRequirement(policy, WmsPermissions.StockRead))
            .AddPolicy(
                WmsPermissions.StockExport,
                policy => AddPermissionRequirement(policy, WmsPermissions.StockExport))
            .AddPolicy(
                WmsPermissions.AdjustmentPropose,
                policy => AddPermissionRequirement(policy, WmsPermissions.AdjustmentPropose))
            .AddPolicy(
                WmsPermissions.AdjustmentApprove,
                policy => AddPermissionRequirement(policy, WmsPermissions.AdjustmentApprove))
            .AddPolicy(
                WmsPermissions.PurchaseOrderManage,
                policy => AddPermissionRequirement(policy, WmsPermissions.PurchaseOrderManage))
            .AddPolicy(
                WmsPermissions.TransferManage,
                policy => AddPermissionRequirement(policy, WmsPermissions.TransferManage))
            .AddPolicy(
                WmsPermissions.TransferDispatch,
                policy => AddPermissionRequirement(policy, WmsPermissions.TransferDispatch))
            .AddPolicy(
                WmsPermissions.ReceiptPerform,
                policy => AddPermissionRequirement(policy, WmsPermissions.ReceiptPerform))
            .AddPolicy(
                WmsPermissions.ReceiptManage,
                policy => AddPermissionRequirement(policy, WmsPermissions.ReceiptManage))
            .AddPolicy(
                WmsPermissions.PutawayPerform,
                policy => AddPermissionRequirement(policy, WmsPermissions.PutawayPerform))
            .AddPolicy(
                WmsPermissions.PickPerform,
                policy => AddPermissionRequirement(policy, WmsPermissions.PickPerform))
            .AddPolicy(
                WmsPermissions.PackPerform,
                policy => AddPermissionRequirement(policy, WmsPermissions.PackPerform))
            .AddPolicy(
                WmsPermissions.ShipmentDispatch,
                policy => AddPermissionRequirement(policy, WmsPermissions.ShipmentDispatch))
            .AddPolicy(
                WmsPermissions.DiscrepancyResolve,
                policy => AddPermissionRequirement(policy, WmsPermissions.DiscrepancyResolve))
            .AddPolicy(
                WmsPermissions.CountPerform,
                policy => AddPermissionRequirement(policy, WmsPermissions.CountPerform))
            .AddPolicy(
                WmsPermissions.CountApprove,
                policy => AddPermissionRequirement(policy, WmsPermissions.CountApprove))
            .AddPolicy(
                WmsPermissions.TaskManage,
                policy => AddPermissionRequirement(policy, WmsPermissions.TaskManage))
            .AddPolicy(
                WmsPermissions.ProductivityRead,
                policy => AddPermissionRequirement(policy, WmsPermissions.ProductivityRead))
            // Spec 2026-12-07 (perfil operativo). Sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                WmsPermissions.IntelligenceRead,
                policy => AddPermissionRequirement(policy, WmsPermissions.IntelligenceRead))
            .AddPolicy(
                WmsPermissions.IntelligenceManage,
                policy => AddPermissionRequirement(policy, WmsPermissions.IntelligenceManage))
            .AddPolicy(
                WmsPermissions.InventoryEventsManage,
                policy => AddPermissionRequirement(policy, WmsPermissions.InventoryEventsManage))
            // Sin esta política, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                WmsPermissions.OutboundManage,
                policy => AddPermissionRequirement(policy, WmsPermissions.OutboundManage));
}

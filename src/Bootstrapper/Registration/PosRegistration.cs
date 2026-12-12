using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Pos.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Pos en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class PosRegistration
{
    /// <summary>Los permisos de Pos, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddPosModulePermissions(this IServiceCollection services)
    {
        services.AddSingleton(new PermissionDefinition(
            PosPermissions.SaleRead,
            "Ver ventas y cierres de caja",
            "Permite consultar las ventas del punto de venta y los cierres de caja propios.",
            "Pos",
            "low",
            RequiredModules: [ModuleKeys.Pos])
        {
            Shape = new("pos.sale", "Ventas", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            PosPermissions.SaleCreate,
            "Vender en caja",
            "Permite registrar ventas en el punto de venta con la caja propia abierta.",
            "Pos",
            "medium",
            RequiredModules: [ModuleKeys.Pos])
        {
            Shape = new("pos.sale", "Ventas", "create"),
        });
        services.AddSingleton(new PermissionDefinition(
            PosPermissions.SaleCustomer,
            "Elegir o crear el cliente de una venta",
            "Permite buscar el cliente de una venta del punto de venta o darlo de alta rápida.",
            "Pos",
            "medium",
            RequiredModules: [ModuleKeys.Pos, ModuleKeys.Customers])
        {
            Shape = new("pos.sale", "Ventas", "customer"),
        });
        services.AddSingleton(new PermissionDefinition(
            PosPermissions.SaleDiscount,
            "Dar descuentos en caja",
            "Permite dar descuentos por línea y cobrar ventas en $0 en el punto de venta.",
            "Pos",
            "high",
            RequiredModules: [ModuleKeys.Pos])
        {
            Shape = new("pos.sale", "Ventas", "discount"),
        });
        services.AddSingleton(new PermissionDefinition(
            PosPermissions.SaleVoid,
            "Anular ventas de caja",
            "Permite anular, con un motivo, una venta cuya caja sigue abierta.",
            "Pos",
            "high",
            RequiredModules: [ModuleKeys.Pos])
        {
            Shape = new("pos.sale", "Ventas", "void"),
        });
        services.AddSingleton(new PermissionDefinition(
            PosPermissions.RegisterOperate,
            "Abrir y cerrar su caja",
            "Permite abrir y cerrar la caja propia del punto de venta.",
            "Pos",
            "medium",
            RequiredModules: [ModuleKeys.Pos])
        {
            Shape = new("pos.register", "Cajas", "operate"),
        });
        services.AddSingleton(new PermissionDefinition(
            PosPermissions.RegisterRead,
            "Ver todas las cajas y ventas",
            "Permite consultar las cajas y las ventas de todos los cajeros del tenant.",
            "Pos",
            "medium",
            RequiredModules: [ModuleKeys.Pos])
        {
            Shape = new("pos.register", "Cajas", "read"),
        });
        return services;
    }

    /// <summary>Las políticas de Pos: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddPosModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddPosModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            .AddPolicy(
                PosPermissions.SaleRead,
                policy => AddPermissionRequirement(policy, PosPermissions.SaleRead))
            .AddPolicy(
                PosPermissions.SaleCreate,
                policy => AddPermissionRequirement(policy, PosPermissions.SaleCreate))
            .AddPolicy(
                PosPermissions.SaleCustomer,
                policy => AddPermissionRequirement(policy, PosPermissions.SaleCustomer))
            .AddPolicy(
                PosPermissions.SaleVoid,
                policy => AddPermissionRequirement(policy, PosPermissions.SaleVoid))
            .AddPolicy(
                PosPermissions.SaleDiscount,
                policy => AddPermissionRequirement(policy, PosPermissions.SaleDiscount))
            .AddPolicy(
                PosPermissions.RegisterOperate,
                policy => AddPermissionRequirement(policy, PosPermissions.RegisterOperate))
            .AddPolicy(
                PosPermissions.RegisterRead,
                policy => AddPermissionRequirement(policy, PosPermissions.RegisterRead));
}

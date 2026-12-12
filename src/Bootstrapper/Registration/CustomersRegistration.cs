using Bootstrapper.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Customers.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Customers en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class CustomersRegistration
{
    /// <summary>Los permisos de Customers, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddCustomersModulePermissions(this IServiceCollection services)
    {
        services.AddSingleton(new PermissionDefinition(
            CustomersPermissions.CustomerRead,
            "Leer clientes",
            "Permite consultar el listado y el detalle de los clientes del tenant.",
            "Customers",
            "low",
            RequiredModules: [ModuleKeys.Customers])
        {
            Shape = new("customers.customer", "Clientes", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            CustomersPermissions.CustomerManage,
            "Gestionar clientes",
            "Permite crear, editar, inactivar y reactivar clientes.",
            "Customers",
            "medium",
            RequiredModules: [ModuleKeys.Customers])
        {
            Shape = new("customers.customer", "Clientes", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            CustomersPermissions.CustomerImport,
            "Importar clientes",
            "Permite cargar clientes masivamente desde un archivo Excel.",
            "Customers",
            // Alto y no medio: una carga masiva escribe cientos de registros de datos personales
            // de una sola vez, y el gate CLI-00 todavia tiene abierta la politica de retencion de
            // PII. Separado de manage justamente para poder darlo a menos gente.
            "high",
            RequiredModules: [ModuleKeys.Customers])
        {
            Shape = new("customers.customer", "Clientes", "import"),
        });
        services.AddSingleton(new PermissionDefinition(
            CustomersPermissions.CustomerMerge,
            "Fusionar clientes",
            "Permite fusionar clientes duplicados en uno. No se puede deshacer.",
            "Customers",
            "high",
            RequiredModules: [ModuleKeys.Customers])
        {
            Shape = new("customers.customer", "Clientes", "merge"),
        });
        services.AddSingleton(new PermissionDefinition(
            CustomersPermissions.CustomerDelete,
            "Borrar clientes",
            "Permite borrar clientes de forma definitiva. No se puede deshacer.",
            "Customers",
            "high",
            RequiredModules: [ModuleKeys.Customers])
        {
            Shape = new("customers.customer", "Clientes", "delete"),
        });
        services.AddSingleton(new PermissionDefinition(
            CustomersPermissions.DataConsentRevoke,
            "Revocar autorización de datos",
            "Permite registrar que un cliente revocó su autorización de tratamiento de datos personales.",
            "Customers",
            "high",
            RequiredModules: [ModuleKeys.Customers])
        {
            Shape = new("customers.data_consent", "Autorización de datos", "revoke"),
        });
        services.AddSingleton(new PermissionDefinition(
            CustomersPermissions.ClassificationRead,
            "Leer clasificaciones de clientes",
            "Permite consultar el catalogo de clasificaciones de clientes del tenant.",
            "Customers",
            "low",
            RequiredModules: [ModuleKeys.Customers])
        {
            Shape = new("customers.classification", "Clasificaciones", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            CustomersPermissions.ClassificationManage,
            "Gestionar clasificaciones de clientes",
            "Permite crear, editar, inactivar, reactivar y eliminar clasificaciones de clientes.",
            "Customers",
            "medium",
            RequiredModules: [ModuleKeys.Customers])
        {
            Shape = new("customers.classification", "Clasificaciones", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            CustomersPermissions.TagManage,
            "Gestionar etiquetas de clientes",
            "Permite renombrar, cambiar de color y eliminar etiquetas de clientes. Crearlas y asignarlas es de quien gestiona clientes.",
            "Customers",
            "medium",
            RequiredModules: [ModuleKeys.Customers])
        {
            Shape = new("customers.tag", "Etiquetas", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            CustomersPermissions.NoteModerate,
            "Moderar notas de clientes",
            "Permite eliminar las notas internas que escribió otra persona.",
            "Customers",
            "medium",
            RequiredModules: [ModuleKeys.Customers])
        {
            Shape = new("customers.note", "Notas", "moderate"),
        });
        return services;
    }

    /// <summary>Las políticas de Customers: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddCustomersModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddCustomersModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            .AddPolicy(
                CustomersPermissions.CustomerRead,
                policy => AddPermissionRequirement(policy, CustomersPermissions.CustomerRead))
            .AddPolicy(
                CustomersPermissions.CustomerManage,
                policy => AddPermissionRequirement(policy, CustomersPermissions.CustomerManage))
            .AddPolicy(
                CustomersPermissions.CustomerImport,
                policy => AddPermissionRequirement(policy, CustomersPermissions.CustomerImport))
            // La otra mitad del permiso de fusión. Sin esta política RequireAuthorization no resuelve y el síntoma es 500.
            .AddPolicy(
                CustomersPermissions.CustomerMerge,
                policy => AddPermissionRequirement(policy, CustomersPermissions.CustomerMerge))
            // La otra mitad del permiso de borrar clientes (spec 2026-11-10 D-8). Sin esta política la ruta no resuelve y el síntoma es 500.
            .AddPolicy(
                CustomersPermissions.CustomerDelete,
                policy => AddPermissionRequirement(policy, CustomersPermissions.CustomerDelete))
            // La otra mitad del permiso de revocar la autorización de datos (spec 2026-10-26 D-9). Sin esta política la ruta
            // POST …/data-consent/revocations no resuelve y el síntoma es 500.
            .AddPolicy(
                CustomersPermissions.DataConsentRevoke,
                policy => AddPermissionRequirement(policy, CustomersPermissions.DataConsentRevoke))
            // La otra mitad del permiso de clasificaciones. Sin esta politica RequireAuthorization
            // no resuelve y el sintoma es 500, no 403 — mismo gotcha que TaxRateRead/TaxRateManage.
            .AddPolicy(
                CustomersPermissions.ClassificationRead,
                policy => AddPermissionRequirement(policy, CustomersPermissions.ClassificationRead))
            .AddPolicy(
                CustomersPermissions.ClassificationManage,
                policy => AddPermissionRequirement(
                    policy, CustomersPermissions.ClassificationManage))
            // Spec 2026-10-11 §4.3: las dos mitades de los permisos de etiquetas y notas. Sin la política el síntoma
            // es un 500, no un 403.
            .AddPolicy(
                CustomersPermissions.TagManage,
                policy => AddPermissionRequirement(policy, CustomersPermissions.TagManage))
            .AddPolicy(
                CustomersPermissions.NoteModerate,
                policy => AddPermissionRequirement(policy, CustomersPermissions.NoteModerate))
            // Borrar una nota lo puede hacer el autor (manage) o un moderador: RequireClaim con varios valores deja
            // pasar a quien tenga cualquiera, y el handler decide según de quién es la nota.
            .AddPolicy(
                CustomersPolicies.NoteDelete,
                policy =>
                {
                    policy.RequireAuthenticatedUser();
                    policy.RequireClaim(
                        QepClaimTypes.Permission, CustomersPermissions.CustomerManage, CustomersPermissions.NoteModerate);
                });
}

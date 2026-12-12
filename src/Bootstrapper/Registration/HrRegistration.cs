using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Hr.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Hr en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class HrRegistration
{
    /// <summary>Los permisos de Hr, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddHrModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-11-20 (RRHH fase 1): con [hr], ModuleEntitlementMask quita el permiso al apagar el módulo y el editor de roles no lo
        // ofrece; la API responde un 403 pelado, sin tenancy.module_not_enabled. Ver el empleado no incluye su contrato ni su dinero.
        services.AddSingleton(new PermissionDefinition(
            HrPermissions.EmployeeRead,
            "Ver empleados",
            "Permite ver la lista, la ficha, el historial de acciones y la configuración de RRHH, sin salario, cargo ni datos bancarios.",
            "Recursos humanos",
            "low",
            RequiredModules: [ModuleKeys.Hr])
        {
            Shape = new("hr.employee", "Empleados", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            HrPermissions.EmployeeManage,
            "Gestionar empleados",
            "Permite editar los datos personales y de seguridad social, desactivar y eliminar empleados.",
            "Recursos humanos",
            "medium",
            RequiredModules: [ModuleKeys.Hr])
        {
            Shape = new("hr.employee", "Empleados", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            HrPermissions.ContractRead,
            "Ver contratos y salarios",
            "Permite ver contratos, salarios, cargos y sedes con su historial, prórrogas y datos bancarios.",
            "Recursos humanos",
            "high",
            RequiredModules: [ModuleKeys.Hr])
        {
            Shape = new("hr.contract", "Contratos laborales", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            HrPermissions.ContractManage,
            "Gestionar contratos",
            "Permite crear empleados, registrar salarios y cambios de cargo, prorrogar, convertir, terminar, reincorporar, editar los datos bancarios e importar.",
            "Recursos humanos",
            "high",
            RequiredModules: [ModuleKeys.Hr])
        {
            Shape = new("hr.contract", "Contratos laborales", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            HrPermissions.SettingsManage,
            "Configurar RRHH",
            "Permite crear, editar, archivar y eliminar sedes, centros de trabajo, áreas y cargos.",
            "Recursos humanos",
            "medium",
            RequiredModules: [ModuleKeys.Hr])
        {
            Shape = new("hr.settings", "Configuración de RRHH", "manage"),
        });
        // Spec 2026-11-23 (exámenes médicos): restricciones y recomendaciones son datos de salud (Ley 1581), así que ver la ficha no basta.
        services.AddSingleton(new PermissionDefinition(
            HrPermissions.MedicalRead,
            "Ver exámenes médicos",
            "Permite ver los exámenes médicos ocupacionales de los empleados, con sus restricciones, recomendaciones y certificados.",
            "Recursos humanos",
            "high",
            RequiredModules: [ModuleKeys.Hr])
        {
            Shape = new("hr.medical", "Exámenes médicos", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            HrPermissions.MedicalManage,
            "Gestionar exámenes médicos",
            "Permite registrar, editar y eliminar exámenes médicos, adjuntar certificados, marcar egresos sin asistir e importar el historial.",
            "Recursos humanos",
            "high",
            RequiredModules: [ModuleKeys.Hr])
        {
            Shape = new("hr.medical", "Exámenes médicos", "manage"),
        });
        return services;
    }

    /// <summary>Los permisos de la consola de operador que son de Hr. Van en su tramo del catálogo, entre los de los otros módulos: el orden es el de hoy.</summary>
    internal static IServiceCollection AddHrModuleOperatorPermissions(this IServiceCollection services)
    {
        // Spec 2026-11-22: los parámetros legales de nómina. Cambiar un valor mueve los cálculos de todos los tenants: "high".
        services.AddSingleton(new PermissionDefinition(
            HrOperatorPermissions.LegalParametersRead,
            "Ver los parámetros legales",
            "Permite ver los valores legales de nómina (salario mínimo, aportes, provisiones, fondo de solidaridad) y su historial.",
            "Operator",
            "medium",
            RequiredModules: [])
        {
            Shape = new("operator.legal_parameters", "Parámetros legales", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            HrOperatorPermissions.LegalParametersManage,
            "Gestionar los parámetros legales",
            "Permite cargar, corregir y borrar los valores legales de nómina, a mano o por Excel: los usan los cálculos de todos los tenants.",
            "Operator",
            "high",
            RequiredModules: [])
        {
            Shape = new("operator.legal_parameters", "Parámetros legales", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Hr: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddHrModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddHrModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Sin estas dos, RequireAuthorization de la consola de parámetros legales no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                HrOperatorPermissions.LegalParametersRead,
                policy => AddPermissionRequirement(policy, HrOperatorPermissions.LegalParametersRead))
            .AddPolicy(
                HrOperatorPermissions.LegalParametersManage,
                policy => AddPermissionRequirement(policy, HrOperatorPermissions.LegalParametersManage))
            // Spec 2026-11-20 (RRHH): sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                HrPermissions.EmployeeRead,
                policy => AddPermissionRequirement(policy, HrPermissions.EmployeeRead))
            .AddPolicy(
                HrPermissions.EmployeeManage,
                policy => AddPermissionRequirement(policy, HrPermissions.EmployeeManage))
            .AddPolicy(
                HrPermissions.ContractRead,
                policy => AddPermissionRequirement(policy, HrPermissions.ContractRead))
            .AddPolicy(
                HrPermissions.ContractManage,
                policy => AddPermissionRequirement(policy, HrPermissions.ContractManage))
            .AddPolicy(
                HrPermissions.SettingsManage,
                policy => AddPermissionRequirement(policy, HrPermissions.SettingsManage))
            // Spec 2026-11-23 (exámenes médicos): sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                HrPermissions.MedicalRead,
                policy => AddPermissionRequirement(policy, HrPermissions.MedicalRead))
            .AddPolicy(
                HrPermissions.MedicalManage,
                policy => AddPermissionRequirement(policy, HrPermissions.MedicalManage));
}

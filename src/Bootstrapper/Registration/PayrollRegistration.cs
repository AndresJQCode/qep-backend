using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Payroll.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Payroll en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class PayrollRegistration
{
    /// <summary>Los permisos de Payroll, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddPayrollModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-11-21 (nómina): con [payroll], ModuleEntitlementMask quita el permiso al apagar el módulo y el editor de roles no lo
        // ofrece; la API responde un 403 pelado, sin tenancy.module_not_enabled. Todos ven plata: riesgo alto.
        services.AddSingleton(new PermissionDefinition(
            PayrollPermissions.PeriodRead,
            "Ver nómina",
            "Permite ver los períodos de nómina, la liquidación de cada empleado con su rastro de cálculo y exportar el resumen a Excel.",
            "Nómina",
            "high",
            RequiredModules: [ModuleKeys.Payroll])
        {
            Shape = new("payroll.period", "Períodos de nómina", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            PayrollPermissions.PeriodManage,
            "Liquidar nómina",
            "Permite abrir quincenas, registrar horas extras, ingresos y deducciones, liquidar, cerrar y reabrir.",
            "Nómina",
            "high",
            RequiredModules: [ModuleKeys.Payroll])
        {
            Shape = new("payroll.period", "Períodos de nómina", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            PayrollPermissions.PeriodApprove,
            "Aprobar nómina",
            "Permite aprobar una quincena liquidada.",
            "Nómina",
            "high",
            RequiredModules: [ModuleKeys.Payroll])
        {
            Shape = new("payroll.period", "Períodos de nómina", "approve"),
        });
        services.AddSingleton(new PermissionDefinition(
            PayrollPermissions.SettingsManage,
            "Configurar nómina",
            "Permite cambiar la configuración de nómina de cada empresa, sus conceptos y los conceptos recurrentes de cada empleado.",
            "Nómina",
            "high",
            RequiredModules: [ModuleKeys.Payroll])
        {
            Shape = new("payroll.settings", "Configuración de nómina", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Payroll: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddPayrollModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddPayrollModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec 2026-11-21 (nómina): sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                PayrollPermissions.PeriodRead,
                policy => AddPermissionRequirement(policy, PayrollPermissions.PeriodRead))
            .AddPolicy(
                PayrollPermissions.PeriodManage,
                policy => AddPermissionRequirement(policy, PayrollPermissions.PeriodManage))
            .AddPolicy(
                PayrollPermissions.PeriodApprove,
                policy => AddPermissionRequirement(policy, PayrollPermissions.PeriodApprove))
            .AddPolicy(
                PayrollPermissions.SettingsManage,
                policy => AddPermissionRequirement(policy, PayrollPermissions.SettingsManage))
            // Spec 2026-11-21 (nómina): leer empresas y configuración basta con ver períodos o con configurar; no es un permiso.
            .AddPolicy(
                PayrollPolicies.SettingsView,
                policy => AddAnyPermissionRequirement(policy, PayrollPermissions.PeriodRead, PayrollPermissions.SettingsManage));
}

using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Companies.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Companies en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class CompaniesRegistration
{
    /// <summary>Casos de uso y validadores de Companies, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddCompaniesModule(this IServiceCollection services)
    {
        // EMP. Los siete van aca por la misma razon que los de tasas: el dispatcher resuelve por
        // registro explicito, y un caso de uso que se olvide compila, mapea su endpoint y falla
        // recien en runtime con 500 al no encontrar handler.
        services.AddScoped<
            IQueryHandler<ListCompaniesQuery, IReadOnlyList<CompanyDto>>,
            ListCompaniesHandler>();
        services.AddScoped<
            IQueryHandler<GetCompanyQuery, CompanyDto>,
            GetCompanyHandler>();
        services.AddScoped<
            ICommandHandler<CreateCompanyCommand, CompanyDto>,
            CreateCompanyHandler>();
        services.AddScoped<
            ICommandHandler<UpdateCompanyCommand, CompanyDto>,
            UpdateCompanyHandler>();
        services.AddScoped<
            ICommandHandler<DeactivateCompanyCommand, CompanyDto>,
            DeactivateCompanyHandler>();
        services.AddScoped<
            ICommandHandler<ActivateCompanyCommand, CompanyDto>,
            ActivateCompanyHandler>();
        services.AddScoped<
            ICommandHandler<DeleteCompanyCommand, CompanyDeletedResult>,
            DeleteCompanyHandler>();
        services.AddValidatorsFromAssemblyContaining<CreateCompanyValidator>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Companies: conectan el módulo con otros módulos o con el host, que Companies no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddCompaniesModuleAdapters(this IServiceCollection services)
    {
        // Mismo patrón (CAT-05) entre `companies` y `geography`: ninguno de los dos referencia al
        // otro, y el composition root cablea el puerto que declara `companies` contra los
        // repositorios que ya registró AddGeographyInfrastructure.
        services.AddScoped<ICompanyGeographyLookup, CompanyGeographyLookup>();
        // Spec 2026-12-11: si alguna fila sin llave foránea de otro módulo nombra la compañía, para no borrarla.
        services.AddScoped<Modules.Companies.Application.ICompanyUsage, CompanyUsageChecker>();
        // Spec 2026-11-17 §5.3: las tasas de IVA por defecto de Colombia que pide Companies, sobre Catalog y Quotations.
        services.AddScoped<ICompanyDefaultTaxRates, CompanyDefaultTaxRates>();
        // ReteICA por empresa (spec 2026-11-12 §7.3): Companies valida y pinta las tasas municipales de una empresa contra el
        // catálogo, y Catalog sabe si una tasa está asignada a alguna empresa. Dos puertos, un adaptador por lado.
        services.AddScoped<ICompanyTaxRateLookup, CompanyTaxRateLookup>();
        return services;
    }

    /// <summary>Los permisos de Companies, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddCompaniesModulePermissions(this IServiceCollection services)
    {
        services.AddSingleton(new PermissionDefinition(
            CompaniesPermissions.CompanyRead,
            "Leer empresas",
            "Permite consultar las empresas del tenant.",
            "Companies",
            "low",
            RequiredModules: [ModuleKeys.Companies])
        {
            Shape = new("companies.company", "Empresas", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            CompaniesPermissions.CompanyManage,
            "Gestionar empresas",
            "Permite crear, editar, inactivar y reactivar empresas.",
            "Companies",
            "medium",
            RequiredModules: [ModuleKeys.Companies])
        {
            Shape = new("companies.company", "Empresas", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Companies: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddCompaniesModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddCompaniesModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            .AddPolicy(
                CompaniesPermissions.CompanyRead,
                policy => AddPermissionRequirement(policy, CompaniesPermissions.CompanyRead))
            .AddPolicy(
                CompaniesPermissions.CompanyManage,
                policy => AddPermissionRequirement(policy, CompaniesPermissions.CompanyManage));
}

using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Geography.Application;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Geography en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class GeographyRegistration
{
    /// <summary>Casos de uso y validadores de Geography, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddGeographyModule(this IServiceCollection services)
    {
        // Geography no tiene tenant ni caso de uso de escritura: sólo dos lecturas de datos de
        // referencia DIVIPOLA. Van acá por la misma razón que el resto — el dispatcher resuelve
        // por registro explícito, y un caso de uso que se olvide compila, mapea su endpoint y
        // falla recién en runtime con 500 al no encontrar handler.
        services.AddScoped<
            IQueryHandler<ListDepartmentsQuery, IReadOnlyList<DepartmentDto>>,
            ListDepartmentsHandler>();
        services.AddScoped<
            IQueryHandler<ListCountriesQuery, IReadOnlyList<CountryDto>>,
            ListCountriesHandler>();
        services.AddScoped<
            IQueryHandler<ListCitiesQuery, IReadOnlyList<CityDto>>,
            ListCitiesHandler>();
        // Spec 2026-11-20: regiones y ciudades por país (Colombia por DIVIPOLA, el resto por Region/RegionCity).
        services.AddScoped<
            IQueryHandler<ListRegionsQuery, IReadOnlyList<RegionOptionDto>>,
            ListRegionsHandler>();
        services.AddScoped<
            IQueryHandler<ListRegionCitiesQuery, IReadOnlyList<RegionCityOptionDto>>,
            ListRegionCitiesHandler>();
        // Spec 2026-10-26 §6: las lecturas de la consola de ciudades del operador. La política exige el permiso y el handler
        // revalida con OperatorAuthorization; el validador entra con AddValidatorsFromAssemblyContaining de abajo.
        services.AddScoped<IQueryHandler<GetCitySummaryQuery, CitySummaryDto>, GetCitySummaryHandler>();
        services.AddScoped<IQueryHandler<ListUnresolvedCitiesQuery, UnresolvedCityPageDto>, ListUnresolvedCitiesHandler>();
        services.AddScoped<IQueryHandler<GetUnresolvedCityQuery, UnresolvedCityDetailDto>, GetUnresolvedCityHandler>();
        // Confirmar, descartar y restaurar, y el impacto de confirmar (que no escribe).
        services.AddScoped<IQueryHandler<PreviewResolveImpactQuery, ResolveImpactDto>, PreviewResolveImpactHandler>();
        services.AddScoped<ICommandHandler<ResolveUnresolvedCityCommand, CitySynonymDto>, ResolveUnresolvedCityHandler>();
        services.AddScoped<UnresolvedCityTriage>();
        services.AddScoped<ICommandHandler<DiscardUnresolvedCityCommand, UnresolvedCityListItemDto>, DiscardUnresolvedCityHandler>();
        services.AddScoped<ICommandHandler<RestoreUnresolvedCityCommand, UnresolvedCityListItemDto>, RestoreUnresolvedCityHandler>();
        // Los sinónimos: la lista, el impacto de corregir (que no escribe), corregir, borrar y reintentar; y el recorrido de la
        // historia previa. Sin el registro de uno, su ruta responde 500.
        services.AddScoped<IQueryHandler<ListCitySynonymsQuery, CitySynonymPageDto>, ListCitySynonymsHandler>();
        services.AddScoped<IQueryHandler<PreviewSynonymCorrectionImpactQuery, CorrectImpactDto>, PreviewSynonymCorrectionImpactHandler>();
        services.AddScoped<ICommandHandler<CorrectCitySynonymCommand, CitySynonymDto>, CorrectCitySynonymHandler>();
        services.AddScoped<ICommandHandler<DeleteCitySynonymCommand, bool>, DeleteCitySynonymHandler>();
        services.AddScoped<ICommandHandler<RetryCitySynonymCorrectionsCommand, CitySynonymDto>, RetryCitySynonymCorrectionsHandler>();
        services.AddScoped<ICommandHandler<RunCityBackfillCommand, CityBackfillResultDto>, RunCityBackfillHandler>();
        // Spec 2026-11-26: las lecturas de la consola de ciudades del exterior, con la misma doble capa. Sin el registro de un
        // handler su ruta responde 500; los validadores entran por el escaneo de ensamblado.
        services.AddScoped<IQueryHandler<ListBillingCountriesQuery, IReadOnlyList<BillingCountryDto>>, ListBillingCountriesHandler>();
        services.AddScoped<IQueryHandler<SearchBillingCitiesQuery, IReadOnlyList<BillingCityRefDto>>, SearchBillingCitiesHandler>();
        services.AddScoped<IQueryHandler<ListUnresolvedForeignCitiesQuery, UnresolvedForeignCityPageDto>, ListUnresolvedForeignCitiesHandler>();
        services.AddScoped<IQueryHandler<GetUnresolvedForeignCityQuery, UnresolvedForeignCityDetailDto>, GetUnresolvedForeignCityHandler>();
        services.AddScoped<IQueryHandler<ListForeignCitySynonymsQuery, ForeignCitySynonymPageDto>, ListForeignCitySynonymsHandler>();
        // Las escrituras: confirmar, descartar, restaurar, corregir y borrar.
        services.AddScoped<ICommandHandler<ResolveUnresolvedForeignCityCommand, ForeignCitySynonymDto>, ResolveUnresolvedForeignCityHandler>();
        services.AddScoped<UnresolvedForeignCityTriage>();
        services.AddScoped<ICommandHandler<DiscardUnresolvedForeignCityCommand, UnresolvedForeignCityListItemDto>, DiscardUnresolvedForeignCityHandler>();
        services.AddScoped<ICommandHandler<RestoreUnresolvedForeignCityCommand, UnresolvedForeignCityListItemDto>, RestoreUnresolvedForeignCityHandler>();
        services.AddScoped<ICommandHandler<CorrectForeignCitySynonymCommand, ForeignCitySynonymDto>, CorrectForeignCitySynonymHandler>();
        services.AddScoped<ICommandHandler<DeleteForeignCitySynonymCommand, bool>, DeleteForeignCitySynonymHandler>();
        services.AddValidatorsFromAssemblyContaining<ListUnresolvedCitiesValidator>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Geography: conectan el módulo con otros módulos o con el host, que Geography no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddGeographyModuleAdapters(this IServiceCollection services)
    {
        // Spec 2026-10-26 D-C3b: lo que la consola de ciudades lee de pedidos, clientes, huellas, tenants y usuarios, que
        // Geography no referencia. Scoped como el GeographyDbContext sobre el que corre.
        services.AddScoped<ICityCorrectionInsights, CityCorrectionInsights>();
        // Lo que la consola le hace a lo de Shopify: reintentar los trabajos fallidos de un sinónimo y recorrer la historia previa
        // (D-C12, S6). Los dos puertos son de Geography y Geography no referencia Shopify.
        services.AddScoped<ICityCorrectionJobs, CityCorrectionJobsAdapter>();
        services.AddScoped<IHistoricalCityBackfill, HistoricalCityBackfillAdapter>();
        return services;
    }

    /// <summary>Los permisos de la consola de operador que son de Geography. Van en su tramo del catálogo, entre los de los otros módulos: el orden es el de hoy.</summary>
    internal static IServiceCollection AddGeographyModuleOperatorPermissions(this IServiceCollection services)
    {
        // Spec 2026-10-26 §6: misma categoría y núcleo. Gestionar es "high": un sinónimo corrige pedidos y clientes de todos los
        // tenants.
        services.AddSingleton(new PermissionDefinition(
            GeographyOperatorPermissions.CitiesRead,
            "Ver ciudades sin resolver",
            "Permite ver la bandeja de ciudades sin resolver, los sinónimos y lo que cambiaría al confirmarlos.",
            "Operator",
            "medium",
            RequiredModules: [])
        {
            Shape = new("operator.cities", "Ciudades", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            GeographyOperatorPermissions.CitiesManage,
            "Gestionar sinónimos de ciudades",
            "Permite confirmar, descartar, corregir y borrar sinónimos de ciudades, que corrigen pedidos y clientes de todos los tenants.",
            "Operator",
            "high",
            RequiredModules: [])
        {
            Shape = new("operator.cities", "Ciudades", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Geography: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddGeographyModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddGeographyModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Sin estas dos, RequireAuthorization de la consola de ciudades no resuelve y el síntoma es 500, no 403 (CLAUDE.md).
            .AddPolicy(
                GeographyOperatorPermissions.CitiesRead,
                policy => AddPermissionRequirement(policy, GeographyOperatorPermissions.CitiesRead))
            .AddPolicy(
                GeographyOperatorPermissions.CitiesManage,
                policy => AddPermissionRequirement(policy, GeographyOperatorPermissions.CitiesManage));
}

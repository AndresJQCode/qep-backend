using System.Reflection;
using Modules.Projects.Api;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Projects.Infrastructure;

namespace ArchitectureTests;

public sealed class ProjectsLayerTests
{
    [Fact]
    public void DomainDoesNotReferenceOuterLayers()
    {
        AssertDoesNotReference(
            typeof(ProjectRole).Assembly,
            typeof(ProjectsPermissions).Assembly,
            typeof(ProjectsInfrastructureExtensions).Assembly,
            typeof(ProjectsEndpoints).Assembly);
    }

    [Fact]
    public void ApplicationDoesNotReferenceInfrastructureOrApi()
    {
        AssertDoesNotReference(
            typeof(ProjectsPermissions).Assembly,
            typeof(ProjectsInfrastructureExtensions).Assembly,
            typeof(ProjectsEndpoints).Assembly);
    }

    [Fact]
    public void InfrastructureDoesNotReferenceApi()
    {
        AssertDoesNotReference(
            typeof(ProjectsInfrastructureExtensions).Assembly,
            typeof(ProjectsEndpoints).Assembly);
    }

    // Traducir un error de base (p. ej. la unicidad del nombre de un tipo de servicio) es tarea de Infrastructure, no de Application.
    [Fact]
    public void ApplicationDoesNotReferencePersistenceLibraries()
    {
        var references = ReferenceNamesOf(typeof(ProjectsPermissions).Assembly);

        Assert.DoesNotContain(references, name =>
            name is not null &&
            (name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) ||
             name.StartsWith("Npgsql", StringComparison.Ordinal) ||
             name.StartsWith("StackExchange.Redis", StringComparison.Ordinal)));
    }

    /// <summary>
    /// `projects` no se acopla a ningún otro módulo de negocio. La única dependencia legítima hacia
    /// afuera es `Modules.Tenancy.Application` (<c>IExecutionContext</c>, <c>ITenantModules</c>). Las variantes del catálogo y los códigos de Siigo entran por los puertos <c>IProjects*</c> declarados
    /// acá, cuyos adaptadores viven en `Bootstrapper`. Sin esta aserción esa decisión es un comentario.
    /// </summary>
    [Fact]
    public void ApplicationOnlyReferencesTenancyAmongTheBusinessModules()
    {
        var references = ReferenceNamesOf(typeof(ProjectsPermissions).Assembly);

        Assert.DoesNotContain(references, name =>
            name is not null &&
            name.StartsWith("Modules.", StringComparison.Ordinal) &&
            !name.StartsWith("Modules.Projects", StringComparison.Ordinal) &&
            !name.StartsWith("Modules.Tenancy", StringComparison.Ordinal));
    }

    private static string?[] ReferenceNamesOf(Assembly assembly) => assembly
        .GetReferencedAssemblies()
        .Select(name => name.Name)
        .ToArray();

    private static void AssertDoesNotReference(
        Assembly source,
        params Assembly[] forbiddenAssemblies)
    {
        var references = source
            .GetReferencedAssemblies()
            .Select(name => name.Name)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var forbidden in forbiddenAssemblies)
        {
            Assert.DoesNotContain(forbidden.GetName().Name, references);
        }
    }
}

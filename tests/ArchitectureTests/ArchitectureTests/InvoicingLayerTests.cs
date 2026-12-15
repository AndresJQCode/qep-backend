using System.Reflection;
using Modules.Invoicing.Api;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;
using Modules.Invoicing.Infrastructure;

namespace ArchitectureTests;

/// <summary>
/// Capas del módulo Invoicing (spec 2026-12-15, facturación electrónica), calco de <see cref="ProjectsLayerTests"/>. La regla que
/// más importa es la última: Invoicing no sabe qué proveedor de facturación hay detrás (Siigo hoy, otro mañana). Todo lo que
/// necesita de un proveedor entra por el puerto <c>IInvoicingProvider</c> con adaptador en Bootstrapper; sin esta aserción, el
/// primero que necesite un dato de Siigo agrega el ProjectReference y nada se pone rojo.
/// </summary>
public sealed class InvoicingLayerTests
{
    private static readonly Assembly[] ModuleAssemblies =
    [
        typeof(CompanyInvoicingProvider).Assembly,
        typeof(InvoicingPermissions).Assembly,
        typeof(InvoicingInfrastructureExtensions).Assembly,
        typeof(InvoicingEndpoints).Assembly,
    ];

    [Fact]
    public void DomainDoesNotReferenceOuterLayers()
    {
        AssertDoesNotReference(
            typeof(CompanyInvoicingProvider).Assembly,
            typeof(InvoicingPermissions).Assembly,
            typeof(InvoicingInfrastructureExtensions).Assembly,
            typeof(InvoicingEndpoints).Assembly);
    }

    [Fact]
    public void ApplicationDoesNotReferenceInfrastructureOrApi()
    {
        AssertDoesNotReference(
            typeof(InvoicingPermissions).Assembly,
            typeof(InvoicingInfrastructureExtensions).Assembly,
            typeof(InvoicingEndpoints).Assembly);
    }

    [Fact]
    public void InfrastructureDoesNotReferenceApi()
    {
        AssertDoesNotReference(
            typeof(InvoicingInfrastructureExtensions).Assembly,
            typeof(InvoicingEndpoints).Assembly);
    }

    // Traducir un error de base (p. ej. la unicidad de la conexión) es tarea de InvoicingUnitOfWork, en Infrastructure.
    [Fact]
    public void ApplicationDoesNotReferencePersistenceLibraries()
    {
        var references = ReferenceNamesOf(typeof(InvoicingPermissions).Assembly);

        Assert.DoesNotContain(references, name =>
            name is not null &&
            (name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) ||
             name.StartsWith("Npgsql", StringComparison.Ordinal) ||
             name.StartsWith("StackExchange.Redis", StringComparison.Ordinal)));
    }

    /// <summary>
    /// `invoicing` no se acopla a ningún otro módulo de negocio. La única dependencia legítima hacia afuera es
    /// `Modules.Tenancy.Application` (<c>ICurrentUser</c>, <c>ITenantModules</c>). Los proveedores, las conexiones y las empresas
    /// entran por los puertos <c>IInvoicing*</c> declarados acá, cuyos adaptadores viven en `Bootstrapper`.
    /// </summary>
    [Fact]
    public void ApplicationOnlyReferencesTenancyAmongTheBusinessModules()
    {
        var references = ReferenceNamesOf(typeof(InvoicingPermissions).Assembly);

        Assert.DoesNotContain(references, name =>
            name is not null &&
            name.StartsWith("Modules.", StringComparison.Ordinal) &&
            !name.StartsWith("Modules.Invoicing", StringComparison.Ordinal) &&
            !name.StartsWith("Modules.Tenancy", StringComparison.Ordinal));
    }

    // CA-6: ningún ensamblado de Invoicing depende de Siigo; el proveedor entra por IInvoicingProvider.
    [Fact]
    public void InvoicingDoesNotReferenceSiigo()
    {
        foreach (var assembly in ModuleAssemblies)
        {
            Assert.DoesNotContain(ReferenceNamesOf(assembly), name =>
                name is not null && name.StartsWith("Modules.Siigo", StringComparison.Ordinal));
        }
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

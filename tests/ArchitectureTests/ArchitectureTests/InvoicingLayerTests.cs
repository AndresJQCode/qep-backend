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

    /// <summary>
    /// CA-5 (spec 2026-12-15, rebanada 2): el texto del proveedor no aparece en el módulo común, ni en código, ni en cadenas, ni en
    /// comentarios. Las migraciones quedan fuera: <c>InitialInvoicing</c> lee <c>siigo.settings</c> por nombre y no se reescribe.
    /// Lo que Siigo necesita de Invoicing (alias de permiso y de módulo) vive en Bootstrapper.
    /// </summary>
    [Fact]
    public void InvoicingSourceNeverNamesSiigo()
    {
        var invoicingRoot = Path.Combine(RepositoryRoot(), "src", "Modules", "Invoicing");
        var migrations = $"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}";

        var offending = Directory
            .EnumerateFiles(invoicingRoot, "*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .Where(path => !IsBuildOutput(path) && !path.Contains(migrations, StringComparison.Ordinal))
            .SelectMany(path => File
                .ReadAllLines(path)
                .Select((line, index) => (Path: path, Line: index + 1, Text: line))
                .Where(entry => entry.Text.Contains("siigo", StringComparison.OrdinalIgnoreCase))
                .Select(entry => $"{Path.GetRelativePath(invoicingRoot, entry.Path).Replace('\\', '/')}:{entry.Line}"))
            .OrderBy(entry => entry, StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            offending.Length == 0,
            "Invoicing nombra a Siigo (todo pasa por IInvoicingProvider; los alias viven en Bootstrapper): " + string.Join(", ", offending));
    }

    private static bool IsBuildOutput(string path) =>
        path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "Modules", "Invoicing")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException($"No se encontró la raíz del repositorio subiendo desde {AppContext.BaseDirectory}.");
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

using System.Reflection;

namespace ArchitectureTests;

/// <summary>
/// Spec 2026-12-03, R0 (cambio de arquitectura autorizado por el owner, P5): <c>SixLabors.ImageSharp</c> lo referencia sólo
/// <c>BuildingBlocks.Infrastructure</c>, donde vive el motor de optimización compartido. Quien necesite optimizar una imagen pide un
/// perfil al puerto <c>IImageOptimizer</c>: subir de versión o cerrar un aviso de ImageSharp se hace en un solo lugar.
/// </summary>
public sealed class ImageSharpReferenceTests
{
    private const string Owner = "BuildingBlocks.Infrastructure";

    // Por patrón de archivo, como EphemeralStoreLayerTests: un módulo nuevo entra solo.
    private static Assembly[] ProductionAssemblies() =>
        Directory.GetFiles(AppContext.BaseDirectory, "Modules.*.dll")
            .Concat(Directory.GetFiles(AppContext.BaseDirectory, "BuildingBlocks.*.dll"))
            .Append(typeof(Bootstrapper.QepServiceCollectionExtensions).Assembly.Location)
            .Append(Path.Combine(AppContext.BaseDirectory, "Api.dll"))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(Assembly.LoadFrom)
            .ToArray();

    private static bool ReferencesImageSharp(Assembly assembly) =>
        assembly.GetReferencedAssemblies()
            .Any(reference => reference.Name?.StartsWith("SixLabors", StringComparison.Ordinal) == true);

    [Fact]
    public void OnlyBuildingBlocksInfrastructureReferencesImageSharp() =>
        Assert.Equal(
            new[] { Owner },
            ProductionAssemblies().Where(ReferencesImageSharp).Select(assembly => assembly.GetName().Name ?? "").Order().ToArray());

    // Sin esta, un patrón de archivo que no encuentra nada dejaría la anterior en falso.
    [Fact]
    public void TheDiscoveryFindsModulesBootstrapperAndApi()
    {
        var names = ProductionAssemblies().Select(assembly => assembly.GetName().Name).ToArray();

        Assert.True(names.Length > 80, $"Sólo se encontraron {names.Length} ensamblados.");
        Assert.Contains("Bootstrapper", names);
        Assert.Contains("Api", names);
        Assert.Contains("Modules.Storage.Infrastructure", names);
    }
}

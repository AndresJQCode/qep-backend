using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>
/// El host de prueba no vigila sus archivos de configuración: lo apaga <c>tests/Shared/NoConfigReload.cs</c> para todo
/// <c>*.IntegrationTests</c>. Sin eso, un volcado a los 11 minutos de esta suite tenía las 127 fábricas creadas vivas y 4,4 GB en
/// gen 2 (2026-12-01); el porqué está en esa clase.
/// </summary>
public sealed class QepApiFactoryTests
{
    [Fact]
    public async Task TheHostDoesNotWatchItsConfigurationFiles()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        var configuration = (IConfigurationRoot)factory.Services.GetRequiredService<IConfiguration>();
        var files = configuration.Providers.OfType<FileConfigurationProvider>().ToList();

        Assert.NotEmpty(files);
        Assert.Empty(files.Where(provider => provider.Source.ReloadOnChange).Select(provider => provider.Source.Path));
    }
}

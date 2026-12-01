using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static Modules.Loans.IntegrationTests.LoansApiHarness;

namespace Modules.Loans.IntegrationTests;

/// <summary>Un host propio, sin pool, no vigila sus archivos de configuración: lo apaga <c>tests/Shared/NoConfigReload.cs</c> para
/// todo <c>*.IntegrationTests</c> (el porqué está en esa clase).</summary>
public sealed class HostConfigurationWatchTests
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

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static Modules.Customers.IntegrationTests.CustomersApiHarness;

namespace Modules.Customers.IntegrationTests;

/// <summary>Los hosts del pool tampoco vigilan sus archivos de configuración: lo apaga <c>tests/Shared/NoConfigReload.cs</c> para
/// todo <c>*.IntegrationTests</c> (el porqué está en esa clase).</summary>
public sealed class HostConfigurationWatchTests
{
    [Fact]
    public async Task ThePooledHostDoesNotWatchItsConfigurationFiles()
    {
        await using var lease = await RentAsync();

        var configuration = (IConfigurationRoot)lease.Factory.Services.GetRequiredService<IConfiguration>();
        var files = configuration.Providers.OfType<FileConfigurationProvider>().ToList();

        Assert.NotEmpty(files);
        Assert.Empty(files.Where(provider => provider.Source.ReloadOnChange).Select(provider => provider.Source.Path));
    }
}

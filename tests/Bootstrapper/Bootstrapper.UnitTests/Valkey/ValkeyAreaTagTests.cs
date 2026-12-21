using Bootstrapper.Valkey;

namespace Bootstrapper.UnitTests.Valkey;

/// <summary>
/// La etiqueta <c>area</c> de <c>qep.valkey.fallbacks</c> es contrato con el dashboard y las alertas, y además la copia a mano
/// <c>ValkeyConnectionRecorder.RateLimitingArea</c> de <c>Modules.Messaging.IntegrationTests</c> (un proyecto que no ve los internos
/// de Bootstrapper). Si la etiqueta cambia y la copia no, <c>AssertNoRateLimitingFallbacks</c> pasaría sin afirmar nada: esta prueba
/// obliga a tocar las dos a la vez.
/// </summary>
public sealed class ValkeyAreaTagTests
{
    [Fact]
    public void TheRateLimitingAreaTagIsTheOneTheMessagingRecorderCopies()
    {
        Assert.Equal("rate_limiting", ValkeyAreas.TagOf(ValkeyArea.RateLimiting));
    }
}

using System.Security.Cryptography;
using System.Text;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Inventory;

public sealed class RequestHasherTests
{
    private sealed record Body(long Version, string? Note) : IIdempotentRequest;

    [Fact]
    public void TwoEqualBodiesHashTheSame() =>
        Assert.Equal(RequestHasher.Hash("POST", "/a", new Body(1, "x")), RequestHasher.Hash("POST", "/a", new Body(1, "x")));

    [Fact]
    public void ADifferentPathOrBodyHashesDifferently()
    {
        Assert.NotEqual(RequestHasher.Hash("POST", "/a", new Body(1, "x")), RequestHasher.Hash("POST", "/b", new Body(1, "x")));
        Assert.NotEqual(RequestHasher.Hash("POST", "/a", new Body(1, "x")), RequestHasher.Hash("POST", "/a", new Body(2, "x")));
    }

    [Fact]
    public void TheHashIsSixtyFourLowercaseHexCharacters() =>
        Assert.Matches("^[0-9a-f]{64}$", RequestHasher.Hash("POST", "/a", null));

    [Fact]
    public void TheHashIsTheSha256OfMethodPathAndJsonBody()
    {
        // La forma exacta es contrato con los recibos ya guardados: cambiarla invalida las repeticiones en vuelo.
        var expected = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("POST /a\nnull")));
        Assert.Equal(expected, RequestHasher.Hash("POST", "/a", null));
        Assert.NotEqual(RequestHasher.Hash("POST", "/a", null), RequestHasher.Hash("POST", "/a", new Body(0, null)));
    }

    /// <summary>La forma de <see cref="RackBlockRequest"/> antes de <c>newZone</c>, con los mismos nombres y orden.</summary>
    private sealed record RackBlockBefore(
        Guid ZoneId,
        string? AisleCode,
        int RacksPerSide,
        int Sides,
        int BaysPerRack,
        int Levels,
        int PositionsPerLevel,
        decimal BayWidthM,
        decimal DepthM,
        decimal LevelHeightM,
        decimal AisleWidthM,
        RackBlockOriginRequest? Origin,
        decimal RotationDeg,
        string? Role,
        IReadOnlyList<string>? StorageClasses,
        RackBlockCapacityRequest? Capacity,
        string? CodePattern) : IIdempotentRequest;

    [Fact]
    public void ARackBlockRequestWithAZoneIdHashesAsBefore()
    {
        // Un reintento de antes del despliegue tiene que encontrar su recibo.
        var zone = Guid.NewGuid();
        var origin = new RackBlockOriginRequest(2m, 3m);
        var before = new RackBlockBefore(zone, "A01", 2, 2, 2, 3, 2, 1m, 1m, 1.5m, 3m, origin, 0m, "Storage", null, null, null);
        var now = new RackBlockRequest(zone, "A01", 2, 2, 2, 3, 2, 1m, 1m, 1.5m, 3m, origin, 0m, "Storage", null, null, null);

        Assert.Equal(RequestHasher.Hash("POST", "/racks", before), RequestHasher.Hash("POST", "/racks", now));
        Assert.NotEqual(
            RequestHasher.Hash("POST", "/racks", now),
            RequestHasher.Hash("POST", "/racks", now with { NewZone = new RackBlockNewZoneRequest("Z1") }));
    }
}

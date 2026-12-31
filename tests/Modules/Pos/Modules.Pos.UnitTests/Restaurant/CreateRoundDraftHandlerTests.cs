using BuildingBlocks.Application;
using Modules.Pos.Application.Restaurant;

namespace Modules.Pos.UnitTests.Restaurant;

/// <summary>Spec 980: el estado de la IA y el borrador de comanda a partir de lo dictado.</summary>
public sealed class CreateRoundDraftHandlerTests
{
    private readonly RestaurantWorld _world = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<RestaurantAiStatusDto> StatusAsync(params string[] permissions) =>
        new GetRestaurantAiStatusHandler(_world.Context(permissions), _world.Analyst)
            .HandleAsync(new GetRestaurantAiStatusQuery(_world.TenantId), Ct);

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "module_off")]
    [InlineData(false, "no_provider_key")]
    public async Task TheStatusIsTheOneOfTheAi(bool available, string? reason)
    {
        _world.Analyst.Availability = new RestaurantAiAvailability(available, reason);

        var status = await StatusAsync(RestaurantPermissions.TableServe);

        Assert.Equal(new RestaurantAiStatusDto(available, reason), status);
    }

    [Fact]
    public async Task TheStatusNeedsTheServePermission()
    {
        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => StatusAsync(RestaurantPermissions.TableRead));

        Assert.Equal("authorization.denied", error.Code);
    }
}

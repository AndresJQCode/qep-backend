using BuildingBlocks.Application;
using FluentValidation;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.UnitTests.Restaurant;

/// <summary>Spec 909, «Categorías que no pasan por cocina»: la entidad y los dos casos de uso.</summary>
public sealed class RestaurantSettingsTests
{
    private readonly RestaurantWorld _world = new();
    private readonly Guid _drinks = Guid.CreateVersion7();
    private readonly Guid _sodas = Guid.CreateVersion7();
    private readonly Guid _diet = Guid.CreateVersion7();
    private readonly Guid _food = Guid.CreateVersion7();

    public RestaurantSettingsTests()
    {
        Node(_drinks, null);
        Node(_sodas, _drinks);
        Node(_diet, _sodas);
        Node(_food, null);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private void Node(Guid id, Guid? parentId) =>
        _world.Categories.Categories.Add((_world.TenantId, new PosCategoryRef(id, "Categoría", parentId, 0, null)));

    private Task<RestaurantSettingsDto> ReadAsync(params string[] permissions) =>
        new GetRestaurantSettingsHandler(_world.Settings, _world.Categories, _world.Context(permissions))
            .HandleAsync(new GetRestaurantSettingsQuery(_world.TenantId), Ct);

    private Task<RestaurantSettingsDto> ReadAsync() => ReadAsync(RestaurantPermissions.LayoutManage);

    private Task<RestaurantSettingsDto> SaveAsync(IReadOnlyList<Guid>? ids, params string[] permissions) =>
        new UpdateRestaurantSettingsHandler(
                _world.Settings, _world.Categories, _world.UnitOfWork, _world.Audit, _world.Context(permissions), _world.Clock,
                new UpdateRestaurantSettingsValidator())
            .HandleAsync(new UpdateRestaurantSettingsCommand(_world.TenantId, ids), Ct);

    private Task<RestaurantSettingsDto> SaveAsync(params Guid[] ids) => SaveAsync(ids, RestaurantPermissions.LayoutManage);

    private Task<RestaurantSettingsDto> SaveTipAsync(decimal? percentage, params Guid[] ids) =>
        new UpdateRestaurantSettingsHandler(
                _world.Settings, _world.Categories, _world.UnitOfWork, _world.Audit,
                _world.Context(RestaurantPermissions.LayoutManage), _world.Clock, new UpdateRestaurantSettingsValidator())
            .HandleAsync(new UpdateRestaurantSettingsCommand(_world.TenantId, ids, percentage), Ct);

    private RestaurantSettings Store(params Guid[] ids)
    {
        var settings = RestaurantSettings.CreateDefault(_world.TenantId);
        settings.Replace(ids, RestaurantWorld.Now);
        _world.Settings.Stored.Add(settings);
        return settings;
    }

    [Fact]
    public void TheSuggestedTipStartsAtTen() =>
        Assert.Equal(10m, RestaurantSettings.CreateDefault(_world.TenantId).SuggestedTipPercentage);

    [Fact]
    public void ChangingTheSuggestedTipKeepsTheExclusions()
    {
        var settings = Store(_food);

        Assert.True(settings.ChangeSuggestedTip(5m, RestaurantWorld.Now.AddHours(1)));
        Assert.False(settings.ChangeSuggestedTip(5.0m, RestaurantWorld.Now.AddHours(2)));

        Assert.Equal((5m, RestaurantWorld.Now.AddHours(1)), (settings.SuggestedTipPercentage, settings.UpdatedAt));
        Assert.Equal([_food], settings.KitchenExcludedCategoryIds);
    }

    [Fact]
    public async Task WithoutARowThereAreNoExclusions()
    {
        var settings = await ReadAsync();

        Assert.Empty(settings.KitchenExcludedCategoryIds);
        Assert.Empty(_world.Settings.Added);
        Assert.Equal(0, _world.UnitOfWork.SaveCalls);
    }

    [Fact]
    public async Task SavingReplacesTheWholeListAndIsAuditedOnce()
    {
        Store(_food);

        var saved = await SaveAsync(_drinks, _sodas);

        Assert.Equal([_drinks, _sodas], saved.KitchenExcludedCategoryIds);
        Assert.Equal([_drinks, _sodas], _world.Settings.Stored[0].KitchenExcludedCategoryIds);
        var audit = Assert.Single(_world.Audit.Entries);
        Assert.Equal(
            ("restaurant.settings.updated", "restaurant_settings", _world.TenantId.ToString()),
            (audit.Action, audit.ResourceType, audit.ResourceId));
        Assert.Equal(["kitchenExcludedCategoryIds"], audit.ChangedFields);
        Assert.Equal((1, 1), (_world.UnitOfWork.SaveCalls, _world.UnitOfWork.Commits));
    }

    [Fact]
    public async Task SavingTheSameSetChangesNothing()
    {
        Store(_drinks, _food);

        var saved = await SaveAsync(_food, _drinks, _food);

        Assert.Equal(2, saved.KitchenExcludedCategoryIds.Count);
        Assert.Equal(0, _world.UnitOfWork.SaveCalls);
        Assert.Empty(_world.Audit.Entries);
    }

    [Fact]
    public async Task APutWithoutTheTipKeepsIt()
    {
        Store(_food).ChangeSuggestedTip(5m, RestaurantWorld.Now);

        var saved = await SaveAsync(_drinks);

        Assert.Equal(5m, saved.SuggestedTipPercentage);
        Assert.Equal(5m, _world.Settings.Stored.Single().SuggestedTipPercentage);
    }

    [Fact]
    public async Task OnlyTheChangedFieldsAreAudited()
    {
        Store(_food);

        var tipOnly = await SaveTipAsync(5m, _food);
        var both = await SaveTipAsync(0m, _drinks);
        var nothing = await SaveTipAsync(0m, _drinks);

        Assert.Equal((5m, 0m, 0m), (tipOnly.SuggestedTipPercentage, both.SuggestedTipPercentage, nothing.SuggestedTipPercentage));
        Assert.Equal(
            [["suggestedTipPercentage"], ["kitchenExcludedCategoryIds", "suggestedTipPercentage"]],
            _world.Audit.Entries.Select(entry => entry.ChangedFields.ToArray()));
        Assert.Equal(2, _world.UnitOfWork.SaveCalls);
    }

    [Fact]
    public async Task WithoutARowTheTipIsTen()
    {
        Assert.Equal(10m, (await ReadAsync()).SuggestedTipPercentage);
        Store(_drinks).ChangeSuggestedTip(3.5m, RestaurantWorld.Now);
        Assert.Equal(3.5m, (await ReadAsync()).SuggestedTipPercentage);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("10.01")]
    [InlineData("5.555")]
    public async Task AnInvalidPercentageIsRejected(string percentage)
    {
        var error = await Assert.ThrowsAsync<ValidationException>(
            () => SaveTipAsync(decimal.Parse(percentage, System.Globalization.CultureInfo.InvariantCulture), _drinks));

        Assert.All(
            error.Errors,
            failure => Assert.Equal(nameof(UpdateRestaurantSettingsCommand.SuggestedTipPercentage), failure.PropertyName));
        Assert.Equal(0, _world.UnitOfWork.SaveCalls);
    }

    [Fact]
    public async Task AnUnknownCategoryIsInvalid()
    {
        var error = await Assert.ThrowsAsync<ValidationException>(() => SaveAsync(_drinks, Guid.CreateVersion7()));

        Assert.Equal(nameof(UpdateRestaurantSettingsCommand.KitchenExcludedCategoryIds), Assert.Single(error.Errors).PropertyName);
        Assert.Empty(_world.Settings.Added);
        Assert.Equal(0, _world.UnitOfWork.SaveCalls);
    }

    [Fact]
    public async Task ADeletedCategoryIsNotShown()
    {
        Store(_drinks, Guid.CreateVersion7());

        var settings = await ReadAsync();

        Assert.Equal([_drinks], settings.KitchenExcludedCategoryIds);
    }

    public static TheoryData<IReadOnlyList<Guid>?> InvalidLists => new()
    {
        null!,
        new[] { Guid.Empty },
        Enumerable.Range(0, RestaurantLimits.MaxKitchenExcludedCategories + 1).Select(_ => Guid.CreateVersion7()).ToArray(),
    };

    [Theory]
    [MemberData(nameof(InvalidLists))]
    public async Task InvalidListsAreRejected(IReadOnlyList<Guid>? ids)
    {
        var error = await Assert.ThrowsAsync<ValidationException>(
            () => SaveAsync(ids, RestaurantPermissions.LayoutManage));

        Assert.All(
            error.Errors,
            failure => Assert.Equal(nameof(UpdateRestaurantSettingsCommand.KitchenExcludedCategoryIds), failure.PropertyName));
        Assert.Equal(0, _world.UnitOfWork.SaveCalls);
    }

    [Fact]
    public async Task WithoutLayoutPermissionBothAreForbidden()
    {
        await Assert.ThrowsAsync<RequestForbiddenException>(() => ReadAsync(RestaurantPermissions.TableRead));
        await Assert.ThrowsAsync<RequestForbiddenException>(
            () => SaveAsync([_drinks], RestaurantPermissions.TableRead));

        Assert.Equal(0, _world.Settings.Reads);
        Assert.Equal(0, _world.UnitOfWork.SaveCalls);
    }

    [Fact]
    public async Task LosingTheFirstSaveRetriesOnce()
    {
        _world.UnitOfWork.OnSave.Enqueue(() =>
        {
            // El otro guardó primero: su fila aparece y el insert choca con la clave.
            Store(_food);
            return new PosDomainException("restaurant.settings.already_created", "The settings row already exists.");
        });

        var saved = await SaveAsync(_drinks);

        Assert.Equal([_drinks], saved.KitchenExcludedCategoryIds);
        Assert.Equal([_drinks], _world.Settings.Stored.Single().KitchenExcludedCategoryIds);
        Assert.Equal((1, 2), (_world.UnitOfWork.ResetCalls, _world.UnitOfWork.SaveCalls));
    }
}

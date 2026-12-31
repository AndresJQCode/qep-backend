using BuildingBlocks.Application;
using BuildingBlocks.Domain.Pricing;
using FluentValidation;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.UnitTests.Restaurant;

/// <summary>Spec 980: el estado de la IA y el borrador de comanda a partir de lo dictado.</summary>
public sealed class CreateRoundDraftHandlerTests
{
    private const string E5 =
        "Me regalas dos hamburguesas, una sin cebolla, un ajiaco y tres limonadas… no, mejor dos";

    private readonly RestaurantWorld _world = new();
    private readonly PosProductRef _burger;

    public CreateRoundDraftHandlerTests()
    {
        _burger = _world.Products.Add("HAM-1", "Hamburguesa", 18_500m, 8, tenantId: _world.TenantId);
        _world.Menu.Products.Add(new RestaurantMenuProduct(_burger.VariantId, "Hamburguesa", "Platos"));
    }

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

    private const string OneBurger =
        """{"items":[{"text":"hamburguesa","ref":"p1","quantity":1,"note":null}],"questions":[],"unmatched":[]}""";

    private CreateRoundDraftHandler Drafting(IPosUnitOfWork unitOfWork, params string[] permissions) =>
        new(_world.Context(permissions), new CreateRoundDraftValidator(), _world.Members, _world.Checks, _world.Analyst,
            _world.DefaultCurrency, _world.Menu, _world.Products, _world.DraftRequests, unitOfWork, _world.Audit,
            new RoundDraftLimits(120, 600, 300), _world.Clock);

    private Task<RoundDraftDto> DraftAsync(Guid checkId, string? text = E5, CancellationToken? cancellationToken = null) =>
        Drafting(_world.UnitOfWork, RestaurantPermissions.TableServe)
            .HandleAsync(new CreateRoundDraftCommand(_world.TenantId, checkId, text), cancellationToken ?? Ct);

    private TableCheck Seed()
    {
        var floor = _world.Floors.Stored.SingleOrDefault() ?? _world.SeedFloor();
        var check = _world.NewCheck(floor.Tables[0]);
        _world.Checks.Stored.Add(check);
        return check;
    }

    private void NothingWasCalledNorRecorded()
    {
        Assert.Empty(_world.Analyst.Asks);
        Assert.Empty(_world.DraftRequests.Stored);
    }

    [Fact]
    public async Task TheDictationTravelsAsTheQuestionAndNowhereElse()
    {
        var check = Seed();

        await DraftAsync(check.Id.Value, $"  {E5}  ");

        var ask = Assert.Single(_world.Analyst.Asks);
        Assert.Equal(E5, ask.Question);
        Assert.DoesNotContain("Me regalas", ask.Instructions, StringComparison.Ordinal);
        Assert.DoesNotContain("Me regalas", ask.InputJson, StringComparison.Ordinal);
        Assert.Equal("restaurant.round.draft", ask.Purpose);
        Assert.Equal(_world.TenantId, ask.TenantId);
    }

    [Fact]
    public async Task EachRejectionComesInOrderAndCallsNobody()
    {
        var check = Seed();
        var closed = _world.NewCheck(_world.Floors.Stored[0].Tables[1]);
        closed.Release(new MemberId(_world.WaiterId), RestaurantWorld.Now);
        _world.Checks.Stored.Add(closed);
        _world.Analyst.Availability = new RestaurantAiAvailability(false, "module_off");

        // Sin permiso, antes que el texto.
        var forbidden = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Drafting(_world.UnitOfWork, RestaurantPermissions.TableRead)
                .HandleAsync(new CreateRoundDraftCommand(_world.TenantId, check.Id.Value, null), Ct));
        Assert.Equal("authorization.denied", forbidden.Code);

        // El texto, antes que la cuenta.
        foreach (var text in new[] { null, "  ", new string('a', 1001) })
        {
            var invalid = await Assert.ThrowsAsync<ValidationException>(() => DraftAsync(Guid.CreateVersion7(), text));
            Assert.Equal("Text", Assert.Single(invalid.Errors.Select(error => error.PropertyName).Distinct()));
        }

        // La membresía, antes que la cuenta.
        _world.Members.Active.Clear();
        var member = await Assert.ThrowsAsync<RequestForbiddenException>(() => DraftAsync(Guid.CreateVersion7()));
        Assert.Equal("authorization.denied", member.Code);
        _world.Members.Active[(_world.SubjectId, _world.TenantId)] = _world.WaiterId;

        var missing = await Assert.ThrowsAsync<ResourceNotFoundException>(() => DraftAsync(Guid.CreateVersion7()));
        Assert.Equal("restaurant.check.not_found", missing.Code);

        // La cuenta cerrada, antes que la IA apagada.
        var released = await Assert.ThrowsAsync<PosDomainException>(() => DraftAsync(closed.Id.Value));
        Assert.Equal("restaurant.check.closed", released.Code);

        var unavailable = await Assert.ThrowsAsync<PosDomainException>(() => DraftAsync(check.Id.Value));
        Assert.Equal("restaurant.ai.unavailable", unavailable.Code);

        NothingWasCalledNorRecorded();
    }

    [Fact]
    public async Task AThousandCharactersPlusOuterSpacesAreValid()
    {
        var check = Seed();
        var text = new string('a', 1000);

        await DraftAsync(check.Id.Value, $"   {text}   ");

        Assert.Equal(text, Assert.Single(_world.Analyst.Asks).Question);
    }

    [Fact]
    public async Task TheMenuIsReadInTheCurrencyOfTheCheckOrElseTheTenantOne()
    {
        var fresh = Seed();
        var inDollars = _world.NewCheck(_world.Floors.Stored[0].Tables[1]);
        inDollars.SendRound(
            new KitchenRoundId(Guid.CreateVersion7()),
            [new CheckItemInput(Guid.CreateVersion7(), Guid.CreateVersion7(), "PLT-1", "Limonada", 1m, 3m, 0, null)],
            "USD", PriceRounding.LegacyFor("USD"), new MemberId(_world.WaiterId), "Laura Gómez", RestaurantWorld.Now);
        _world.Checks.Stored.Add(inDollars);

        await DraftAsync(inDollars.Id.Value);
        await DraftAsync(fresh.Id.Value);

        Assert.Equal([("USD", 5000), ("COP", 5000)], _world.Menu.Reads);
    }

    [Fact]
    public async Task TheMemberLimitRejectsWithoutCalling()
    {
        var check = Seed();
        for (var attempt = 0; attempt < 120; attempt++)
        {
            _world.DraftRequests.Add(RoundDraftRequest.Start(
                Guid.CreateVersion7(), _world.TenantId, check.Id.Value, new MemberId(_world.WaiterId),
                RestaurantWorld.Now.AddMinutes(-30)));
        }

        var error = await Assert.ThrowsAsync<RoundDraftRateLimitedException>(() => DraftAsync(check.Id.Value));

        Assert.Equal("restaurant.ai.rate_limited", error.Code);
        Assert.Equal(TimeSpan.FromMinutes(30), error.RetryAfter);
        Assert.Empty(_world.Analyst.Asks);
        // En su tope ni siquiera se lee el menú.
        Assert.Empty(_world.Menu.Reads);
        Assert.Equal(120, _world.DraftRequests.Stored.Count);
    }

    [Theory]
    [InlineData(RestaurantAiOutcome.Unavailable, "no_provider_key", null, "restaurant.ai.unavailable",
        RoundDraftRequestStatus.Unavailable, "no_provider_key")]
    [InlineData(RestaurantAiOutcome.RateLimited, null, 12, "restaurant.ai.rate_limited",
        RoundDraftRequestStatus.RateLimited, "restaurant.ai.rate_limited")]
    [InlineData(RestaurantAiOutcome.RateLimited, null, null, "restaurant.ai.rate_limited",
        RoundDraftRequestStatus.RateLimited, "restaurant.ai.rate_limited")]
    [InlineData(RestaurantAiOutcome.ProviderFailed, "timeout", null, "restaurant.ai.provider_failed",
        RoundDraftRequestStatus.ProviderFailed, "timeout")]
    [InlineData(RestaurantAiOutcome.InvalidAnswer, null, null, "restaurant.ai.invalid_answer",
        RoundDraftRequestStatus.InvalidAnswer, "restaurant.ai.invalid_answer")]
    [InlineData(RestaurantAiOutcome.Ok, null, null, "restaurant.ai.invalid_answer",
        RoundDraftRequestStatus.InvalidAnswer, "restaurant.ai.invalid_answer")]
    public async Task EachOutcomeHasItsError(
        RestaurantAiOutcome outcome, string? reason, int? retrySeconds, string code, RoundDraftRequestStatus status,
        string errorCode)
    {
        var check = Seed();
        TimeSpan? retryAfter = retrySeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null;
        _world.Analyst.Result = outcome == RestaurantAiOutcome.Ok
            ? FakeRestaurantAiAnalyst.Answer("no es JSON")
            : FakeRestaurantAiAnalyst.Failure(outcome, reason, retryAfter);

        var error = await Record.ExceptionAsync(() => DraftAsync(check.Id.Value));

        switch (outcome)
        {
            case RestaurantAiOutcome.Unavailable:
                Assert.Equal(code, Assert.IsType<PosDomainException>(error).Code);
                break;
            case RestaurantAiOutcome.RateLimited:
                var limited = Assert.IsType<RoundDraftRateLimitedException>(error);
                Assert.Equal(code, limited.Code);
                Assert.Equal("El servicio de IA está ocupado. Intenta de nuevo en un momento.", limited.Message);
                Assert.Equal(TimeSpan.FromSeconds(retrySeconds ?? 30), limited.RetryAfter);
                break;
            default:
                Assert.Equal(code, Assert.IsType<UpstreamServiceException>(error).Code);
                break;
        }

        var request = Assert.Single(_world.DraftRequests.Stored);
        Assert.Equal(status, request.Status);
        Assert.Equal(errorCode, request.ErrorCode);
        Assert.Equal(RestaurantWorld.Now, request.CompletedAt);
        Assert.Equal(11, request.InputTokens);

        // El siguiente intento lo cuenta: con un solo cupo por hora ya no cabe.
        var next = new CreateRoundDraftHandler(
            _world.Context(RestaurantPermissions.TableServe), new CreateRoundDraftValidator(), _world.Members, _world.Checks,
            _world.Analyst, _world.DefaultCurrency, _world.Menu, _world.Products, _world.DraftRequests, _world.UnitOfWork,
            _world.Audit, new RoundDraftLimits(1, 600, 300), _world.Clock);
        await Assert.ThrowsAsync<RoundDraftRateLimitedException>(() =>
            next.HandleAsync(new CreateRoundDraftCommand(_world.TenantId, check.Id.Value, E5), Ct));
    }

    [Fact]
    public async Task AProductTurnedOffDuringTheCallIsUnmatched()
    {
        var check = Seed();
        _world.Analyst.Result = FakeRestaurantAiAnalyst.Answer(OneBurger);
        _world.Analyst.WhileThinking = () => _world.Products.Replace(_burger with { IsActive = false });

        var draft = await DraftAsync(check.Id.Value);

        Assert.Empty(draft.Items);
        Assert.Equal(new RoundDraftUnmatchedDto("hamburguesa", 1m), Assert.Single(draft.Unmatched));
    }

    [Fact]
    public async Task TheCallIsFinishedEvenIfTheClientLeaves()
    {
        var check = Seed();
        using var client = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _world.Analyst.Result = FakeRestaurantAiAnalyst.Answer(OneBurger);
        _world.Analyst.WhileThinking = client.Cancel;

        var draft = await Drafting(new CancellationAwareUnitOfWork(_world.UnitOfWork), RestaurantPermissions.TableServe)
            .HandleAsync(new CreateRoundDraftCommand(_world.TenantId, check.Id.Value, E5), client.Token);

        Assert.Single(draft.Items);
        Assert.False(Assert.Single(_world.Analyst.CallStates).Cancellable);
        var request = Assert.Single(_world.DraftRequests.Stored);
        Assert.Equal(RoundDraftRequestStatus.Ok, request.Status);
        Assert.Equal((11L, 22L), (request.InputTokens, request.OutputTokens));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailureAfterTheAnswerStillRecordsWhatWasSpent(bool recordingFailsToo)
    {
        var check = Seed();
        _world.Analyst.Result = FakeRestaurantAiAnalyst.Answer(OneBurger);
        var failure = new TimeoutException("catalog");
        if (recordingFailsToo)
        {
            // El primer guardado es el del intento; el segundo, el que lo completa.
            _world.UnitOfWork.OnSave.Enqueue(() => null);
            _world.UnitOfWork.OnSave.Enqueue(() => new InvalidOperationException("save"));
        }

        var handler = new CreateRoundDraftHandler(
            _world.Context(RestaurantPermissions.TableServe), new CreateRoundDraftValidator(), _world.Members, _world.Checks,
            _world.Analyst, _world.DefaultCurrency, _world.Menu, new FailingProductLookup(failure), _world.DraftRequests,
            _world.UnitOfWork, _world.Audit, new RoundDraftLimits(120, 600, 300), _world.Clock);

        var thrown = await Assert.ThrowsAsync<TimeoutException>(() =>
            handler.HandleAsync(new CreateRoundDraftCommand(_world.TenantId, check.Id.Value, E5), Ct));

        Assert.Same(failure, thrown);
        if (recordingFailsToo)
        {
            return;
        }

        var request = Assert.Single(_world.DraftRequests.Stored);
        Assert.Equal(RoundDraftRequestStatus.InvalidAnswer, request.Status);
        Assert.Equal((11L, 22L), (request.InputTokens, request.OutputTokens));
        Assert.Equal("restaurant.round.drafted", Assert.Single(_world.Audit.Entries).Action);
    }

    [Fact]
    public async Task TheCallHappensOutsideAnyTransaction()
    {
        var check = Seed();

        await DraftAsync(check.Id.Value);

        var state = Assert.Single(_world.Analyst.CallStates);
        // El intento ya quedó confirmado y el resultado se confirma después.
        Assert.Equal((false, 1), (state.InTransaction, state.Commits));
        Assert.Equal(2, _world.UnitOfWork.Commits);
    }
}

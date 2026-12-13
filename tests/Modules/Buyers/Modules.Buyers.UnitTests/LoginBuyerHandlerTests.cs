using BuildingBlocks.Application;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Buyers.Application;

namespace Modules.Buyers.UnitTests;

public sealed class LoginBuyerHandlerTests
{
    private const string Host = "acme.lulocrm.com";

    /// <summary>Anota los enlaces por correo y, si se le pide, falla.</summary>
    private sealed class RecordingOrderLinker : IBuyerOrderLinker
    {
        public List<(Guid TenantId, Guid AccountId, string Email)> EmailLinks { get; } = [];

        public Exception? Throws { get; set; }

        public List<CancellationToken> Tokens { get; } = [];

        public Task LinkAsync(Guid tenantId, Guid orderId, Guid accountId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> LinkByEmailAsync(
            Guid tenantId, Guid accountId, string normalizedEmail, CancellationToken cancellationToken)
        {
            EmailLinks.Add((tenantId, accountId, normalizedEmail));
            Tokens.Add(cancellationToken);
            return Throws is null ? Task.FromResult(1) : throw Throws;
        }
    }

    private static LoginBuyerHandler Handler(
        BuyersWorld world, IBuyerPasswordHasher hasher, IBuyerOrderLinker linker, IBuyerLoginThrottle? throttle = null) =>
        new(
            new FakeStorefronts(),
            world.Accounts,
            world.Profiles,
            hasher,
            throttle ?? new FakeLoginThrottle(),
            new BuyerSessions(world.Sessions, world.UnitOfWork, world.Clock, world.SessionCache),
            world.UnitOfWork,
            new LoginBuyerBodyValidator(),
            world.Clock,
            linker,
            NullLogger<LoginBuyerHandler>.Instance);

    private static LoginBuyerCommand Login(string email, string password, string? visitorIp = null) =>
        new(Host, visitorIp, new LoginBuyerBody(email, password));

    [Fact]
    public async Task TheAttemptIsReservedForTheEmailAndTheVisitorIp()
    {
        var world = new BuyersWorld();
        var throttle = new FakeLoginThrottle();

        await Assert.ThrowsAsync<RequestUnauthorizedException>(() => Handler(world, new CountingHasher(), new RecordingOrderLinker(), throttle)
            .HandleAsync(Login("Ana@correo.com", "cualquiera", "203.0.113.7"), TestContext.Current.CancellationToken));

        Assert.Equal(("ana@correo.com", "203.0.113.7"), Assert.Single(throttle.Reserved));
    }

    [Fact]
    public async Task ALoginWithoutAVisitorIpIsCountedInTheUnknownBucket()
    {
        var world = new BuyersWorld();
        var throttle = new FakeLoginThrottle();

        await Assert.ThrowsAsync<RequestUnauthorizedException>(() => Handler(world, new CountingHasher(), new RecordingOrderLinker(), throttle)
            .HandleAsync(Login("ana@correo.com", "cualquiera"), TestContext.Current.CancellationToken));

        Assert.Equal(("ana@correo.com", "unknown"), Assert.Single(throttle.Reserved));
    }

    [Fact]
    public async Task ALoginThatNeedsARehashStoresTheNewHash()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var world = new BuyersWorld();
        var account = world.AddVerifiedAccount("ana@correo.com", "old-hash::una-contrasena-larga");
        var handler = Handler(world, new RehashingHasher(), new RecordingOrderLinker());

        var result = await handler.HandleAsync(Login("ana@correo.com", "una-contrasena-larga"), cancellationToken);

        Assert.Equal("new-hash::una-contrasena-larga", account.PasswordHash);
        Assert.Equal(43, result.SessionToken.Length);
        Assert.Single(world.SavedSessions);
    }

    // Spec 2026-11-15 §3.2: después del commit de la sesión, los pedidos de la tienda del tenant con el correo de la cuenta.
    [Fact]
    public async Task LoginLinksTheStoreOrdersOfTheTenantByEmail()
    {
        var world = new BuyersWorld();
        var account = world.AddVerifiedAccount("ana@correo.com", "hash::una-contrasena-larga");
        var linker = new RecordingOrderLinker();

        await Handler(world, new CountingHasher(), linker)
            .HandleAsync(Login(" ANA@correo.com ", "una-contrasena-larga"), TestContext.Current.CancellationToken);

        Assert.Equal((FakeStorefronts.TenantId, account.Id, "ana@correo.com"), Assert.Single(linker.EmailLinks));
        Assert.Single(world.SavedSessions);
    }

    [Fact]
    public async Task LoginSucceedsWhenTheLinkFails()
    {
        var world = new BuyersWorld();
        world.AddVerifiedAccount("ana@correo.com", "hash::una-contrasena-larga");
        var linker = new RecordingOrderLinker { Throws = new InvalidOperationException("quotations down") };

        var result = await Handler(world, new CountingHasher(), linker)
            .HandleAsync(Login("ana@correo.com", "una-contrasena-larga"), TestContext.Current.CancellationToken);

        Assert.Equal(43, result.SessionToken.Length);
        Assert.Equal("ana@correo.com", result.Buyer.Email);
        Assert.Single(linker.EmailLinks);
    }

    // Revisión final: con la sesión ya confirmada, ni el token del request ni una cancelación del enlace hacen fallar el ingreso.
    [Fact]
    public async Task TheLinkRunsWithoutTheRequestTokenAndACancellationDoesNotFailTheLogin()
    {
        var world = new BuyersWorld();
        world.AddVerifiedAccount("ana@correo.com", "hash::una-contrasena-larga");
        var linker = new RecordingOrderLinker { Throws = new OperationCanceledException() };

        var result = await Handler(world, new CountingHasher(), linker)
            .HandleAsync(Login("ana@correo.com", "una-contrasena-larga"), TestContext.Current.CancellationToken);

        Assert.Equal("ana@correo.com", result.Buyer.Email);
        Assert.Equal(CancellationToken.None, Assert.Single(linker.Tokens));
    }

    [Fact]
    public async Task ALockedEmailIsRejectedBeforeThePasswordIsChecked()
    {
        var world = new BuyersWorld();
        world.AddVerifiedAccount("ana@correo.com", "hash::una-contrasena-larga");
        var throttle = new FakeLoginThrottle { LockedFor = TimeSpan.FromMinutes(9) };

        var exception = await Assert.ThrowsAsync<RequestRateLimitedException>(() => Handler(world, new ForbiddenHasher(), new RecordingOrderLinker(), throttle)
            .HandleAsync(Login(" ANA@correo.com ", "una-contrasena-larga"), TestContext.Current.CancellationToken));

        Assert.Equal("store.buyer.login_locked", exception.Code);
        Assert.Equal(TimeSpan.FromMinutes(9), exception.RetryAfter);
        Assert.Empty(world.SavedSessions);
        Assert.Equal("ana@correo.com", Assert.Single(throttle.Reserved).EmailKey);
        Assert.Empty(throttle.ClearedVisitor);
        Assert.Empty(throttle.ClearedAfterReset);
    }

    [Fact]
    public async Task EveryAttemptIsReservedAndAFailureDoesNotClearEvenWhenThereIsNoAccount()
    {
        var world = new BuyersWorld();
        var throttle = new FakeLoginThrottle();

        await Assert.ThrowsAsync<RequestUnauthorizedException>(() => Handler(world, new CountingHasher(), new RecordingOrderLinker(), throttle)
            .HandleAsync(Login("Nadie@correo.com", "cualquiera"), TestContext.Current.CancellationToken));

        Assert.Equal("nadie@correo.com", Assert.Single(throttle.Reserved).EmailKey);
        Assert.Empty(throttle.ClearedVisitor);
        Assert.Empty(throttle.ClearedAfterReset);
    }

    [Fact]
    public async Task ACorrectPasswordClearsOnlyTheVisitorCounter()
    {
        var world = new BuyersWorld();
        world.AddUnverifiedAccount("ana@correo.com", "hash::una-contrasena-larga");
        var throttle = new FakeLoginThrottle();

        // La cuenta sigue sin verificar (403): la contraseña es la correcta y el contador de su IP se limpia igual.
        await Assert.ThrowsAsync<RequestForbiddenException>(() => Handler(world, new CountingHasher(), new RecordingOrderLinker(), throttle)
            .HandleAsync(Login("ana@correo.com", "una-contrasena-larga", "203.0.113.7"), TestContext.Current.CancellationToken));

        Assert.Equal(("ana@correo.com", "203.0.113.7"), Assert.Single(throttle.ClearedVisitor));
        Assert.Empty(throttle.ClearedAfterReset);
    }

    // El correo es la clave del contador (en memoria en el respaldo): sin tope de largo, un atacante la llenaría de basura.
    [Fact]
    public async Task AnEmailLongerThanTheMaximumIs422AndNeverTouchesTheCounter()
    {
        var world = new BuyersWorld();
        var throttle = new FakeLoginThrottle();
        var tooLong = new string('a', Modules.Buyers.Domain.BuyerEmail.MaxLength) + "@correo.com";

        var exception = await Assert.ThrowsAsync<FluentValidation.ValidationException>(
            () => Handler(world, new ForbiddenHasher(), new RecordingOrderLinker(), throttle)
                .HandleAsync(Login(tooLong, "una-contrasena-larga"), TestContext.Current.CancellationToken));

        Assert.Contains(exception.Errors, error => error.PropertyName == nameof(LoginBuyerBody.Email));
        Assert.Empty(throttle.Reserved);
    }

    [Fact]
    public async Task FailedLoginDoesNotLink()
    {
        var world = new BuyersWorld();
        world.AddVerifiedAccount("ana@correo.com", "hash::una-contrasena-larga");
        var linker = new RecordingOrderLinker();

        await Assert.ThrowsAsync<RequestUnauthorizedException>(() => Handler(world, new CountingHasher(), linker)
            .HandleAsync(Login("ana@correo.com", "otra-contrasena-mala"), TestContext.Current.CancellationToken));

        Assert.Empty(linker.EmailLinks);
    }
}

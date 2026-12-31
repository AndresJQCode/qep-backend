using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Qep.Testing;

/// <summary>Un par prestado por <see cref="TestHostPool{TFactory}"/>. Al disponerlo, el par se limpia y vuelve al pool, o se
/// descarta si la limpieza falla.</summary>
internal sealed class PooledLease<TFactory> : IAsyncDisposable
    where TFactory : WebApplicationFactory<Program>
{
    private readonly TestHostPool<TFactory> _pool;
    private readonly bool _heldByClass;
    private TestHostPool<TFactory>.Pair? _pair;

    internal PooledLease(TestHostPool<TFactory> pool, TestHostPool<TFactory>.Pair pair, bool heldByClass)
    {
        _pool = pool;
        _pair = pair;
        _heldByClass = heldByClass;
        ConnectionString = pair.ConnectionString;
        Factory = pair.Factory;
    }

    /// <summary>La cadena de conexion de la base del par.</summary>
    public string ConnectionString { get; }

    public TFactory Factory { get; }

    /// <summary>Un cliente del host del par que la fabrica no guarda (<see cref="UntrackedClients.CreateUntrackedClient"/>). Lo
    /// dispone la prueba.</summary>
    public HttpClient CreateClient() => Factory.CreateUntrackedClient();

    public ValueTask DisposeAsync()
    {
        var pair = Interlocked.Exchange(ref _pair, null);
        return pair is null ? ValueTask.CompletedTask : _pool.ReturnAsync(pair, _heldByClass);
    }
}

internal static class UntrackedClients
{
    /// <summary>
    /// Lo mismo que <c>WebApplicationFactory.CreateClient()</c> con sus <c>ClientOptions</c> (redirecciones, cookies y
    /// <c>BaseAddress</c>), pero sin agregarlo a la lista de la fabrica: esa lista guarda cada cliente hasta que el host se cierra, y
    /// un host del pool vive todo el ensamblado. El cliente lo dispone quien lo crea.
    /// Con <c>UseKestrel</c> no hay <c>TestServer</c>: la petición sale por un socket de verdad.
    /// </summary>
    public static HttpClient CreateUntrackedClient(this WebApplicationFactory<Program> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        // Primero los servicios: arrancan el host, y con Kestrel ahí se fija BaseAddress.
        var server = factory.Services.GetRequiredService<IServer>();
        var options = factory.ClientOptions;
#pragma warning disable CA2000 // El HttpClient se queda con la cadena de handlers y la dispone al disponerse.
        HttpMessageHandler handler = server is TestServer
            ? factory.Server.CreateHandler()
            // Cookies y redirecciones las ponen los handlers de abajo, como con TestServer. La espera larga del 100 Continue evita
            // que una máquina cargada mande el cuerpo antes de que el servidor responda.
            : new SocketsHttpHandler
            {
                UseCookies = false,
                AllowAutoRedirect = false,
                Expect100ContinueTimeout = TimeSpan.FromSeconds(30),
            };
#pragma warning restore CA2000
        if (options.HandleCookies)
        {
            handler = new Microsoft.AspNetCore.Mvc.Testing.Handlers.CookieContainerHandler { InnerHandler = handler };
        }

        if (options.AllowAutoRedirect)
        {
            handler = new Microsoft.AspNetCore.Mvc.Testing.Handlers.RedirectHandler(options.MaxAutomaticRedirections)
            {
                InnerHandler = handler,
            };
        }

#pragma warning disable CA2000 // El HttpClient se queda con la cadena de handlers y la dispone al disponerse.
        return new HttpClient(handler) { BaseAddress = options.BaseAddress };
#pragma warning restore CA2000
    }
}

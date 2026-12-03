using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Qep.Testing;

[assembly: HostingStartup(typeof(RateLimiterRelease.Startup))]

namespace Qep.Testing;

/// <summary>
/// Dispone los limitadores de <c>RateLimitingMiddleware</c> cuando se dispone el host. El middleware arma un
/// <c>PartitionedRateLimiter</c> cuyo temporizador late cada 100 ms hasta que alguien dispone el limitador, y ASP.NET Core nunca
/// lo dispone: en producción es un limitador por proceso, pero en las pruebas cada host dejaba uno. Su particionador captura el
/// middleware, así que el temporizador enraizaba el host entero (pipeline, contenedor, modelos de EF): un volcado a los 9 minutos
/// de la suite de Messaging tenía 84 hosts vivos y 4 GB en gen 2, y cada prueba era más lenta que la anterior. Sólo para pruebas:
/// el recorrido lee campos internos del framework.
///
/// <para><b>Cómo llega a cada host, sin tocar las fábricas.</b> Este archivo se enlaza a todo <c>*.IntegrationTests</c>
/// (<c>tests/Directory.Build.props</c>) y declara un hosting startup del ensamblado de pruebas; el inicializador del módulo lo
/// agrega a <c>ASPNETCORE_HOSTINGSTARTUPASSEMBLIES</c> antes de que corra cualquier prueba, y <c>WebApplicationBuilder</c> lo
/// ejecuta en cada host que arma, el del <c>Program</c> de cualquier <c>WebApplicationFactory</c> incluido.</para>
///
/// <para><b>Por qué no es un <c>IHostedService</c>.</b> Los hosts del pool (<c>tests/Shared/TestHostPool</c>) y varias fábricas
/// quitan todos los <c>IHostedService</c> con <c>RemoveAll</c>, y un servicio quitado no libera nada. Es un singleton que el
/// contenedor dispone al disponerse el host: lo crea el propio host al armar el pipeline (es un <c>IStartupFilter</c>) y el
/// <c>Dispose</c> del contenedor lo alcanza aunque el host no corra ningún <c>IHostedService</c>. En el pool eso pasa al cerrar
/// el par (sobrante, descarte o fin del ensamblado); mientras el par vive, su host también, y el limitador con él.</para>
/// </summary>
internal sealed class RateLimiterRelease(IServiceProvider services) : IStartupFilter, IAsyncDisposable, IDisposable
{
    private const string MiddlewareTypeName = "Microsoft.AspNetCore.RateLimiting.RateLimitingMiddleware";

    // The pipeline is a chain of middleware instances and closures linked by these fields: the hosting wrappers keep the
    // application in "_application", middlewares keep their successor in "_next" and the Use(...) closures in "next".
    private static readonly HashSet<string> ChainFields = ["_application", "_next", "next"];

    // Se mira al crearse, no al disponerse: para entonces el contenedor ya está disponiéndose y no resuelve nada.
    private readonly bool _rateLimited = services.GetService<IConfigureOptions<RateLimiterOptions>>() is not null;

    private RequestDelegate? _pipeline;
    private int _disposed;

    // Antes que cualquier prueba arme un host: el hosting startup se lee de la configuración al crear el WebApplicationBuilder.
    [ModuleInitializer]
#pragma warning disable CA2255 // El ensamblado de pruebas es el ejecutable; el inicializador es el único punto común a todas las fábricas.
    internal static void RegisterHostingStartup()
#pragma warning restore CA2255
    {
        const string Variable = "ASPNETCORE_HOSTINGSTARTUPASSEMBLIES";
        var assembly = typeof(RateLimiterRelease).Assembly.GetName().Name!;
        var current = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrEmpty(current))
        {
            Environment.SetEnvironmentVariable(Variable, assembly);
        }
        else if (!current.Split(';', StringSplitOptions.TrimEntries).Contains(assembly, StringComparer.Ordinal))
        {
            Environment.SetEnvironmentVariable(Variable, $"{current};{assembly}");
        }
    }

    // Primer eslabón del pipeline: guarda el resto, ya armado, sin envolverlo (ningún costo por petición).
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(rest =>
        {
            _pipeline = rest;
            return rest;
        });
        next(app);
    };

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        var pipeline = Interlocked.Exchange(ref _pipeline, null);
        if (pipeline is null)
        {
            // El host nunca armó su pipeline (no arrancó): no hay middleware ni limitador.
            return;
        }

        var middlewares = FindMiddlewares(pipeline);
        // Loud on purpose: if a framework update renames what the walk follows, the leak would come back without a trace. Only for
        // a host that registered the rate limiter: one without it has nothing to release.
        if (middlewares.Count == 0 && _rateLimited)
        {
            throw new InvalidOperationException(
                $"{MiddlewareTypeName} was not found in the started pipeline; see {nameof(RateLimiterRelease)}.");
        }

        foreach (var middleware in middlewares)
        {
            foreach (var field in middleware.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
            {
                if (field.GetValue(middleware) is IAsyncDisposable limiter)
                {
                    await limiter.DisposeAsync();
                }
            }
        }
    }

    private static List<object> FindMiddlewares(object root)
    {
        var found = new List<object>();
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<object>();
        pending.Push(root);
        while (pending.Count > 0 && visited.Count < 10_000)
        {
            var current = pending.Pop();
            if (!visited.Add(current))
            {
                continue;
            }

            if (current is Delegate handler)
            {
                if (handler.Target is { } target)
                {
                    pending.Push(target);
                }

                continue;
            }

            if (current.GetType().FullName == MiddlewareTypeName)
            {
                found.Add(current);
            }

            // A closure holds whatever it captured: UseMiddleware's binder keeps the middleware instance in one.
            var closure = current.GetType().Name.Contains("<>c__DisplayClass", StringComparison.Ordinal);
            for (var type = current.GetType(); type is not null && type != typeof(object); type = type.BaseType)
            {
                foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (!field.FieldType.IsValueType
                        && (closure || ChainFields.Contains(field.Name) || typeof(Delegate).IsAssignableFrom(field.FieldType))
                        && field.GetValue(current) is { } next)
                    {
                        pending.Push(next);
                    }
                }
            }
        }

        return found;
    }

    /// <summary>El hosting startup del ensamblado de pruebas: registra la liberación en cada host.</summary>
    internal sealed class Startup : IHostingStartup
    {
        public void Configure(IWebHostBuilder builder) =>
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, RateLimiterRelease>());
    }
}

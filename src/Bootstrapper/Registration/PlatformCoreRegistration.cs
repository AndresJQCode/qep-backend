using Bootstrapper.ApiKeys;
using Bootstrapper.Authentication;
using Bootstrapper.Copilot;
using Bootstrapper.Deployment;
using Bootstrapper.Messaging;
using Bootstrapper.Realtime;
using Bootstrapper.Seeding;
using Bootstrapper.Valkey;
using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Modules.ApiAccess.Application;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del núcleo de la plataforma que no es de ningún módulo: el contexto de ejecución, el optimizador de imágenes, la API externa, Valkey, el despachador, las semillas, las exportaciones, el despliegue y la observabilidad.
/// </summary>
internal static class PlatformCoreRegistration
{
    /// <summary>El núcleo de la plataforma que no es de ningún módulo: el contexto de ejecución, el reloj, el optimizador de imágenes, la API externa, Valkey y el despachador. Va primero: lo que sigue lo usa.</summary>
    internal static IServiceCollection AddPlatformCore(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<IClaimsTransformation, ExternalClaimsTransformation>();
        services.AddScoped<IClock, BuildingBlocks.Infrastructure.SystemClock>();
        // Spec 2026-12-03, R0: el motor de optimización de imágenes que comparten Storage y Mensajería. Singleton: su tope de
        // optimizaciones simultáneas es por proceso.
        // Imaging:OptimizationTimeout (un TimeSpan, "00:00:30") cambia el tope de tiempo de cada optimización; sin él, 30 s.
        var imageOptimizationTimeout = configuration.GetValue<TimeSpan?>("Imaging:OptimizationTimeout")
            ?? BuildingBlocks.Infrastructure.Imaging.ImageSharpImageOptimizer.DefaultTimeout;
        services.AddSingleton<BuildingBlocks.Application.Imaging.IImageOptimizer>(
            _ => new BuildingBlocks.Infrastructure.Imaging.ImageSharpImageOptimizer(imageOptimizationTimeout));
        // Spec 2026-12-11: el único cliente de qcode-pdf (Cotizaciones, Soporte, Compras y Bodegas). Cliente nombrado por IHttpClientFactory,
        // sin redirecciones (la clave viaja en X-Api-Key) y sin los loggers de HttpClient (escriben cabeceras); el tope de tiempo lo
        // pone cada llamada, con el de cada módulo.
        services.AddHttpClient(
                BuildingBlocks.Infrastructure.Pdf.QCodePdfClient.HttpClientName,
                BuildingBlocks.Infrastructure.Pdf.QCodePdfClient.ConfigureClient)
            .ConfigurePrimaryHttpMessageHandler(() => BuildingBlocks.Infrastructure.Pdf.QCodePdfClient.CreatePrimaryHandler())
            .RemoveAllLoggers();
        services.AddSingleton<BuildingBlocks.Application.Pdf.IQCodePdfClient, BuildingBlocks.Infrastructure.Pdf.QCodePdfClient>();
        // Plan fase 2, C2.4: el de los claims del request, salvo en un scope del ejecutor del copiloto, que trae el del miembro.
        services.AddQepExecutionContext();
        // API externa (spec 2026-10-30 §4.3): los handlers externos leen a quien llama de este puerto, no de IExecutionContext.
        services.AddScoped<IApiCaller, HttpApiCaller>();
        services.AddScoped<IExternalCallNotes, HttpExternalCallNotes>();
        // Límites de la API externa (spec 2026-10-30 §6.1): todo tiene valor por defecto y no hay
        // configuración nueva en Backend-prod, pero un 0 o un negativo tumba el arranque (ApiAccessOptionsValidator). El limitador por clave es singleton: el estado de las ventanas vive en él.
        services.AddOptions<ApiAccessOptions>()
            .Bind(configuration.GetSection(ApiAccessOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<ApiAccessOptions>, ApiAccessOptionsValidator>();
        // Sus particiones salen de SharedRateLimitPartitions, que registra AddQepValkey: en memoria o en Valkey según
        // Valkey:Areas:RateLimiting (spec 2026-11-13, D-3).
        services.AddSingleton<ApiKeyRateLimiter>();
        // Valkey (spec 2026-11-13, D-1): cliente, opciones, métricas, gateway, presencia y fábrica de limitadores.
        services.AddQepValkey(configuration);
        services.AddScoped<IRequestDispatcher, RequestDispatcher>();
        return services;
    }

    /// <summary>Las fuentes y los gauges de profundidad de las colas, el muestreador y el registro de llamadas a la API externa: observabilidad que lee tablas de varios módulos por nombre.</summary>
    internal static IServiceCollection AddPlatformCoreQueueMetrics(this IServiceCollection services)
    {
        // Observabilidad fase 2: profundidad y edad de las seis colas, para el muestreador (SQL crudo por nombre).
        services.AddScoped<Observability.IQueueMetricsSource, Observability.QueueMetricsSource>();
        // El muestreador y sus gauges son singleton; IClock está registrado scoped, así que los gauges llevan su propio reloj (SystemClock
        // no guarda estado) y el IMeterFactory es el del host, el mismo que lee el exportador.
        services.AddSingleton(provider => new Observability.QueueGauges(
            provider.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>(), new BuildingBlocks.Infrastructure.SystemClock()));
        // Spec 2026-11-16: la hora del último webhook de Meta, en la misma vuelta del muestreador.
        services.AddScoped<Observability.IWebhookArrivalSource, Observability.WebhookArrivalSource>();
        services.AddSingleton(provider => new Observability.WebhookArrivalGauge(
            provider.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>(), new BuildingBlocks.Infrastructure.SystemClock()));
        services.AddHostedService<Observability.QueueSamplerWorker>();

        // Registro de llamadas a la API externa: el middleware encola y el escritor inserta, para que la base no demore una respuesta.
        services.AddSingleton<ExternalApiCallLogChannel>();
        services.AddHostedService<ExternalApiCallLogWriter>();
        return services;
    }

    /// <summary>El tiempo real de la aplicación (hub, presencia y avisos), que los adaptadores de Soporte y Mensajería usan.</summary>
    internal static IServiceCollection AddPlatformCoreRealtime(this IServiceCollection services)
    {
        services.AddAppRealtime();
        return services;
    }

    /// <summary>La semilla de arranque del ambiente desplegado (apagada por defecto) y la carga sintética de la exportación.</summary>
    internal static IServiceCollection AddPlatformCoreSeeding(this IServiceCollection services, IConfiguration configuration)
    {
        // La semilla de arranque del ambiente desplegado (ver SeedOptions): apagada por
        // defecto, y ValidateOnStart la revisa antes de aceptar tráfico, mismo criterio que el
        // resto de las opciones que fallan rápido al arrancar.
        services.AddOptions<SeedOptions>()
            .Bind(configuration.GetSection(SeedOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<SeedOptions>, SeedOptionsValidator>();

        // La carga sintética de la exportación (spec 2026-09-13): no hace nada con
        // Seed:ExportLoad:Quotations en 0, que es el default.
        services.AddHostedService<ExportLoadSeedWorker>();
        return services;
    }

    /// <summary>Los sondeos de referencias de usuario, uno por módulo que guarda ids de usuario. Son del puerto de BuildingBlocks, así que van juntos y en este orden: es el de la colección IUserReferenceProbe.</summary>
    internal static IServiceCollection AddPlatformCoreUserReferenceProbes(this IServiceCollection services)
    {
        services.AddScoped<IUserReferenceProbe, ServiceContractsUserReferenceProbe>();
        services.AddScoped<IUserReferenceProbe, LoansUserReferenceProbe>();
        services.AddScoped<IUserReferenceProbe, HrUserReferenceProbe>();
        services.AddScoped<IUserReferenceProbe, PurchasesUserReferenceProbe>();
        services.AddScoped<IUserReferenceProbe, SupportUserReferenceProbe>();
        return services;
    }

    /// <summary>La identidad del build y del despliegue: la registra como singleton y la devuelve, porque OpenTelemetry necesita el valor al registrarse.</summary>
    internal static DeploymentInfo AddPlatformDeployment(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        // La identidad del build (spec 2026-10-14): llega por configuración, no compilada, y no es
        // obligatoria. Se construye acá y no por el patrón de options porque OpenTelemetry necesita
        // el valor al registrarse, no al resolverse — y porque con Get<T> una sección ausente es
        // simplemente un objeto vacío, que es exactamente lo que corre en local.
        var deployment = new DeploymentInfo(
            configuration.GetSection(DeploymentOptions.SectionName).Get<DeploymentOptions>()
                ?? new DeploymentOptions(),
            environment);
        services.AddSingleton(deployment);
        return deployment;
    }
}

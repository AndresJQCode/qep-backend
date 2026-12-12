using Bootstrapper.ApiKeys;
using Bootstrapper.Authentication;
using Bootstrapper.Copilot;
using Bootstrapper.Messaging;
using Bootstrapper.Valkey;
using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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
}

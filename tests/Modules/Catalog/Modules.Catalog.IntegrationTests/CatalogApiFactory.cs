using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Modules.Catalog.IntegrationTests;

/// <summary>
/// El host con la configuración por defecto de las pruebas de Catalog: el de los pares del pool (<see cref="CatalogTestPool"/>)
/// y el de las pruebas que siguen con host propio sin pedir otra configuración. Cada archivo traía su propia copia; las 30 que eran
/// iguales ahora usan ésta con <c>using QepApiFactory = …CatalogApiFactory;</c>, y el pool necesita un solo tipo de fábrica.
///
/// <para><b>Bucket público configurado.</b> Siete archivos (imágenes, galería, variantes vendibles, borrado de productos, filtro
/// por categoría) configuraban además <c>Storage:R2:PublicBucket</c> y <c>PublicBaseUrl</c>; los otros veintitrés no. Ésta los
/// trae siempre: sin un archivo publicado (<c>PublicStorageKey</c>), ninguna lectura cambia (<c>ProductImageLookup</c>,
/// <c>StoreFileLookup</c>), y publicar sin bucket sólo da <c>storage.public.not_configured</c>, que ninguna prueba de esos
/// veintitrés pide (revisado el 2026-11-30).</para>
/// </summary>
/// <param name="hostedServices">
/// Con <c>false</c> el host no registra ningún <c>IHostedService</c> (los workers de fondo). Es como arrancan los hosts del pool:
/// con dieciséis hosts vivos, los workers de todos consultaban el mismo Postgres sin que ninguna prueba los pidiera.
/// </param>
internal sealed class CatalogApiFactory(string connectionString, bool hostedServices = true) : WebApplicationFactory<Program>
{
    /// <summary>La URL base del bucket público de las pruebas: la que arman las URLs públicas de las imágenes.</summary>
    internal const string PublicBaseUrl = "https://cdn.qep.test";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:QepDatabase", connectionString);
        // Pinned, never inherited: the developer's user-secrets may turn the seed on.
        builder.UseSetting("Seed:Enabled", "false");
        builder.UseSetting("OpenTelemetry:Endpoint", string.Empty);
        builder.UseSetting("Storage:R2:AccountId", "test-account");
        builder.UseSetting("Storage:R2:AccessKeyId", "test-access-key");
        builder.UseSetting("Storage:R2:SecretAccessKey", "test-secret");
        builder.UseSetting("Storage:R2:Bucket", "test-bucket");
        builder.UseSetting("Storage:R2:PublicBucket", "test-public-bucket");
        builder.UseSetting("Storage:R2:PublicBaseUrl", PublicBaseUrl);
        // Fijado, nunca heredado de appsettings.json. SDD-CT-17.
        builder.UseSetting("Notifications:EmailProvider", "log");
        builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
        builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
        builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
        builder.UseSetting("Quotations:PaymentProofs:PublicLinks", "false");

        if (!hostedServices)
        {
            builder.ConfigureTestServices(services => services.RemoveAll<IHostedService>());
        }
    }
}

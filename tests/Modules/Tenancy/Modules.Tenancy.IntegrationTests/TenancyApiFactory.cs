using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// El host con la configuración por defecto de las pruebas de Tenancy: el de los pares del pool (<see cref="TenancyTestPool"/>)
/// y el de las pruebas que siguen con host propio sin pedir otra configuración. Cada archivo traía su propia copia; las que eran
/// iguales ahora usan ésta con un alias (<c>using QepApiFactory = …TenancyApiFactory;</c>, o el nombre que tenía en el archivo),
/// y el pool necesita un solo tipo de fábrica.
///
/// <para><b>Registro público prendido.</b> Tres de esos archivos fijaban además <c>Registration:PublicTenantSignupEnabled=true</c>;
/// los otros no lo fijaban y lo heredaban de <c>appsettings.json</c>, que ya dice <c>true</c>. Fijarlo acá sólo quita la dependencia de
/// los user-secrets de quien corre las pruebas, como el resto de los valores.</para>
/// </summary>
/// <param name="hostedServices">
/// Con <c>false</c> el host no registra ningún <c>IHostedService</c> (los workers de fondo). Es como arrancan los hosts del pool:
/// con dieciséis hosts vivos, los workers de todos consultaban el mismo Postgres sin que ninguna prueba los pidiera.
/// </param>
internal sealed class TenancyApiFactory(string connectionString, bool hostedServices = true) : WebApplicationFactory<Program>
{
    /// <summary>La cadena de la base del host (la leen las pruebas que consultan por SQL).</summary>
    public string ConnectionString => connectionString;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:QepDatabase", connectionString);
        // Pinned, never inherited: with Seed:Enabled=true in the developer's user-secrets the host seeds the development and
        // operator tenants.
        builder.UseSetting("Seed:Enabled", "false");
        builder.UseSetting("OpenTelemetry:Endpoint", string.Empty);
        builder.UseSetting("Storage:R2:AccountId", "test-account");
        builder.UseSetting("Storage:R2:AccessKeyId", "test-access-key");
        builder.UseSetting("Storage:R2:SecretAccessKey", "test-secret");
        builder.UseSetting("Storage:R2:Bucket", "test-bucket");
        // Fijado, no heredado: appsettings.json lleva el proveedor con el que se despliega el producto, y con "infobip" sin sus
        // claves NotificationsOptionsValidator falla al arrancar. El canal de log es el default de desarrollo (SDD-CT-03).
        // SDD-CT-17.
        builder.UseSetting("Notifications:EmailProvider", "log");
        builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
        builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
        builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
        builder.UseSetting("Quotations:PaymentProofs:PublicLinks", "false");
        builder.UseSetting("Registration:PublicTenantSignupEnabled", "true");

        if (!hostedServices)
        {
            builder.ConfigureTestServices(services => services.RemoveAll<IHostedService>());
        }
    }
}

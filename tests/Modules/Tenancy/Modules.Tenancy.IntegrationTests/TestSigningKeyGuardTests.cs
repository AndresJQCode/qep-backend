using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Modules.Tenancy.IntegrationTests;

// Authentication:TestSigningKey es la escotilla de las pruebas de auth real: con valor, el bearer de Google valida con esa
// clave simétrica en vez del discovery de Google, y quien la tenga se emite un id token válido. Fuera de Development e
// IntegrationTests (los entornos de las fábricas que la fijan) el host se niega a arrancar, como con el stub de auth
// (AuthenticationStubGuardTests).
public sealed class TestSigningKeyGuardTests
{
    // 32 bytes en base64, la forma que espera la escotilla.
    private const string SigningKey = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("Local")]
    public void TheTestSigningKeyCannotStartOutsideTheTestEnvironments(string environment)
    {
        using var factory = new SigningKeyFactory(environment);

        var exception = Assert.Throws<InvalidOperationException>(() => factory.Server);
        Assert.Contains("Authentication:TestSigningKey", exception.Message, StringComparison.Ordinal);
        Assert.Contains(environment, exception.Message, StringComparison.Ordinal);
    }

    private sealed class SigningKeyFactory(string environment) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(environment);
            // Apagado, no heredado: con el stub encendido fuera de Development tropezaría antes con su propia guarda.
            builder.UseSetting("Authentication:UseDevelopmentStub", "false");
            builder.UseSetting("Authentication:Audience", "test-audience");
            builder.UseSetting("Authentication:TestSigningKey", SigningKey);
            // No se llega a un Postgres/R2 real: la guarda tira excepción durante el registro de servicios, antes de tocar
            // la base o el cliente de storage. Estos valores sólo evitan que salte antes otra verificación de arranque.
            builder.UseSetting(
                "ConnectionStrings:QepDatabase",
                "Host=localhost;Port=5432;Database=test;Username=test;Password=test");
            // Pinned, never inherited: the developer's user-secrets may turn the seed on.
            builder.UseSetting("Seed:Enabled", "false");
            builder.UseSetting("OpenTelemetry:Endpoint", string.Empty);
            builder.UseSetting("Storage:R2:AccountId", "test-account");
            builder.UseSetting("Storage:R2:AccessKeyId", "test-access-key");
            builder.UseSetting("Storage:R2:SecretAccessKey", "test-secret");
            builder.UseSetting("Storage:R2:Bucket", "test-bucket");
            builder.UseSetting("Notifications:EmailProvider", "log");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
            builder.UseSetting("Quotations:PaymentProofs:PublicLinks", "false");
        }
    }
}

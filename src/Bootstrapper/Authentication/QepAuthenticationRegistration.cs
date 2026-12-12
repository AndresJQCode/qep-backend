using Bootstrapper.ApiKeys;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Modules.Quotations.Application;
using Modules.Tenancy.Application;

namespace Bootstrapper.Authentication;

/// <summary>
/// Registro de la autenticación del composition root (esquemas, stub de desarrollo, sesión por cookie y la clave de API de la API externa).
/// Lo llama <c>QepServiceCollectionExtensions.AddQepPlatform</c> una sola vez, justo antes de las políticas de autorización.
/// </summary>
internal static class QepAuthenticationRegistration
{
    // Devuelve el nombre del esquema por defecto que registró, para que la política de respaldo de AddAuthorization lo reutilice.
    internal static string AddQepAuthentication(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        var useDevelopmentStub = QepAuthenticationMode.UseDevelopmentStub(configuration, environment);

        // Fail-closed duro (ADR 0001, ítem requerido #2): el stub confía en los headers que
        // manda el llamador como identidad y permisos auto-declarados, así que tiene que ser
        // imposible habilitarlo fuera de Development, incluso con un override explícito de
        // configuración. Negarse a arrancar es mejor que caer en silencio al proveedor real,
        // que taparía la mala configuración en vez de exponerla.
        if (useDevelopmentStub && !environment.IsDevelopment())
        {
            throw new InvalidOperationException(
                $"Authentication:UseDevelopmentStub cannot be enabled outside the " +
                $"Development environment (current environment: '{environment.EnvironmentName}'). " +
                "See docs/decisions/0001-development-auth-stub.md.");
        }

        // Guarda gemela de la del stub: con Authentication:TestSigningKey puesta, el bearer de Google valida con esa clave
        // simétrica en vez del discovery de Google, y quien la tenga se emite un id token válido. Sólo las fábricas de las
        // pruebas la fijan, en Development o en IntegrationTests; en cualquier otro entorno el host no arranca. Va antes de
        // bifurcar por stub/real: falla también si alguien la pone con el stub encendido. Se permite por lista y no se niega
        // sólo Production, para que un Staging real no quede abierto.
        var testSigningKey = configuration["Authentication:TestSigningKey"];
        if (!string.IsNullOrEmpty(testSigningKey)
            && !environment.IsDevelopment()
            && !environment.IsEnvironment(QepAuthenticationMode.IntegrationTestsEnvironment))
        {
            throw new InvalidOperationException(
                $"Authentication:TestSigningKey cannot be set outside the Development and " +
                $"{QepAuthenticationMode.IntegrationTestsEnvironment} environments " +
                $"(current environment: '{environment.EnvironmentName}').");
        }

        if (useDevelopmentStub)
        {
            services
                .AddAuthentication(DevelopmentAuthenticationHandler.AuthenticationSchemeName)
                .AddScheme<AuthenticationSchemeOptions, DevelopmentAuthenticationHandler>(
                    DevelopmentAuthenticationHandler.AuthenticationSchemeName,
                    _ => { })
                .AddApiKeyScheme();
            return DevelopmentAuthenticationHandler.AuthenticationSchemeName;
        }

        // Validación como resource server del JWT del proveedor externo (ADR 0014/0015,
        // línea base de implementación). Google es el primer proveedor; su client id es
        // la audiencia. Una configuración Authority/Audience explícita y no vacía pisa los
        // valores por defecto de Google.
        var authority = Coalesce(
            configuration["Authentication:Authority"],
            "https://accounts.google.com");
        var audience = Coalesce(
            configuration["Authentication:Audience"],
            configuration["Authentication:Google:ClientId"])
            ?? throw new InvalidOperationException(
                "Authentication:Audience or Authentication:Google:ClientId is required outside Development.");

        // El esquema por defecto es la cookie de sesión — es contra lo que autentica todo
        // endpoint salvo POST /auth/session. "GoogleBearer" está registrado pero
        // deliberadamente NO es el default y NO es alcanzable por ningún fallback que
        // olfatee headers: sólo lo pide explícitamente la política de autorización propia
        // de /auth/session (ver AuthSessionEndpoints). Un id token de Google todavía válido
        // nunca debe servir para autenticar otro endpoint, o eso saltaría la revocación de
        // sesión (suspender un tenant / quitar un miembro revoca la fila de sesión, no el
        // token de Google subyacente, que vive ~1h).
        services
            .AddAuthentication(SessionCookieAuthenticationHandler.AuthenticationSchemeName)
            .AddScheme<AuthenticationSchemeOptions, SessionCookieAuthenticationHandler>(
                SessionCookieAuthenticationHandler.AuthenticationSchemeName,
                _ => { })
            .AddJwtBearer("GoogleBearer", options =>
            {
                options.Audience = audience;
                // Mantener intactos los nombres de claim del proveedor (sub, email, email_verified)
                // para que el endpoint /auth/session pueda leerlos directo.
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    NameClaimType = "sub",
                    RoleClaimType = "role",
                    ValidIssuer = authority,
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true
                };

                // Escotilla sólo para pruebas (nunca se setea fuera de las de integración): una
                // clave de firma simétrica deja que las pruebas se auto-emitan un JWT con forma
                // de Google sin pegarle al endpoint de discovery OIDC real de Google. Los
                // despliegues reales nunca setean Authentication:TestSigningKey, así que Authority
                // queda cableada al documento de discovery de Google como antes. La guarda del
                // inicio de este método hace que el host no arranque con la clave fuera de
                // Development e IntegrationTests.
                if (string.IsNullOrEmpty(testSigningKey))
                {
                    options.Authority = authority;
                }
                else
                {
                    options.TokenValidationParameters.IssuerSigningKey =
                        new SymmetricSecurityKey(Convert.FromBase64String(testSigningKey));
                }
            })
            .AddApiKeyScheme();
        return SessionCookieAuthenticationHandler.AuthenticationSchemeName;
    }

    // El esquema de la API externa (spec 2026-10-30 §4.3) se registra en las dos ramas de AddQepAuthentication, con stub y sin él: si
    // quedara solo en la real, la API externa no existiría en local. No es el esquema por defecto en ninguna: solo lo piden las
    // rutas de /api/v1/external, y por eso la cookie no entra allí ni X-Api-Key en las rutas internas.
    private static AuthenticationBuilder AddApiKeyScheme(this AuthenticationBuilder builder) =>
        builder.AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(
            ApiKeyDefaults.AuthenticationScheme,
            _ => { });

    // Devuelve el primer valor no vacío, tratando como ausente la configuración que sólo
    // tiene espacios (por ejemplo el placeholder "" de appsettings.json).
    private static string? Coalesce(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
}

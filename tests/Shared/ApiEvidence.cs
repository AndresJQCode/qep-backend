using System.Text.Json;

namespace Qep.Testing;

/// <summary>
/// Deja el intercambio petición/respuesta de una prueba de API como evidencia de la tarjeta, con el contrato del plugin
/// <c>qcode-dev-ai</c> (<c>docs/evidencia.md</c>): <c>{ prueba, peticion, respuesta }</c> en
/// <c>&lt;raíz del worktree&gt;/TestResults/evidencia/&lt;nombre&gt;.json</c>. Se enlaza a todo proyecto <c>*.IntegrationTests</c> desde <c>tests/Directory.Build.props</c>.
///
/// **Sólo datos de seed del harness, y sólo cabeceras de contrato.** De la petición se copian únicamente <c>If-Match</c> y
/// <c>X-Qep-Client</c>, y de la respuesta <c>Content-Type</c>, <c>ETag</c> y <c>Location</c>: las cabeceras del stub de autenticación (<c>X-Subject-Id</c>, <c>X-Tenant-Id</c>, <c>X-Permissions</c>)
/// nunca van al archivo.
/// </summary>
internal static class ApiEvidence
{
    private static readonly string[] RequestHeaders = ["If-Match", "X-Qep-Client"];

    // Lista permitida también en la respuesta: nunca Set-Cookie ni cabeceras de auth o CSRF.
    private static readonly string[] ResponseHeaders = ["Content-Type", "ETag", "Location"];

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static async Task WriteAsync(
        string name, HttpRequestMessage request, object? requestBody, HttpResponseMessage response)
    {
        var requestHeaders = new Dictionary<string, string>();
        foreach (var header in RequestHeaders)
        {
            if (request.Headers.TryGetValues(header, out var values))
            {
                requestHeaders[header] = string.Join(", ", values);
            }
        }

        var responseHeaders = response.Headers
            .Concat(response.Content.Headers)
            .Where(header => ResponseHeaders.Contains(header.Key, StringComparer.OrdinalIgnoreCase))
            .ToDictionary(header => header.Key, header => string.Join(", ", header.Value));

        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        // Una descarga (el archivo plano del banco, `text/plain`) no es JSON: va como texto.
        var isJson = response.Content.Headers.ContentType?.MediaType is "application/json" or "application/problem+json";
        object? responseBody = text.Length == 0 ? null : isJson ? JsonSerializer.Deserialize<JsonElement>(text) : text;

        var evidence = new
        {
            prueba = Path.GetFileNameWithoutExtension(name),
            peticion = new
            {
                metodo = request.Method.Method,
                ruta = request.RequestUri?.ToString(),
                cabeceras = requestHeaders,
                cuerpo = requestBody,
            },
            respuesta = new
            {
                status = (int)response.StatusCode,
                cabeceras = responseHeaders,
                cuerpo = responseBody,
            },
        };

        var folder = Path.Combine(RepositoryRoot(), "TestResults", "evidencia");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(
            Path.Combine(folder, name),
            JsonSerializer.Serialize(evidence, Json),
            TestContext.Current.CancellationToken);
    }

    // Bajo dotnet test el directorio de trabajo es bin/Debug/<framework>: la raíz es la carpeta con Backend.slnx.
    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Backend.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException($"Backend.slnx was not found walking up from {AppContext.BaseDirectory}.");
    }
}

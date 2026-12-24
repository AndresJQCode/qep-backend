using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Invoicing.Infrastructure.Batches;
using Qep.Testing;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// Lo que comparten las pruebas por HTTP: el mundo, el cliente que llama (con su evidencia en <c>.json</c>) y una pasada del worker de las
/// tandas con el reloj de la prueba. <paramref name="AssertNeutral"/> es lo que cada respuesta tiene que cumplir sobre nombrar al Proveedor de
/// facturación; <c>null</c> no comprueba nada.
/// </summary>
internal record InvoicingHttpSetup(
    InvoicingWorld World, HttpClient Client, TimeProvider WorkerTime, Func<HttpResponseMessage, Task>? AssertNeutral) : IAsyncDisposable
{
    public string Batches(string tail = "") => $"/api/v1/tenants/{World.TenantId}/invoicing/batches{tail}";

    public async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(
        HttpMethod method, string path, object? body = null, string? evidence = null)
    {
        var ct = TestContext.Current.CancellationToken;
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await Client.SendAsync(request, ct);
        if (evidence is not null)
        {
            await ApiEvidence.WriteAsync(evidence, request, body, response);
        }

        if (AssertNeutral is not null)
        {
            await AssertNeutral(response);
        }

        var text = await response.Content.ReadAsStringAsync(ct);
        return (response.StatusCode, text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text));
    }

    public async Task<JsonElement> OkAsync(HttpMethod method, string path, object? body = null, string? evidence = null)
    {
        var response = await SendAsync(method, path, body, evidence);
        Assert.True(response.Status == HttpStatusCode.OK, $"{(int)response.Status}: {response.Body}");
        return response.Body;
    }

    public async Task DrainAsync()
    {
        var worker = ActivatorUtilities.CreateInstance<InvoiceBatchWorker>(World.Factory.Services, WorkerTime);
        await worker.DrainAsync(TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await World.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}

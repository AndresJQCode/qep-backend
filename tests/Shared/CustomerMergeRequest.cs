using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Qep.Testing;

/// <summary>La fusión de clientes real (<c>GET …/merge-preview</c> y <c>POST …/merge</c>) para las pruebas de carreras: la fusión de
/// verdad toma el candado exclusivo y mueve las referencias, cosa que un <c>UPDATE</c> a mano no hace.</summary>
internal static class CustomerMergeRequest
{
    /// <summary>Pide la vista previa, toma la versión del que queda y manda la fusión sin esperarla: devuelve la petición en curso, para
    /// ponerla en cola detrás del candado con <see cref="AdvisoryLockQueue.WaitAsync"/>. El cliente necesita <c>customer:read</c> y
    /// <c>customer:merge</c>.</summary>
    public static async Task<Task<HttpResponseMessage>> SendAsync(HttpClient client, Guid tenantId, Guid survivor, Guid merged)
    {
        var customersUrl = $"/api/v1/tenants/{tenantId}/customers/{survivor}";
        using var preview = await client.GetAsync(
            $"{customersUrl}/merge-preview?mergedCustomerIds={merged}", TestContext.Current.CancellationToken);
        var previewBody = await preview.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(preview.StatusCode == HttpStatusCode.OK, $"{(int)preview.StatusCode}: {previewBody}");
        var version = JsonDocument.Parse(previewBody).RootElement.GetProperty("survivor").GetProperty("version").GetInt64();

        var request = new HttpRequestMessage(HttpMethod.Post, $"{customersUrl}/merge")
        {
            Content = JsonContent.Create(new { mergedCustomerIds = new[] { merged } }),
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        return SendAndDisposeAsync(client, request);
    }

    private static async Task<HttpResponseMessage> SendAndDisposeAsync(HttpClient client, HttpRequestMessage request)
    {
        using (request)
        {
            return await client.SendAsync(request, TestContext.Current.CancellationToken);
        }
    }
}

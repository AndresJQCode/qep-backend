using System.Text;
using System.Text.RegularExpressions;
using Modules.Siigo.Application;

namespace Modules.Siigo.Infrastructure.Api;

/// <summary>
/// El <c>curl</c> de una petición a Siigo, para diagnosticar. Lo que se enmascara sale de <see cref="SiigoCallFailureMasks"/>. El token sale como <c>&lt;TOKEN&gt;</c> y la <c>access_key</c> de <c>/auth</c>
/// como <c>&lt;ACCESS_KEY&gt;</c>: para repetir la llamada se pide un token nuevo. El cuerpo va tal cual (lleva datos del cliente).
/// </summary>
internal static partial class SiigoCurl
{
    public static string Build(HttpRequestMessage request, string? body)
    {
        var curl = new StringBuilder("curl.exe -X ").Append(request.Method.Method).Append(" \"").Append(request.RequestUri).Append('"');
        foreach (var header in request.Headers)
        {
            var value = header.Key.Equals(SiigoCallFailureMasks.AuthorizationHeader, StringComparison.OrdinalIgnoreCase)
                ? SiigoCallFailureMasks.TokenPlaceholder
                : string.Join(", ", header.Value);
            curl.Append(" -H \"").Append(header.Key).Append(": ").Append(value).Append('"');
        }

        if (body is not null)
        {
            curl.Append(" -H \"Content-Type: application/json\" -d '").Append(AccessKey().Replace(body, MaskedAccessKey)).Append('\'');
        }

        return curl.ToString();
    }

    private const string MaskedAccessKey =
        "\"" + SiigoCallFailureMasks.AccessKeyField + "\":\"" + SiigoCallFailureMasks.AccessKeyPlaceholder + "\"";

    [GeneratedRegex("\"" + SiigoCallFailureMasks.AccessKeyField + "\"\\s*:\\s*\"[^\"]*\"")]
    private static partial Regex AccessKey();
}

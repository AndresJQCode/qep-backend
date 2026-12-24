namespace BuildingBlocks.Application.Pdf;

/// <summary>
/// El único cliente de `qcode-pdf` (`POST {BaseUrl}/pdf`, Typst), compartido por Cotizaciones, Soporte, Compras, Bodegas y Proyectos. El servicio
/// es genérico: la plantilla viaja entera en cada request y los datos aparte. Cada módulo conserva su puerto y su adaptador, que sólo
/// arma la plantilla, los datos y el código de falla; el transporte y la política de error viven acá, una sola vez.
/// </summary>
/// <remarks>
/// Toda falla del servicio (respuesta no 2xx, red caída, tiempo agotado, cuerpo vacío) es una <see cref="UpstreamServiceException"/> con
/// el <see cref="QCodePdfRequest.FailureCode"/> del módulo y un mensaje fijo: 502. Una cancelación del llamador sigue siendo
/// cancelación. El cuerpo de error del compilador de Typst nunca se lee: puede repetir datos del documento (cliente, NIT, dirección).
/// </remarks>
public interface IQCodePdfClient
{
    Task<byte[]> RenderAsync(QCodePdfRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Adónde y con qué clave: cada módulo conserva su sección de configuración (<c>Quotations:Pdf</c>, <c>Support:Pdf</c>,
/// <c>Purchases:Pdf</c>) y pasa su destino en cada llamada. <paramref name="Timeout"/> es el tope de esa llamada; el cliente no
/// reintenta.
/// </summary>
public sealed record QCodePdfTarget(string BaseUrl, string ApiKey, TimeSpan Timeout);

/// <summary>Un archivo que la plantilla lee por nombre (el logo). Viaja como base64 en <c>assets</c>.</summary>
public sealed record QCodePdfAsset(string FileName, byte[] Content);

/// <summary>
/// <paramref name="FailureCode"/>: el código que lleva la <see cref="UpstreamServiceException"/> si `qcode-pdf` no devuelve el PDF
/// (el del módulo, que la pantalla ya traduce). <paramref name="Data"/> se serializa en camelCase (<c>JsonSerializerDefaults.Web</c>):
/// es el contrato con la plantilla, que lo lee con <c>json(sys.inputs.data)</c>. Sin <paramref name="Assets"/>, la propiedad
/// <c>assets</c> no viaja.
/// </summary>
public sealed record QCodePdfRequest(
    QCodePdfTarget Target,
    string FailureCode,
    string Source,
    object Data,
    string FileName,
    IReadOnlyList<QCodePdfAsset>? Assets = null);

namespace BuildingBlocks.Application.Imaging;

/// <summary>Formato en que sale la imagen optimizada.</summary>
public enum ImageOutputFormat
{
    /// <summary>WebP con pérdida (chunk <c>VP8 </c>). Conserva la transparencia.</summary>
    WebpLossy,

    /// <summary>WebP sin pérdida (chunk <c>VP8L</c>): bordes nítidos, para lo que se imprime.</summary>
    WebpLossless,

    /// <summary>JPEG, lo que Meta acepta. No tiene alfa: lo transparente se aplana en blanco.</summary>
    Jpeg,

    /// <summary>JPEG, o PNG si la imagen tiene algún píxel transparente (Meta no acepta WebP en el encabezado de una plantilla).</summary>
    JpegOrPngWhenTransparent,

    /// <summary>PNG sin pérdida: conserva la transparencia. Las variantes del icono de la tienda (manifest y apple-touch-icon).</summary>
    Png,
}

/// <summary>Formatos de entrada que un perfil acepta. La <c>Configuration</c> del adaptador nunca decodifica otros.</summary>
[Flags]
public enum ImageInputFormats
{
    None = 0,
    Jpeg = 1,
    Png = 2,
    Webp = 4,
    All = Jpeg | Png | Webp,
}

/// <summary>
/// Cómo optimiza un uso concreto: lado mayor (nunca se agranda), formato de salida, calidad del codificador con pérdida y
/// formatos de entrada que acepta. <see cref="Quality"/> es <c>null</c> en un formato sin pérdida. Con
/// <see cref="SquareMinSide"/>, la imagen de <b>entrada</b> tiene que ser cuadrada y de al menos ese lado (spec 2026-12-05): se mide la
/// fuente y no la salida, porque reducir redondea y una de 2049×2048 saldría cuadrada.
/// Con <see cref="MaxWidth"/> (spec 2026-12-05), la salida cabe en una caja de ese ancho por <see cref="MaxLongSide"/> de alto, ya
/// orientada según el EXIF y sin agrandar nunca: sirve para lo que va a todo el ancho de una pantalla, donde una imagen vertical no
/// puede quedar angosta. Con <c>null</c> la caja es <see cref="MaxLongSide"/> × <see cref="MaxLongSide"/>, como siempre; un valor
/// menor o igual a cero es un perfil mal declarado.
/// </summary>
public sealed record ImageProfile(
    string Name,
    int MaxLongSide,
    ImageOutputFormat Format,
    int? Quality,
    ImageInputFormats Accepts = ImageInputFormats.All,
    int? SquareMinSide = null,
    int? MaxWidth = null)
{
    /// <summary>JPEG no tiene alfa: un perfil que puede salir en JPEG aplana lo transparente en blanco.</summary>
    public bool FlattensTransparency => Format is ImageOutputFormat.Jpeg;
}

/// <summary>
/// Perfiles de la spec 2026-12-03 (tabla de R0). La calidad 85 sale de la medida de la spec (SSIM promedio 0,983 a 1600 px);
/// el comprobante conserva su 2000 px y calidad 80 de la spec 2026-09-16 (D7), y WhatsApp va a 80 por decisión del owner (2026-12-03).
/// </summary>
public static class ImageProfiles
{
    /// <summary><c>Product</c> (consola, Shopify, mayorista).</summary>
    public static readonly ImageProfile CatalogPhoto = new("catalog-photo", 1600, ImageOutputFormat.WebpLossy, 85);

    /// <summary><c>Store</c>.</summary>
    public static readonly ImageProfile Banner = new("banner", 2400, ImageOutputFormat.WebpLossy, 85);

    /// <summary>
    /// <c>StoreMobileBanner</c> (spec 2026-12-05): el banner va a todo el ancho del celular, así que se limita el ancho a 1200 px y no
    /// el lado largo. El alto queda en 16383, el lado máximo que admite WebP: con un tope menor se recortaría una imagen vertical alta,
    /// y con uno mayor una muy alta (posible bajo el tope de 40 MP) fallaría al codificar. No es una decisión de producto.
    /// </summary>
    public static readonly ImageProfile BannerMobile = new(
        "banner-mobile", 16383, ImageOutputFormat.WebpLossy, 80, MaxWidth: 1200);

    /// <summary><c>Tenant</c>: se imprime en el PDF de la cotización y en los membretes, donde un borde nítido importa más que unos KB.</summary>
    public static readonly ImageProfile Logo = new("logo", 1024, ImageOutputFormat.WebpLossless, null);

    /// <summary><c>PaymentProof</c>: a 2000 px y calidad 80 el texto de un comprobante sigue legible (spec 2026-09-16, D7).</summary>
    public static readonly ImageProfile PaymentProof = new("payment-proof", 2000, ImageOutputFormat.WebpLossy, 80);

    /// <summary>
    /// Asesor, campañas, programados y <c>ChatbotMedia</c>: sale JPEG porque es lo que Meta acepta. Sólo JPEG y PNG de entrada:
    /// en Mensajería un WebP se manda como sticker, no como foto, así que nunca se comprime. Calidad 80, como antes del motor
    /// (decisión del owner, 2026-12-03).
    /// </summary>
    public static readonly ImageProfile WhatsApp = new(
        "whatsapp", 1600, ImageOutputFormat.Jpeg, 80, ImageInputFormats.Jpeg | ImageInputFormats.Png);

    /// <summary><c>MessageTemplate</c>: Meta no acepta WebP en el encabezado de una plantilla.</summary>
    public static readonly ImageProfile MessageTemplateHeader = new(
        "message-template-header", 1600, ImageOutputFormat.JpegOrPngWhenTransparent, 85);

    /// <summary>
    /// <c>StoreIcon</c> (spec 2026-12-05): el icono procesado que muestra la vista previa del backoffice. Sin pérdida, como el logo:
    /// un icono tiene bordes y texto chico. La entrada tiene que ser cuadrada y de al menos 512 px.
    /// </summary>
    public static readonly ImageProfile StoreIcon = new(
        "store-icon", 1024, ImageOutputFormat.WebpLossless, null, SquareMinSide: 512);

    /// <summary>Variante <c>icon-192</c> del icono de la tienda: el tamaño chico que Chrome/Android piden en el manifest.</summary>
    public static readonly ImageProfile StoreIcon192 = new("store-icon-192", 192, ImageOutputFormat.Png, null);

    /// <summary>Variante <c>icon-512</c> del icono de la tienda: el tamaño grande del manifest.</summary>
    public static readonly ImageProfile StoreIcon512 = new("store-icon-512", 512, ImageOutputFormat.Png, null);

    /// <summary>Variante <c>icon-180</c> del icono de la tienda: el <c>apple-touch-icon</c> de Safari/iOS.</summary>
    public static readonly ImageProfile StoreIcon180 = new("store-icon-180", 180, ImageOutputFormat.Png, null);

    /// <summary>Variante <c>thumbnail</c> de toda imagen (spec 2026-12-03, R2: con pérdida también desde un PNG).</summary>
    public static readonly ImageProfile Thumbnail = new("thumbnail", 320, ImageOutputFormat.WebpLossy, 80);
}

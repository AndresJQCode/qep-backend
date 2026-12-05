namespace Modules.Store.Application;

public interface IStoreFileLookup
{
    /// <summary>
    /// La URL pública de un archivo que sirve de banner, o null si no lo es: no es del tenant, su dueño no es <c>Store</c>, no es una
    /// imagen, no está disponible o no está publicado. Un solo null para todas, igual que el logo: no se distingue «no existe» de «no es tuyo».
    /// </summary>
    Task<string?> FindPublicImageAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken);

    /// <summary>
    /// La URL pública del icono y de sus tres variantes, o null si el archivo no es un icono publicado del tenant (mismo null único que
    /// <see cref="FindPublicImageAsync"/>): no es del tenant, su dueño no es <c>StoreIcon</c> (un banner no sirve), no es una imagen, no
    /// está disponible, no está publicado o le falta alguna de las variantes <c>icon-192</c>, <c>icon-512</c> e <c>icon-180</c>.
    /// </summary>
    Task<StoreIconUrls?> FindPublicIconAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken);
}

/// <summary>El icono procesado (la vista previa del backoffice) y sus variantes PNG de 192, 512 y 180 px (manifest y apple-touch-icon).</summary>
public sealed record StoreIconUrls(string ImageUrl, string Url192, string Url512, string Url180);

namespace BuildingBlocks.Application.Imaging;

/// <summary>
/// Motor de optimización de imágenes compartido (spec 2026-12-03, R0): reduce, recodifica y limpia de metadatos una imagen según
/// el <see cref="ImageProfile"/> de quien la usa. Agregar un lugar nuevo que sube imágenes es elegir o declarar un perfil, no
/// escribir otro optimizador. El adaptador vive en <c>BuildingBlocks.Infrastructure/Imaging</c>, el único proyecto que conoce
/// ImageSharp: Application no conoce la librería.
/// </summary>
public interface IImageOptimizer
{
    /// <summary>
    /// Nunca lanza por contenido dañado: lo devuelve como <see cref="ImageOptimizationStatus.NotAnImage"/>. Sí deja salir la
    /// cancelación y la falta de memoria, que no son culpa del archivo.
    /// </summary>
    Task<ImageOptimizationResult> OptimizeAsync(byte[] content, ImageProfile profile, CancellationToken cancellationToken);
}

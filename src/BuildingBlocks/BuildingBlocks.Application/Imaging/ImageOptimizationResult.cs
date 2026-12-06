using System.Diagnostics.CodeAnalysis;

namespace BuildingBlocks.Application.Imaging;

public enum ImageOptimizationStatus
{
    Optimized,

    /// <summary>No decodifica como un formato que el perfil acepta, o el contenido está dañado.</summary>
    NotAnImage,

    /// <summary>Pasa del tope de píxeles de entrada (40 MP): se mide antes de decodificar.</summary>
    TooLarge,

    /// <summary>El perfil pide una imagen cuadrada de un lado mínimo (<c>ImageProfile.SquareMinSide</c>) y la fuente no lo es.</summary>
    DimensionsNotAllowed,
}

/// <summary>La imagen ya optimizada. <see cref="Extension"/> lleva el punto (<c>.webp</c>, <c>.jpg</c>, <c>.png</c>).</summary>
public sealed record OptimizedImage(byte[] Content, string MimeType, string Extension, int Width, int Height);

public sealed record ImageOptimizationResult(ImageOptimizationStatus Status, OptimizedImage? Image)
{
    public static ImageOptimizationResult NotAnImage { get; } = new(ImageOptimizationStatus.NotAnImage, null);

    public static ImageOptimizationResult TooLarge { get; } = new(ImageOptimizationStatus.TooLarge, null);

    public static ImageOptimizationResult DimensionsNotAllowed { get; } = new(ImageOptimizationStatus.DimensionsNotAllowed, null);

    [MemberNotNullWhen(true, nameof(Image))]
    public bool Succeeded => Status is ImageOptimizationStatus.Optimized && Image is not null;

    public static ImageOptimizationResult Optimized(OptimizedImage image) => new(ImageOptimizationStatus.Optimized, image);
}

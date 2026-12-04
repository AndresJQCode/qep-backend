using BuildingBlocks.Application.Imaging;
using BuildingBlocks.Infrastructure.Imaging;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Bootstrapper.UnitTests.Imaging;

/// <summary>
/// Prueba de aceptación de R1 (spec 2026-12-03): el perfil «foto de catálogo» deja un SSIM promedio de al menos 0,98 y baja el peso
/// total en más de 80 % frente a originales de cámara. Si no lo alcanza, se ajusta la calidad, no el umbral.
/// <para>
/// No hay en el repo un juego de fotos de producto de libre uso (las de un cliente no son nuestras para versionar), así que los
/// «originales de cámara» son sintéticos y deterministas: 4000×3000, JPEG calidad 92 como sale de un celular, con fondo en
/// degradado, objetos con sombreado, una textura de baja frecuencia y grano de sensor. El SSIM se mide como en la spec: por bloques
/// de 8×8 sobre la luminancia, contra el original reducido a 1600 px con el mismo remuestreo (Lanczos3). Medido el 2026-12-03 con
/// ImageSharp 3.1.12: SSIM promedio 0,9802 y 94,8 % menos de peso. El margen del SSIM es corto, y lo pone el grano de sensor.
/// </para>
/// </summary>
public sealed class CatalogPhotoAcceptanceTests
{
    private const int Width = 4000;
    private const int Height = 3000;

    [Fact]
    public async Task TheCatalogProfileKeepsAnSsimOfAtLeast098AndSavesMoreThan80Percent()
    {
        var optimizer = new ImageSharpImageOptimizer();
        var seeds = new[] { 11, 23, 37, 41 };
        long originalBytes = 0;
        long optimizedBytes = 0;
        var ssims = new List<double>();

        foreach (var seed in seeds)
        {
            var original = CameraOriginal(seed);
            var result = await optimizer.OptimizeAsync(original, ImageProfiles.CatalogPhoto, TestContext.Current.CancellationToken);
            Assert.True(result.Succeeded, $"semilla {seed}: {result.Status}");
            var optimized = result.Image!;

            using var reference = Image.Load<Rgb24>(original);
            reference.Mutate(context => context.Resize(optimized.Width, optimized.Height, KnownResamplers.Lanczos3));
            using var decoded = Image.Load<Rgb24>(optimized.Content);

            originalBytes += original.LongLength;
            optimizedBytes += optimized.Content.LongLength;
            ssims.Add(BlockSsim(reference, decoded));
        }

        var averageSsim = ssims.Average();
        var saving = 1d - ((double)optimizedBytes / originalBytes);
        Assert.True(
            averageSsim >= 0.98,
            $"SSIM promedio {averageSsim:F4} (por imagen: {string.Join(", ", ssims.Select(value => value.ToString("F4", System.Globalization.CultureInfo.InvariantCulture)))})");
        Assert.True(saving > 0.80, $"ahorro {saving:P1}: {originalBytes} → {optimizedBytes} bytes");
    }

    // Un original de cámara sintético: fondo en degradado, objetos con sombreado y borde suave, textura de baja frecuencia (la tela,
    // la madera) y grano de sensor.
    private static byte[] CameraOriginal(int seed)
    {
        var random = new Random(seed);
        var objects = Enumerable.Range(0, 5)
            .Select(_ => (
                X: random.Next(600, Width - 600), Y: random.Next(500, Height - 500),
                Rx: random.Next(250, 700), Ry: random.Next(250, 700),
                R: random.Next(40, 220), G: random.Next(40, 220), B: random.Next(40, 220)))
            .ToArray();
        var lattice = new float[(Width / 16) + 2, (Height / 16) + 2];
        for (var x = 0; x < lattice.GetLength(0); x++)
        {
            for (var y = 0; y < lattice.GetLength(1); y++)
            {
                lattice[x, y] = (float)(random.NextDouble() - 0.5) * 24f;
            }
        }

        var grain = new Random(seed * 7919);
        using var image = new Image<Rgb24>(Width, Height);
        image.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < Height; y++)
            {
                var row = rows.GetRowSpan(y);
                for (var x = 0; x < Width; x++)
                {
                    // Fondo de estudio: degradado suave de arriba a abajo y viñeteado.
                    var dx = (x - (Width / 2f)) / Width;
                    var dy = (y - (Height / 2f)) / Height;
                    var vignette = 1f - (0.35f * ((dx * dx) + (dy * dy)) * 4f);
                    float r = (200f - (y * 0.02f)) * vignette;
                    float g = (195f - (y * 0.02f)) * vignette;
                    float b = (190f - (y * 0.015f)) * vignette;

                    foreach (var item in objects)
                    {
                        var ox = (x - item.X) / (float)item.Rx;
                        var oy = (y - item.Y) / (float)item.Ry;
                        var distance = MathF.Sqrt((ox * ox) + (oy * oy));
                        if (distance < 1.02f)
                        {
                            // Sombreado de un volumen iluminado desde arriba a la izquierda, con el borde suavizado en ~2 %.
                            var light = 0.55f + (0.45f * Math.Clamp(1f - distance - (0.4f * (ox + oy)), 0f, 1f));
                            var coverage = Math.Clamp((1.02f - distance) / 0.04f, 0f, 1f);
                            r = (r * (1 - coverage)) + (item.R * light * coverage);
                            g = (g * (1 - coverage)) + (item.G * light * coverage);
                            b = (b * (1 - coverage)) + (item.B * light * coverage);
                        }
                    }

                    var texture = Bilinear(lattice, x / 16f, y / 16f);
                    var noise = (float)(grain.NextDouble() - 0.5) * 6f;
                    row[x] = new Rgb24(Clamp(r + texture + noise), Clamp(g + texture + noise), Clamp(b + texture + noise));
                }
            }
        });

        using var output = new MemoryStream();
        image.Save(output, new JpegEncoder { Quality = 92 });
        return output.ToArray();
    }

    private static float Bilinear(float[,] lattice, float x, float y)
    {
        var x0 = (int)x;
        var y0 = (int)y;
        var fx = x - x0;
        var fy = y - y0;
        var top = (lattice[x0, y0] * (1 - fx)) + (lattice[x0 + 1, y0] * fx);
        var bottom = (lattice[x0, y0 + 1] * (1 - fx)) + (lattice[x0 + 1, y0 + 1] * fx);
        return (top * (1 - fy)) + (bottom * fy);
    }

    private static byte Clamp(float value) => (byte)Math.Clamp(MathF.Round(value), 0f, 255f);

    // SSIM por bloques de 8×8 sin solaparse, sobre la luminancia (BT.601), promediado sobre la imagen: la medida de la spec.
    private static double BlockSsim(Image<Rgb24> reference, Image<Rgb24> candidate)
    {
        const double C1 = 6.5025; // (0,01 · 255)²
        const double C2 = 58.5225; // (0,03 · 255)²
        var a = Luminance(reference);
        var b = Luminance(candidate);
        var width = reference.Width;
        var height = reference.Height;
        double total = 0;
        var blocks = 0;
        for (var by = 0; by + 8 <= height; by += 8)
        {
            for (var bx = 0; bx + 8 <= width; bx += 8)
            {
                double sumA = 0, sumB = 0, sumAA = 0, sumBB = 0, sumAB = 0;
                for (var y = by; y < by + 8; y++)
                {
                    for (var x = bx; x < bx + 8; x++)
                    {
                        var va = a[(y * width) + x];
                        var vb = b[(y * width) + x];
                        sumA += va;
                        sumB += vb;
                        sumAA += va * va;
                        sumBB += vb * vb;
                        sumAB += va * vb;
                    }
                }

                const double N = 64;
                var meanA = sumA / N;
                var meanB = sumB / N;
                var varA = (sumAA / N) - (meanA * meanA);
                var varB = (sumBB / N) - (meanB * meanB);
                var covariance = (sumAB / N) - (meanA * meanB);
                total += ((2 * meanA * meanB) + C1) * ((2 * covariance) + C2)
                    / (((meanA * meanA) + (meanB * meanB) + C1) * (varA + varB + C2));
                blocks++;
            }
        }

        return total / blocks;
    }

    private static double[] Luminance(Image<Rgb24> image)
    {
        var values = new double[image.Width * image.Height];
        image.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                var row = rows.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    values[(y * image.Width) + x] = (0.299 * row[x].R) + (0.587 * row[x].G) + (0.114 * row[x].B);
                }
            }
        });

        return values;
    }
}

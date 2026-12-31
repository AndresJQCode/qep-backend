using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace Modules.Pos.Application.Restaurant;

/// <summary>
/// Spec 980: el menú como viaja al modelo, agrupado por categoría y con referencias cortas (<c>p1</c>, <c>p2</c>…) en vez de ids. Ningún
/// <see cref="Guid"/> sale hacia el proveedor: <see cref="Refs"/> las traduce de vuelta. Si el menú no cabe, se escoge por parecido con
/// lo dictado, por turnos entre las palabras dictadas.
/// </summary>
internal sealed record RoundDraftMenu(string InputJson, IReadOnlyDictionary<string, Guid> Refs)
{
    /// <summary>Cuántos productos se leen como máximo del catálogo.</summary>
    public const int MaxRead = 5000;

    // Una palabra de 2 letras («té») sólo cuenta si es igual; las demás comparan el prefijo, de 3 o más.
    private const int MinWordLength = 2;

    private const int MinPrefixLength = 3;

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "una", "uno", "unas", "unos", "dos", "tres", "cuatro", "cinco", "con", "sin", "para", "por", "favor", "los", "las", "del", "que",
        "mejor", "regalas", "regala", "quiero", "dame", "nos", "mas", "pero", "un", "de", "la", "el", "me", "no", "en", "lo", "le", "al",
        "se", "si", "ya", "es", "mi", "su", "da",
    };

    // Deja las tildes y escapa < y >: un nombre de producto no puede cerrar la marca de los datos.
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    public static RoundDraftMenu Select(IReadOnlyList<RestaurantMenuProduct> products, string text, int max)
    {
        ArgumentNullException.ThrowIfNull(products);
        ArgumentNullException.ThrowIfNull(text);
        return Write(products.Count <= max ? products : Closest(products, text, max));
    }

    private static RoundDraftMenu Write(IReadOnlyList<RestaurantMenuProduct> products)
    {
        var refs = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var categories = products
            .GroupBy(product => product.CategoryName, StringComparer.Ordinal)
            .Select(group =>
            {
                var names = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var product in group)
                {
                    var reference = string.Create(CultureInfo.InvariantCulture, $"p{refs.Count + 1}");
                    refs.Add(reference, product.VariantId);
                    names.Add(reference, product.Name);
                }

                return new { category = group.Key, products = names };
            })
            .ToList();
        return new RoundDraftMenu(JsonSerializer.Serialize(new { menu = categories }, Json), refs);
    }

    // Una lista por palabra dictada y uno de cada lista por vuelta: sin turnos, un plato muy repetido dejaría por fuera a los demás. Lo
    // que no se parece a nada no rellena.
    private static List<RestaurantMenuProduct> Closest(IReadOnlyList<RestaurantMenuProduct> products, string text, int max)
    {
        var dictated = Words(text);
        // Muchos productos comparten categoría: sus palabras se sacan una vez.
        var categories = products
            .Select(product => product.CategoryName ?? string.Empty)
            .Distinct(StringComparer.Ordinal)
            .ToDictionary(category => category, Words, StringComparer.Ordinal);
        var scored = products
            .Select(product =>
            {
                var name = Words(product.Name);
                var category = categories[product.CategoryName ?? string.Empty];
                double[] scores = [.. dictated.Select(word => Score(word, name, category))];
                return (Product: product, Scores: scores, Total: scores.Sum());
            })
            .Where(entry => entry.Total > 0)
            .ToList();

        var queues = Enumerable.Range(0, dictated.Count)
            .Select(index => new Queue<RestaurantMenuProduct>(scored
                .Where(entry => entry.Scores[index] > 0)
                .OrderByDescending(entry => entry.Total)
                .ThenByDescending(entry => entry.Scores[index])
                .ThenBy(entry => entry.Product.Name, StringComparer.Ordinal)
                .ThenBy(entry => entry.Product.VariantId)
                .Select(entry => entry.Product)))
            .ToList();

        var chosen = new HashSet<Guid>();
        var took = true;
        while (took && chosen.Count < max)
        {
            took = false;
            foreach (var queue in queues)
            {
                while (chosen.Count < max && queue.TryDequeue(out var product))
                {
                    if (chosen.Add(product.VariantId))
                    {
                        took = true;
                        break;
                    }
                }
            }
        }

        return [.. products.Where(product => chosen.Contains(product.VariantId))];
    }

    // El mejor parecido con las palabras del nombre y, a la mitad, con las de la categoría.
    private static double Score(string word, IReadOnlyList<string> name, IReadOnlyList<string> category) =>
        Math.Max(
            name.Select(other => Similarity(word, other)).DefaultIfEmpty().Max(),
            category.Select(other => Similarity(word, other)).DefaultIfEmpty().Max() / 2);

    // El prefijo común sobre la palabra más larga, si cubre casi toda la más corta: «limonadas» es «Limonada», «carne» no es «Caramelo».
    private static double Similarity(string left, string right)
    {
        var shorter = Math.Min(left.Length, right.Length);
        if (shorter < MinPrefixLength)
        {
            return string.Equals(left, right, StringComparison.Ordinal) ? 1 : 0;
        }

        var prefix = 0;
        while (prefix < shorter && left[prefix] == right[prefix])
        {
            prefix++;
        }

        return prefix >= Math.Max(MinPrefixLength, shorter - 1) ? (double)prefix / Math.Max(left.Length, right.Length) : 0;
    }

    // Minúsculas, sin tildes, partidas por lo que no sea letra o dígito, sin repetir y sin palabras vacías.
    private static List<string> Words(string text)
    {
        var clean = new StringBuilder(text.Length);
        foreach (var character in text.ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                clean.Append(char.IsLetterOrDigit(character) ? character : ' ');
            }
        }

        return
        [
            .. clean.ToString()
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(word => word.Length >= MinWordLength && !StopWords.Contains(word))
                .Distinct(StringComparer.Ordinal),
        ];
    }
}

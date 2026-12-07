using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Rotación y clase ABC por líneas de picking (spec 2026-12-07 §6.4), sin base.</summary>
internal static class RelocationAbc
{
    public const string A = "A";
    public const string B = "B";
    public const string C = "C";

    public const int MaxWindowDays = 90;

    /// <summary>Los últimos 90 días hasta <paramref name="now"/>, como los <c>facts</c> del perfil operativo.</summary>
    public static (DateTimeOffset From, DateTimeOffset To) Window(DateTimeOffset now) => (now.AddDays(-MaxWindowDays), now);

    /// <summary>Los días desde la primera línea hasta <paramref name="to"/>, hacia arriba y entre 1 y 90; sin líneas, 0.</summary>
    public static int EffectiveDays(IReadOnlyList<RelocationPickFact> picks, DateTimeOffset to)
    {
        ArgumentNullException.ThrowIfNull(picks);
        if (picks.Count == 0)
        {
            return 0;
        }

        var days = (int)Math.Ceiling((to - picks.Min(pick => pick.FirstAt)) / TimeSpan.FromDays(1));
        return Math.Clamp(days, 1, MaxWindowDays);
    }

    /// <summary>
    /// La clase de cada variante con saldo o con líneas, de mayor a menor rotación y, en empate, por id. Con la corrección del perfil
    /// (<paramref name="counts"/>) son <c>A</c> las primeras <c>a</c> y <c>B</c> las siguientes <c>b</c>; sin ella, <c>A</c> mientras
    /// las anteriores sumen menos del 80 % de las líneas y <c>B</c> menos del 95 %. Sin líneas siempre es <c>C</c>.
    /// </summary>
    public static IReadOnlyDictionary<Guid, string> Classify(
        IEnumerable<Guid> variantsWithStock, IReadOnlyList<RelocationPickFact> picks, ProductClassCounts? counts)
    {
        ArgumentNullException.ThrowIfNull(variantsWithStock);
        ArgumentNullException.ThrowIfNull(picks);

        var lines = picks.GroupBy(pick => pick.VariantId).ToDictionary(group => group.Key, group => group.Sum(pick => (long)pick.Lines));
        foreach (var variantId in variantsWithStock)
        {
            lines.TryAdd(variantId, 0);
        }

        var total = lines.Values.Sum();
        var classes = new Dictionary<Guid, string>(lines.Count);
        long before = 0;
        var rank = 0;
        foreach (var (variantId, count) in lines.OrderByDescending(entry => entry.Value).ThenBy(entry => entry.Key))
        {
            if (count == 0)
            {
                classes[variantId] = C;
            }
            else if (counts is null)
            {
                classes[variantId] = before * 100 < 80 * total ? A : before * 100 < 95 * total ? B : C;
            }
            else
            {
                classes[variantId] = rank < counts.A ? A : rank < (long)counts.A + counts.B ? B : C;
            }

            before += count;
            rank++;
        }

        return classes;
    }

    public static bool InScope(string abcClass, RelocationScope scope) => scope switch
    {
        RelocationScope.ClassA => abcClass == A,
        RelocationScope.ClassAB => abcClass is A or B,
        _ => true,
    };
}

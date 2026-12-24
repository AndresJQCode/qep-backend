using BuildingBlocks.Domain.Pricing;

namespace Modules.Projects.Domain;

/// <summary>Lo que un tipo de servicio aporta a la factura de un cobro (spec 2026-12-23, tarjeta 676): su nombre, el producto que lo factura, su
/// tasa de IVA y cuánto pesa (<paramref name="Value"/>: la suma de sus horas congeladas o lo cotizado).</summary>
public sealed record ProjectInvoiceService(Guid ServiceTypeId, string Name, Guid VariantId, bool IsService, int TaxPercentage, decimal Value);

/// <summary>Una línea de la factura de un cobro: cantidad 1, su base antes de IVA y el IVA que el proveedor va a calcular de ella.</summary>
public sealed record ProjectInvoiceLine(ProjectInvoiceService Service, decimal Base, decimal TaxAmount);

/// <summary>
/// Las líneas de la factura de un cobro, al centavo con él (spec 2026-12-23, tarjeta 676): función pura. Los montos salen <b>siempre del
/// cobro</b> (<see cref="ProjectChargeAmounts"/>); las líneas los reparten y nunca los deciden. Una línea por tipo de servicio, ordenadas por
/// tasa descendente y después por id del tipo, porque el orden decide el centavo de un empate. El IVA de cada línea es el que calcula el
/// proveedor desde su base; si la suma no da el del cobro, las líneas gravadas se parten, de la de mayor base en adelante, hasta cubrir la
/// diferencia, y si ni así, no se tapa: las líneas quedan y quien las usa compara el total.
/// </summary>
public static class ProjectInvoiceLines
{
    private const int MaxParts = 5;

    private const int AttemptsPerParts = 100;

    // Lo más que mueve el IVA partir una línea: cada una de las hasta cinco partes redondea, como mucho, medio centavo.
    private const decimal MaxShiftPerLine = 0.03m;

    /// <summary>Un cobro por horas: a cada tipo se le resta su parte de lo que el cobro descontó del anticipo (<paramref name="advance"/>).</summary>
    public static IReadOnlyList<ProjectInvoiceLine> OfHours(
        IReadOnlyList<ProjectInvoiceService> services, ProjectAdvanceSplit advance, ProjectChargeAmounts amounts)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(advance);
        ArgumentNullException.ThrowIfNull(amounts);
        var types = ByType(services);
        var taxed = types.Where(service => service.TaxPercentage > 0).ToList();
        var exempt = types.Where(service => service.TaxPercentage == 0).ToList();
        var bases = Discounted(taxed, advance.Taxable).Concat(Discounted(exempt, advance.Exempt)).ToList();
        return Lines(bases, amounts);
    }

    /// <summary>Un cobro de hito o de soporte, que no tiene líneas: las bases del cobro se reparten entre lo cotizado.</summary>
    public static IReadOnlyList<ProjectInvoiceLine> OfAmounts(
        IReadOnlyList<ProjectInvoiceService> services, ProjectChargeAmounts amounts)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(amounts);
        var types = ByType(services);
        var taxed = types.Where(service => service.TaxPercentage > 0).ToList();
        var exempt = types.Where(service => service.TaxPercentage == 0).ToList();
        EnsureServices(taxed, amounts.TaxableBase);
        EnsureServices(exempt, amounts.ExemptBase);
        var bases = TaxedBases(taxed, amounts)
            .Concat(Shared(exempt, amounts.ExemptBase))
            .ToList();
        return Lines(bases, amounts);
    }

    /// <summary>Un cobro de hito con la base de cada tasa congelada al aprobar (tarjeta 731): cada base se reparte entre los tipos de <b>su</b> tasa
    /// por valor, y la exenta como en <see cref="OfAmounts"/>. El desglose que no suma la base gravada, o una tasa sin ningún tipo, es un dato roto.</summary>
    public static IReadOnlyList<ProjectInvoiceLine> OfTaxedBases(
        IReadOnlyList<ProjectInvoiceService> services, IReadOnlyList<ProjectTaxedBase> taxedBases, ProjectChargeAmounts amounts)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(taxedBases);
        ArgumentNullException.ThrowIfNull(amounts);
        if (taxedBases.Sum(value => value.Base) != amounts.TaxableBase)
        {
            throw new InvalidOperationException("The breakdown of the charge does not add up to its taxed base.");
        }

        var types = ByType(services);
        var exempt = types.Where(service => service.TaxPercentage == 0).ToList();
        EnsureServices(exempt, amounts.ExemptBase);
        var bases = taxedBases.OrderByDescending(value => value.TaxPercentage)
            .SelectMany(value =>
            {
                var ofRate = types.Where(service => service.TaxPercentage == value.TaxPercentage).ToList();
                EnsureServices(ofRate, value.Base);
                return Shared(ofRate, value.Base);
            })
            .Concat(Shared(exempt, amounts.ExemptBase))
            .ToList();
        return Lines(bases, amounts);
    }

    // Una línea por tipo de servicio, en el orden fijo.
    private static List<ProjectInvoiceService> ByType(IReadOnlyList<ProjectInvoiceService> services) =>
        services
            .GroupBy(service => service.ServiceTypeId)
            .Select(group => group.First() with { Value = group.Sum(service => service.Value) })
            .OrderByDescending(service => service.TaxPercentage)
            .ThenBy(service => service.ServiceTypeId)
            .ToList();

    // Una base sin ningún tipo de su lado es un dato roto (la aprobación exige el tipo): no se disfraza de una factura más pequeña.
    private static void EnsureServices(List<ProjectInvoiceService> services, decimal amount)
    {
        if (amount > 0m && services.Count == 0)
        {
            throw new InvalidOperationException("The charge has a base without any service type to invoice it.");
        }
    }

    private static IEnumerable<(ProjectInvoiceService Service, decimal Base)> Discounted(List<ProjectInvoiceService> services, decimal discount)
    {
        EnsureServices(services, discount);
        var discounts = CentDistribution.Distribute(discount, [.. services.Select(service => service.Value)]);
        return services.Select((service, index) => (service, service.Value - discounts[index]));
    }

    private static IEnumerable<(ProjectInvoiceService Service, decimal Base)> Shared(List<ProjectInvoiceService> services, decimal amount)
    {
        var shares = CentDistribution.Distribute(amount, [.. services.Select(service => service.Value)]);
        return services.Select((service, index) => (service, shares[index]));
    }

    // Sin desglose congelado: con dos tasas gravadas el cobro no dice cuánto va a cada una, pero su IVA sí. Con una o con tres o más, se
    // reparte por valor.
    private static IEnumerable<(ProjectInvoiceService Service, decimal Base)> TaxedBases(
        List<ProjectInvoiceService> services, ProjectChargeAmounts amounts)
    {
        var rates = services.Select(service => service.TaxPercentage).Distinct().ToList();
        if (rates.Count != 2)
        {
            return Shared(services, amounts.TaxableBase);
        }

        var (first, second) = (rates[0], rates[1]);
        var firstBase = Math.Clamp(
            Cents((100m * amounts.TaxAmount - second * amounts.TaxableBase) / (first - second)), 0m, amounts.TaxableBase);
        return Shared([.. services.Where(service => service.TaxPercentage == first)], firstBase)
            .Concat(Shared([.. services.Where(service => service.TaxPercentage == second)], amounts.TaxableBase - firstBase));
    }

    private static List<ProjectInvoiceLine> Lines(
        IEnumerable<(ProjectInvoiceService Service, decimal Base)> bases, ProjectChargeAmounts amounts)
    {
        var lines = bases
            .Where(entry => entry.Base != 0m)
            .Select(entry => new ProjectInvoiceLine(entry.Service, entry.Base, TaxOf(entry.Base, entry.Service.TaxPercentage)))
            .ToList();
        var difference = amounts.TaxAmount - lines.Sum(line => line.TaxAmount);
        return difference == 0m ? lines : Adjusted(lines, difference) ?? lines;
    }

    // Cada línea gravada, de la de mayor base en adelante (en un empate, la del orden fijo), se lleva de la diferencia lo más que puede
    // partiéndose. Null si entre todas no la cubren.
    private static List<ProjectInvoiceLine>? Adjusted(List<ProjectInvoiceLine> lines, decimal difference)
    {
        var taxed = Enumerable.Range(0, lines.Count)
            .Where(index => lines[index].Service.TaxPercentage > 0)
            .OrderByDescending(index => lines[index].Base)
            .ToList();
        if (Math.Abs(difference) > MaxShiftPerLine * taxed.Count)
        {
            return null;
        }

        var splits = new Dictionary<int, List<ProjectInvoiceLine>>();
        foreach (var index in taxed)
        {
            for (var share = Math.Clamp(difference, -MaxShiftPerLine, MaxShiftPerLine); share != 0m; share -= Math.Sign(share) * 0.01m)
            {
                if (Split(lines[index], lines[index].TaxAmount + share) is { } parts)
                {
                    splits[index] = parts;
                    difference -= share;
                    break;
                }
            }

            if (difference == 0m)
            {
                return [.. lines.SelectMany((line, position) => splits.GetValueOrDefault(position) ?? [line])];
            }
        }

        return null;
    }

    // Partes del mismo producto que suman la misma base y cuyos redondeos dan el IVA exacto: con las menos partes, todas iguales salvo la
    // última, que lleva el resto. La primera empieza en base / partes y baja de a un centavo. Null si ninguna lo da.
    private static List<ProjectInvoiceLine>? Split(ProjectInvoiceLine line, decimal tax)
    {
        var rate = line.Service.TaxPercentage;
        for (var parts = 2; parts <= MaxParts; parts++)
        {
            var start = Math.Floor(line.Base / parts * 100m) / 100m;
            for (var attempt = 0; attempt < AttemptsPerParts; attempt++)
            {
                var part = start - attempt / 100m;
                var last = line.Base - part * (parts - 1);
                if (part <= 0m || last <= 0m)
                {
                    break;
                }

                if (TaxOf(part, rate) * (parts - 1) + TaxOf(last, rate) != tax)
                {
                    continue;
                }

                var lines = Enumerable.Range(0, parts - 1)
                    .Select(_ => new ProjectInvoiceLine(line.Service, part, TaxOf(part, rate)))
                    .ToList();
                lines.Add(new ProjectInvoiceLine(line.Service, last, TaxOf(last, rate)));
                return lines;
            }
        }

        return null;
    }

    // Como lo calcula el proveedor: desde la base a dos decimales, alejándose de cero.
    private static decimal TaxOf(decimal @base, int percentage) => Cents(@base * percentage / 100m);

    private static decimal Cents(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}

namespace Modules.Payroll.Domain;

/// <summary>
/// Lo que un contrato cubre de una quincena: de <paramref name="Start"/> a <paramref name="End"/>, y sus <paramref name="Days"/> de
/// nómina. Es la única cuenta de los días cubiertos: la usan los días trabajados, las vacaciones y las ausencias.
/// </summary>
public readonly record struct ContractCoverage(DateOnly Start, DateOnly End, int Days)
{
    private const int FullHalfDays = 15;

    /// <summary>
    /// Una quincena entera paga 15 días aunque el mes le dé 13 (febrero) o 16 (meses de 31); una cubierta a medias cuenta sus días
    /// reales, con tope de 15. Sin contrato (<paramref name="contractStart"/> nulo) la cubre entera; si no toca la quincena, 0 días.
    /// </summary>
    public static ContractCoverage Of(DateOnly quincenaStart, DateOnly quincenaEnd, DateOnly? contractStart, DateOnly? endedOn)
    {
        var start = contractStart is { } from && from > quincenaStart ? from : quincenaStart;
        var end = endedOn is { } ended && ended < quincenaEnd ? ended : quincenaEnd;
        if (start > end)
        {
            return new ContractCoverage(start, end, 0);
        }

        var days = start == quincenaStart && end == quincenaEnd
            ? FullHalfDays
            : Math.Min(FullHalfDays, end.DayNumber - start.DayNumber + 1);
        return new ContractCoverage(start, end, days);
    }
}

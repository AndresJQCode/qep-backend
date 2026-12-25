using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-25 (tarjeta 786), §2.2: la regla de choque entre una historia y la que depende de ella. Días de marzo de 2027, y
/// <c>null</c> es sin fecha.</summary>
public sealed class ProjectScheduleShiftTests
{
    private static DateOnly? March(int? day) => day is { } value ? new DateOnly(2027, 3, value) : null;

    private static StoryScheduleChange Dates(int? start, int? due) => new(Guid.CreateVersion7(), March(start), March(due));

    [Theory]
    // Termina el 5 y empieza el 5.
    [InlineData(1, 5, false, 5, 8, true)]
    // Termina el 5 y empieza el 6, sábado.
    [InlineData(1, 5, false, 6, 8, false)]
    // La anterior sólo tiene inicio, el 5.
    [InlineData(5, null, false, 4, 8, true)]
    [InlineData(5, null, false, 5, 8, true)]
    // La dependiente sólo tiene fecha objetivo, el 5.
    [InlineData(1, 5, false, null, 5, true)]
    // La anterior está hecha: ya terminó.
    [InlineData(null, 5, true, 4, 8, false)]
    // La dependiente está hecha y empezó el 4: choca igual.
    [InlineData(1, 5, false, 4, 5, true)]
    // Sin fechas de un lado no se sabe.
    [InlineData(null, null, false, 4, 8, false)]
    [InlineData(1, 5, false, null, null, false)]
    public void TheClashRuleCoversEveryCase(
        int? previousStart, int? previousDue, bool previousDone, int? start, int? due, bool clashes) =>
        Assert.Equal(
            clashes,
            ProjectScheduleShift.Clash(Dates(start, due), Dates(previousStart, previousDue), previousDone));
}

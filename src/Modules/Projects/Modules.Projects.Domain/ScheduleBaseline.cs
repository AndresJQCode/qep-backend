namespace Modules.Projects.Domain;

/// <summary>Línea base (<c>ScheduleBaseline</c>): la copia de las fechas acordadas contra la que se mide el atraso (tarjeta 788). Aquí va lo del
/// proyecto; las fechas de cada historia viven en ella (<see cref="ProjectStory.BaselineStartDate"/>).</summary>
public sealed record ScheduleBaseline(DateTimeOffset SetAt, Guid? SetByMemberId, DateOnly EndsOn);

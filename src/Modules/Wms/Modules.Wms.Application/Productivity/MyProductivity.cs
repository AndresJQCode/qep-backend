namespace Modules.Wms.Application;

/// <summary>
/// Spec 2026-12-02 §6.2 («Mi día»), respuesta de <c>GET /warehouses/{warehouseId}/me/productivity</c>. Motivos (BFF, la pantalla Android):
/// <see cref="Period"/> devuelve por nombre (<c>Today</c>/<c>Week</c>) lo que se calculó, también cuando no vino <c>period</c>.
/// <see cref="From"/>, <see cref="To"/> y <see cref="TimeZone"/> van porque el subtítulo muestra el día del negocio, que con un turno de noche
/// no es la fecha del celular, y la zona sirve para mostrar «terminó 10:32» con la hora de la bodega; en <c>Today</c>, <c>From = To</c>.
/// <see cref="WarehouseAverage"/> es <c>null</c>, y no ceros, con menos de 3 personas: con dos, restando las suyas se despejarían las cifras de
/// la otra (Ley 1581, D-6); por eso tampoco viaja el tamaño de la población. <see cref="CompletedTruncated"/> explica por qué la lista puede
/// ser más corta que <c>Mine.TasksCompleted</c> (tope de 100, la más reciente primero).
/// </summary>
public sealed record MyProductivityDto(
    string Period,
    DateOnly From,
    DateOnly To,
    string TimeZone,
    ProductivityFiguresDto Mine,
    ProductivityFiguresDto? WarehouseAverage,
    IReadOnlyList<ProductivityTaskDto> Completed,
    bool CompletedTruncated);

/// <summary>
/// Las tres cifras, ya redondeadas a entero con <c>MidpointRounding.AwayFromZero</c> (D-7): la pantalla dibuja enteros («42», «11 min») y el
/// celular no calcula. <see cref="LinesPerHour"/> es líneas entre horas trabajadas (0 sin tiempo) y <see cref="AvgTaskMinutes"/> minutos
/// trabajados entre tareas (0 sin tareas). En el promedio de la bodega las tasas son agregadas (no el promedio de los promedios) y
/// <see cref="TasksCompleted"/> es tareas por persona.
/// </summary>
public sealed record ProductivityFiguresDto(int TasksCompleted, int LinesPerHour, int AvgTaskMinutes);

/// <summary>
/// Una tarea terminada de la lista. <see cref="Number"/> es el código que la pantalla muestra (el mismo de <c>TaskSummaryDto.Number</c>);
/// <see cref="Type"/> va por nombre (<c>Putaway</c>), el diccionario lo tiene la app. <see cref="LineCount"/> son las líneas <c>Done</c> o
/// <c>Short</c> («8 líneas»), que Android pidió para no leer la tarea. <see cref="CompletedAt"/> es la hora del cierre (para un cierre del
/// operario, la del escaneo). <see cref="DurationSeconds"/> va en segundos para que la app la formatee sin perder precisión («9 min»,
/// «1 h 5 min»): es el tiempo que la persona la tuvo reclamada, sin pausas ni fuera de turno.
/// </summary>
public sealed record ProductivityTaskDto(
    Guid TaskId, string Number, string Type, int LineCount, DateTimeOffset CompletedAt, long DurationSeconds);

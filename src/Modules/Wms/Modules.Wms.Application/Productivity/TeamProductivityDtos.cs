namespace Modules.Wms.Application;

/// <summary>
/// Las cifras de tareas para el supervisor (spec 2026-12-02 de productividad del supervisor §5.1): la misma regla de «Mi día», exactas y no en
/// múltiplos de 5, porque quien tiene <c>wms.productivity.read</c> ve a personas con nombre. <see cref="LinesPerHour"/> es por hora <b>en
/// tarea</b>, no por hora de turno. Viajan también los sumandos (<see cref="LineCount"/>, <see cref="TaskSeconds"/>): la pantalla los muestra y
/// no tiene que despejarlos de una tasa redondeada. Las dos tasas son enteros <c>AwayFromZero</c> y <c>0</c> sin tiempo o sin tareas.
/// </summary>
public sealed record TeamFiguresDto(int TasksCompleted, int LineCount, long TaskSeconds, int LinesPerHour, int AvgTaskMinutes);

/// <summary>
/// El tiempo de los turnos <b>iniciados en esta bodega</b> en el período (§5.2). <see cref="WorkedSeconds"/> no descuenta las esperas entre tareas:
/// es tiempo disponible, sin pausas ni fuera de turno, y cada turno cuenta a lo sumo hasta su cierre con tolerancia. No viaja un porcentaje de
/// ocupación porque <c>taskSeconds</c> puede superarlo (tareas hechas aquí con el turno iniciado en otra bodega). <see cref="OpenShifts"/> dice que
/// la cifra todavía sube o que la persona olvidó cerrar. <see cref="ExtendedMinutes"/> son minutos concedidos, no trabajados.
/// </summary>
public sealed record TeamShiftFiguresDto(
    int Shifts, int OpenShifts, long WorkedSeconds, long PausedSeconds, int Extensions, int ExtendedMinutes);

/// <summary>Las cifras de un tipo de tarea, por nombre del enum: el diccionario lo tiene el frontend.</summary>
public sealed record TeamTypeFiguresDto(string Type, TeamFiguresDto Figures);

/// <summary>
/// Una persona de la tabla. <see cref="Name"/> es nulo si el directorio ya no lo tiene y <see cref="Active"/> es si hoy tiene la membresía activa
/// con <c>wms.document.read</c> (la regla del tablero de operarios): la historia de quien se fue no desaparece. <see cref="Shift"/> es nulo, y no
/// ceros, sin turnos iniciados aquí, y <see cref="ShiftsElsewhere"/> explica por qué puede haber tareas sin turno. <see cref="SharedTasks"/> avisa que
/// esas tareas también las trabajó otra persona y aun así van enteras a quien las cerró. <see cref="ByType"/> viaja completo, en el orden del enum y
/// también en cero: una línea de <c>Stage</c> es una placa y una de <c>Pick</c> un producto, y la pantalla no tiene que conocer el enum para dibujar
/// el tipo que falta.
/// </summary>
public sealed record TeamOperatorDto(
    Guid MemberId,
    string? Name,
    bool Active,
    TeamFiguresDto Figures,
    int SharedTasks,
    TeamShiftFiguresDto? Shift,
    int ShiftsElsewhere,
    IReadOnlyList<TeamTypeFiguresDto> ByType)
{
    internal static TeamOperatorDto Of(TeamOperatorComputation computed, string? name, bool active) =>
        new(computed.MemberId, name, active, computed.Figures, computed.SharedTasks, computed.Shift, computed.ShiftsElsewhere, computed.ByType);

    /// <summary>§6.1: por nombre sin distinguir mayúsculas, los nulos al final y luego por membresía.</summary>
    internal static IReadOnlyList<TeamOperatorDto> InOrder(IEnumerable<TeamOperatorDto> operators) =>
    [
        .. operators
            .OrderBy(row => row.Name is null)
            .ThenBy(row => row.Name, StringComparer.InvariantCultureIgnoreCase)
            .ThenBy(row => row.MemberId),
    ];
}

/// <summary>
/// §6.1, respuesta de <c>GET /warehouses/{warehouseId}/productivity</c>. <see cref="From"/>, <see cref="To"/> y <see cref="TimeZone"/> van porque el
/// período se corta con la zona de la bodega, que la pantalla no conoce. <see cref="Totals"/> trae las tasas agregadas (total de líneas entre total de
/// horas): la pantalla no puede sumar tasas. <see cref="UncreditedTasks"/> explica el total que no cierra: las tareas que cerró un supervisor o el
/// sistema no son de nadie. Sin paginar: es el equipo de una bodega y la pantalla ordena la tabla completa.
/// </summary>
public sealed record WarehouseProductivityDto(
    Guid WarehouseId,
    string Period,
    DateOnly From,
    DateOnly To,
    string TimeZone,
    TeamFiguresDto Totals,
    int UncreditedTasks,
    IReadOnlyList<TeamOperatorDto> Operators);

/// <summary>Una tarea terminada del detalle: la de «Mi día» más <see cref="Shared"/> (otra persona también trabajó una línea).</summary>
public sealed record TeamProductivityTaskDto(
    Guid TaskId, string Number, string Type, int LineCount, DateTimeOffset CompletedAt, long DurationSeconds, bool Shared);

/// <summary>
/// §6.2, respuesta de <c>GET /warehouses/{warehouseId}/productivity/{memberId}</c>. <see cref="Operator"/> es el mismo objeto de la tabla, para que la
/// ficha no tenga que pedir el resumen. <see cref="CompletedTruncated"/> explica por qué la lista puede ser más corta que
/// <c>figures.tasksCompleted</c> (tope de 200, la más reciente primero); la salida es acotar el período.
/// </summary>
public sealed record OperatorProductivityDto(
    Guid WarehouseId,
    string Period,
    DateOnly From,
    DateOnly To,
    string TimeZone,
    TeamOperatorDto Operator,
    IReadOnlyList<TeamProductivityTaskDto> Completed,
    bool CompletedTruncated);

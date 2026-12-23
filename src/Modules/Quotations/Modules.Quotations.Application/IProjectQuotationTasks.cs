namespace Modules.Quotations.Application;

/// <summary>Lo que se necesita para generar una tarea desde una cotización de proyecto (spec 2026-12-15 §2).
/// <paramref name="Label"/> es la foto del nombre de la cotización que Soporte guarda en el origen;
/// <paramref name="ClientRequestId"/> es la clave que hace que un reintento devuelva la misma tarea;
/// <paramref name="ActorMemberId"/> es el líder que la pide y <paramref name="IsEstimation"/> si se pide como la tarea de estimación (Soporte lo
/// recuerda: es lo que permite reconocer, en un reintento, qué se pidió con esa clave).</summary>
public sealed record ProjectTaskDraft(
    Guid TenantId,
    Guid QuotationId,
    string Label,
    Guid ClientRequestId,
    string Title,
    string Description,
    Guid AssigneeMemberId,
    DateOnly? DueOn,
    Guid ActorMemberId,
    bool IsEstimation = false);

/// <summary>Los tres estados que la pantalla dibuja en una tarea de la cotización; la traducción desde el estado de Soporte vive
/// en el adaptador. Se guardan y viajan por nombre.</summary>
public enum ProjectTaskState
{
    Pending,
    InProgress,
    Done,
}

/// <summary>Una tarea de la cotización tal como la ve Quotations. <paramref name="Number"/> es el radicado de pantalla y
/// <paramref name="DoneAt"/> sólo viene cuando la tarea está <see cref="ProjectTaskState.Done"/>. <paramref name="RequestedAsEstimation"/> dice si
/// se radicó pidiéndola como tarea de estimación (no si hoy es la enlazada).</summary>
public sealed record ProjectTaskView(
    Guid Id,
    string Number,
    string Title,
    Guid? AssigneeMemberId,
    string? AssigneeName,
    DateOnly? DueOn,
    ProjectTaskState State,
    DateTimeOffset? DoneAt,
    bool RequestedAsEstimation = false);

/// <summary><see cref="ProjectTaskCreationOutcome.Created"/>: tarea nueva. <see cref="ProjectTaskCreationOutcome.Repeated"/>: la clave ya
/// la había generado para esta cotización y <c>Task</c> es esa. <see cref="ProjectTaskCreationOutcome.KeyTaken"/>: la clave es de otra
/// cosa y no hay tarea.</summary>
public enum ProjectTaskCreationOutcome
{
    Created,
    Repeated,
    KeyTaken,
}

public sealed record ProjectTaskCreation(ProjectTaskCreationOutcome Outcome, ProjectTaskView? Task);

/// <summary>Quien puede recibir una tarea de una cotización de proyecto.</summary>
public sealed record ProjectTaskAssignee(Guid MemberId, string Name);

/// <summary>
/// Puerto hacia el motor de tareas internas de Soporte (spec 2026-12-15 §2, D-1): las tareas de una cotización viven en Soporte y la
/// cotización sólo señala a ellas. Declarado acá y no como referencia a <c>Modules.Support.*</c>: ningún módulo de negocio referencia a
/// otro (<c>QuotationsLayerTests</c>); el adaptador vive en Bootstrapper. Todo método recibe el tenant; la autorización es de quien
/// llama (los handlers exigen <c>projects.read</c> o <c>projects.manage</c>).
/// </summary>
public interface IProjectQuotationTasks
{
    /// <summary>Quien puede recibir tareas y tiene <c>projects.read</c>, revisado en la base y no en los claims de quien llama; sin
    /// orden (lo da el handler).</summary>
    Task<IReadOnlyList<ProjectTaskAssignee>> ListAssigneesAsync(Guid tenantId, CancellationToken cancellationToken);

    Task<ProjectTaskCreation> CreateAsync(ProjectTaskDraft draft, CancellationToken cancellationToken);

    /// <summary>Las tareas de la cotización, por número ascendente.</summary>
    Task<IReadOnlyList<ProjectTaskView>> ListAsync(Guid tenantId, Guid quotationId, CancellationToken cancellationToken);

    /// <summary>La tarea que esa clave ya radicó para esa cotización (el reintento del mismo POST); <c>null</c> si la clave no se ha usado o
    /// es de otra cosa.</summary>
    Task<ProjectTaskView?> FindByClientRequestAsync(
        Guid tenantId, Guid quotationId, Guid clientRequestId, CancellationToken cancellationToken);

    /// <summary>El responsable vigente de la tarea, leído de Soporte; <c>null</c> si la tarea no existe o no tiene.</summary>
    Task<Guid?> FindAssigneeAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken);

    /// <summary>Si el miembro tiene <c>projects.read</c>, revisado en la base sobre los roles de su membresía y no en los claims de quien
    /// llama (el mismo criterio con que <see cref="ListAssigneesAsync"/> ofrece a un responsable).</summary>
    Task<bool> CanReadProjectsAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);
}

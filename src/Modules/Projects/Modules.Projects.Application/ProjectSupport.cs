using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>
/// El plazo de soporte tal como la pantalla lo dibuja (tarjeta 806), en el tablero y en la lista. <c>Status</c> viaja por nombre
/// (<c>NotStarted</c>, <c>Active</c>, <c>Ended</c>): el servidor lo calcula con «hoy» de la empresa para que la pantalla no repita la regla (BFF).
/// <c>EndsOn</c> es <c>null</c> mientras el proyecto no esté cerrado. Son días, no dinero: viaja para cualquiera con <c>projects.read</c>.
/// </summary>
public sealed record ProjectSupportTermDto(int Days, DateOnly? EndsOn, string Status)
{
    public static ProjectSupportTermDto? Of(SupportTerm? term, DateOnly today) =>
        term is null ? null : new ProjectSupportTermDto(term.Days, term.EndsOn, term.StatusOn(today).ToString());
}

/// <summary>Un proyecto cerrado y cotizado cuyo cierre vigente todavía no se avisó: lo que el barrido del plazo de soporte necesita de él. El
/// nombre viaja en el aviso; con la cotización se leen los días.</summary>
public sealed record ProjectSupportProject(
    Guid Id, string Name, Guid ResponsibleMemberId, Guid QuotationId, ProjectStatus Status, DateOnly? ClosedOn, Guid ClosingId);

/// <summary>
/// Lo que el aviso del plazo de soporte lee de los proyectos (tarjeta 806). Sin <c>tenantId</c> sólo en <see cref="ListTenantIdsAsync"/>, que
/// devuelve ids de empresa y nada más. El <b>cierre vigente</b> es la fila <c>Closed</c> más reciente del historial de un proyecto cerrado.
/// </summary>
public interface IProjectSupportFeed
{
    /// <summary>Las empresas con al menos un proyecto cerrado y cotizado, en el orden de la base.</summary>
    Task<IReadOnlyList<Guid>> ListTenantIdsAsync(CancellationToken cancellationToken);

    /// <summary>Cerrados, cotizados y con el cierre vigente sin avisar, por <c>Id</c>, menos los que tienen guardada una ventana del aviso que
    /// deja fuera a <paramref name="today"/>, el «hoy» de la empresa (tarjeta 848). <paramref name="afterProjectId"/> es el último <c>Id</c> de la
    /// página anterior (<c>null</c> para la primera).</summary>
    Task<IReadOnlyList<ProjectSupportProject>> ListProjectsAsync(
        Guid tenantId, DateOnly today, Guid? afterProjectId, int take, CancellationToken cancellationToken);

    /// <summary>El cierre vigente; <c>null</c> si el proyecto no está cerrado.</summary>
    Task<Guid?> FindClosingIdAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);
}

/// <summary>Dónde se guarda la ventana del aviso de cada cierre leído (tarjeta 848), que es con lo que el feed deja de traer los que hoy no pueden
/// avisar. No es la marca: guardar una ventana no dice que se avisó.</summary>
public interface IProjectSupportNoticeWindowStore
{
    /// <summary>Guarda las ventanas que falten; una que ya está no se toca.</summary>
    Task RecordAsync(
        Guid tenantId, IReadOnlyList<ProjectSupportNoticeWindow> windows, DateTimeOffset now, CancellationToken cancellationToken);
}

/// <summary>La marca de que un cierre ya avisó. Una por cierre, nunca por proyecto ni por fecha: reabrir y volver a cerrar es otro cierre.</summary>
public interface IProjectSupportNoticeMarks
{
    /// <summary><c>true</c> sólo para quien deja la marca. Se confirma con la transacción en curso.</summary>
    Task<bool> TryMarkAsync(Guid tenantId, Guid projectId, Guid closingId, DateTimeOffset now, CancellationToken cancellationToken);
}

public interface IProjectSupportEventPublisher
{
    /// <summary>Agrega <see cref="ProjectsEventNames.SupportEnding"/> al outbox; lo guarda quien llama.</summary>
    void PublishEnding(
        Guid tenantId,
        Guid projectId,
        string projectName,
        Guid responsibleMemberId,
        Guid closingId,
        DateOnly endsOn,
        DateTimeOffset occurredAt);
}

/// <summary>Un cierre cuyo plazo de soporte está por vencer y que todavía no se avisó.</summary>
internal sealed record ProjectSupportEnding(
    Guid ProjectId, string ProjectName, Guid ResponsibleMemberId, Guid ClosingId, DateOnly EndsOn);

/// <summary>La ventana del aviso de un cierre leído. <see cref="Dates"/> es <c>null</c> si el cierre no tiene plazo de soporte.</summary>
public sealed record ProjectSupportNoticeWindow(Guid ProjectId, Guid ClosingId, SupportNoticeWindow? Dates);

/// <summary>Lo que salió de una página: los cierres por avisar y la ventana de cada uno cuyo plan se pudo leer.</summary>
internal sealed record ProjectSupportPage(
    IReadOnlyList<ProjectSupportEnding> Ending, IReadOnlyList<ProjectSupportNoticeWindow> Windows);

/// <summary>
/// De una página de cierres sin avisar, los que tienen el plazo de soporte por vencer (tarjeta 806) y la ventana del aviso de cada uno (tarjeta
/// 848). Una lectura de planes en lote (<see cref="ProjectBillingPlanReader.ReadManyAsync"/>) para toda la página, nunca una por proyecto. «Hoy»
/// es el de la zona de la empresa (<see cref="ITenantClock"/>) evaluado en el instante que pasa quien llama. Un proyecto cuya cotización no tiene
/// plan, o tiene uno ilegible, queda fuera, también sin ventana: el lector de planes lo registra con su id. Es sólo lectura: no decide ni escribe
/// nada.
/// </summary>
public sealed class ProjectSupportEndingReader(ProjectBillingPlanReader planReader, ITenantClock tenantClock)
{
    internal async Task<DateOnly> TodayAsync(Guid tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var calendar = await tenantClock.GetAsync(tenantId, cancellationToken);
        return new TenantCalendar(now, calendar.TimeZone).Today;
    }

    internal async Task<ProjectSupportPage> ReadPageAsync(
        Guid tenantId,
        DateOnly today,
        IReadOnlyList<ProjectSupportProject> page,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.Count == 0)
        {
            return new ProjectSupportPage([], []);
        }

        var plans = await planReader.ReadManyAsync(
            tenantId,
            page.Select(project => new ProjectBillingRef(project.Id, project.Name, project.QuotationId)).ToList(),
            cancellationToken);

        var ending = new List<ProjectSupportEnding>();
        var windows = new List<ProjectSupportNoticeWindow>();
        foreach (var project in page)
        {
            if (!plans.TryGetValue(project.Id, out var plan))
            {
                continue;
            }

            var term = SupportTerm.Of(plan.SupportDays, project.Status, project.ClosedOn);
            windows.Add(new ProjectSupportNoticeWindow(project.Id, project.ClosingId, term?.NoticeWindow));
            if (term is not null && term.IsEndingOn(today))
            {
                ending.Add(new ProjectSupportEnding(
                    project.Id, project.Name, project.ResponsibleMemberId, project.ClosingId, term.EndsOn!.Value));
            }
        }

        return new ProjectSupportPage(ending, windows);
    }
}

/// <summary>
/// El <b>único</b> que marca y publica el aviso del plazo de soporte que vence (tarjeta 806). La marca y el evento van en la misma transacción y
/// el evento sale sólo si la marca ganó: con dos réplicas sobre el mismo cierre, la segunda inserta cero filas y no publica.
/// </summary>
public sealed class ProjectSupportNoticeWriter(
    IProjectsUnitOfWork unitOfWork,
    IProjectSupportFeed feed,
    IProjectSupportNoticeMarks marks,
    IProjectSupportEventPublisher events)
{
    /// <summary>Dentro de la transacción del cierre, ya aplicado al agregado; no guarda ni confirma. Avisa si el plazo ya está por vencer al
    /// cerrar, incluida una fecha de cierre pasada; uno ya vencido no avisa. Si el cierre no se guarda, la marca y el evento se deshacen con
    /// él.</summary>
    internal async Task NotifyOnClosingAsync(
        Guid tenantId,
        Project project,
        Guid closingId,
        int supportDays,
        DateOnly today,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var term = SupportTerm.Of(supportDays, project.Status, project.ClosedOn);
        if (term is null || !term.IsEndingOn(today))
        {
            return;
        }

        await TryPublishAsync(
            tenantId,
            new ProjectSupportEnding(project.Id, project.Name, project.ResponsibleMemberId, closingId, term.EndsOn!.Value),
            now,
            cancellationToken);
    }

    /// <summary>Desde el barrido, en su propia transacción. Con la fila del proyecto retenida relee el cierre vigente: la página pudo leerse antes
    /// de que se reabriera o se volviera a cerrar. <c>false</c> si no avisó. No sube la versión del proyecto.</summary>
    internal async Task<bool> NotifyEndingAsync(
        Guid tenantId, ProjectSupportEnding due, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        if (await unitOfWork.HoldStatusAsync(tenantId, due.ProjectId, cancellationToken) is null
            || await feed.FindClosingIdAsync(tenantId, due.ProjectId, cancellationToken) != due.ClosingId
            || !await TryPublishAsync(tenantId, due, now, cancellationToken))
        {
            return false;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private async Task<bool> TryPublishAsync(
        Guid tenantId, ProjectSupportEnding due, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!await marks.TryMarkAsync(tenantId, due.ProjectId, due.ClosingId, now, cancellationToken))
        {
            return false;
        }

        events.PublishEnding(
            tenantId, due.ProjectId, due.ProjectName, due.ResponsibleMemberId, due.ClosingId, due.EndsOn, now);
        return true;
    }
}

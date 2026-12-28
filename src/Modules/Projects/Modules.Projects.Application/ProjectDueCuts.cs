using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>Un proyecto como lo ve el proceso del corte mensual: con la cotización (nula en uno en blanco) se lee su plan, y
/// <paramref name="HandledThrough"/> es su marca, o <c>null</c> si nunca se atendió un corte.</summary>
public sealed record ProjectBillingCutProject(
    Guid Id, string Name, Guid? QuotationId, DateTimeOffset CreatedAt, DateOnly? HandledThrough, ProjectStatus Status);

/// <summary>
/// Lo que el proceso del corte mensual lee de los proyectos (spec 2026-12-23, tarjeta 653). A diferencia de
/// <see cref="IProjectDueMilestoneFeed"/>, también salen los proyectos en blanco. Sin <c>tenantId</c> sólo en
/// <see cref="ListTenantIdsAsync"/>, que devuelve ids de empresa y nada más.
/// </summary>
public interface IProjectBillingCutFeed
{
    /// <summary>Las empresas con al menos un proyecto, en el orden de la base.</summary>
    Task<IReadOnlyList<Guid>> ListTenantIdsAsync(CancellationToken cancellationToken);

    /// <summary>Los proyectos de la empresa, de cualquier estado (quien lee decide cuáles se cobran solos), ordenados por <c>Id</c>. <paramref name="afterProjectId"/> es el último
    /// <c>Id</c> de la página anterior (<c>null</c> para la primera).</summary>
    Task<IReadOnlyList<ProjectBillingCutProject>> ListProjectsAsync(
        Guid tenantId, Guid? afterProjectId, int take, CancellationToken cancellationToken);
}

/// <summary>Un corte que falta atender, listo para crear su borrador: <paramref name="CutOn"/> es el día del corte, no el de la corrida.</summary>
internal sealed record ProjectDueCut(Guid ProjectId, string ProjectName, string Currency, DateOnly CutOn, DateOnly PeriodFrom);

/// <summary>
/// De una página de proyectos, los cortes por atender (spec 2026-12-23, tarjeta 653). Los planes y los ajustes se leen una vez para toda la
/// página. No salen los de cobro por cotización ni los que no tienen empresa que factura: ésos esperan, sin marca. Tampoco los que no se cobran solos
/// (<see cref="Project.IsChargedAutomatically"/>, el cancelado; tarjeta 804), cuya marca no se mueve. «Hoy» es el de la zona de la
/// empresa en el instante que pasa quien llama. Es sólo lectura.
/// </summary>
public sealed class ProjectDueCutReader(
    ProjectBillingPlanReader planReader,
    IProjectBillingSettingsRepository settingsRepository,
    ITenantClock tenantClock)
{
    internal async Task<IReadOnlyList<ProjectDueCut>> ListDueAsync(
        Guid tenantId,
        DateTimeOffset now,
        IReadOnlyList<ProjectBillingCutProject> page,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        page = page.Where(project => Project.IsChargedAutomatically(project.Status)).ToList();
        if (page.Count == 0)
        {
            return [];
        }

        var plans = await planReader.ReadManyAsync(
            tenantId, page.Select(project => new ProjectBillingRef(project.Id, project.Name, project.QuotationId)).ToList(), cancellationToken);
        var settings = await settingsRepository.ListAsync(tenantId, page.Select(project => project.Id).ToList(), cancellationToken);
        var zone = (await tenantClock.GetAsync(tenantId, cancellationToken)).TimeZone;
        var today = new TenantCalendar(now, zone).Today;

        var due = new List<ProjectDueCut>();
        foreach (var project in page)
        {
            if (!plans.TryGetValue(project.Id, out var plan) || plan.BillingMode != ProjectBillingMode.Executed)
            {
                continue;
            }

            var own = settings.GetValueOrDefault(project.Id);
            var schedule = BillingCutSchedule.Of(plan.CutDay, own);
            // Sin marca cuenta desde el día en que nació: el corte de ese mismo día sí, ninguno anterior.
            var handledThrough = project.HandledThrough ?? new TenantCalendar(project.CreatedAt, zone).Today.AddDays(-1);
            if (schedule.DueOn(today, handledThrough) is not { } cutOn
                || ProjectBillingIssuerFacts.CompanyIdOf(project.QuotationId, plan, own) is null)
            {
                continue;
            }

            due.Add(new ProjectDueCut(project.Id, project.Name, plan.Currency, cutOn, schedule.LastBefore(cutOn).AddDays(1)));
        }

        return due;
    }
}

/// <summary>
/// Qué corte mensual de cada proyecto ya se atendió (spec 2026-12-23, tarjeta 653), haya nacido borrador o no. No se deduce de los cobros: un
/// borrador se puede borrar y un corte sin horas no deja ninguno.
/// </summary>
public interface IProjectBillingCutMarks
{
    /// <summary>Deja atendido el corte <paramref name="cutOn"/> y todos los anteriores. <c>true</c> sólo para quien mueve la marca: con la misma
    /// fecha o una anterior no cambia nada. Se confirma con la transacción en curso, si la hay.</summary>
    Task<bool> TryHandleAsync(Guid tenantId, Guid projectId, DateOnly cutOn, DateTimeOffset now, CancellationToken cancellationToken);
}

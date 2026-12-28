using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>
/// Un proyecto o una historia con responsable, o una fila de actividad, es historia: Identity no borra al usuario huérfano mientras
/// alguna de sus membresías —también las quitadas, a propósito— aparezca en el esquema <c>projects</c>. Las quince columnas que guardan
/// un id de membresía son:
/// <c>project_status_changes.actor_member_id</c> (quien cerró, canceló o reabrió un proyecto),
/// <c>project_team_members.member_id</c> (una persona del equipo del proyecto, con o sin tiempo registrado),
/// <c>project_charges.created_by_member_id</c> (quien marcó un cobro), <c>project_charges.invoiced_responsible_member_id</c> (el responsable
/// congelado al facturar), <c>project_charge_lines.member_id</c> (la persona de una hora cobrada), <c>projects.responsible_member_id</c> (responsable del proyecto), <c>projects.paused_by_member_id</c> (quien pausó el proyecto), <c>projects.baseline_set_by_member_id</c> (quien fijó la línea base), <c>project_epics.delivery_recorded_by_member_id</c> (quien registró la entrega de una fase), <c>project_stories.assignee_member_id</c> (responsable de la historia),
/// <c>project_story_activities.actor_member_id</c> (quien dejó la fila), <c>from_member_id</c> (responsable anterior de una fila
/// <c>Assigned</c>), <c>to_member_id</c> (el nuevo), <c>project_time_entries.member_id</c> (el autor de un registro de tiempo) y
/// <c>project_story_timers.member_id</c> (el dueño de un cronómetro corriendo). <b>Una columna nueva con un id de membresía entra acá.</b> La actividad no guarda el
/// nombre (se resuelve al leer), así que cuenta aunque sea append-only: mismo criterio que <c>PurchasesUserReferenceProbe</c> y
/// <c>WmsUserReferenceProbe</c>. Al borrar una historia su actividad se va con ella y la retención se suelta sola. Son consultas LINQ, no
/// SQL crudo: renombrar una columna rompe la compilación. Proyectos no guarda nada efímero del usuario, así que no necesita
/// <see cref="IUserReferencePurger"/>.
/// </summary>
internal sealed class ProjectsUserReferenceProbe(
    ProjectsDbContext dbContext,
    IMembershipDirectory membershipDirectory) : IUserReferenceProbe
{
    public string Source => "projects";

    public async Task<bool> HasReferencesAsync(Guid userId, CancellationToken cancellationToken)
    {
        var membershipIds = await membershipDirectory.ListMembershipIdsByUserAsync(userId, cancellationToken);
        if (membershipIds.Count == 0)
        {
            return false;
        }

        return await dbContext.Projects.AnyAsync(
                project => membershipIds.Contains(project.ResponsibleMemberId)
                    || (project.PausedByMemberId != null && membershipIds.Contains(project.PausedByMemberId.Value))
                    || (project.BaselineSetByMemberId != null && membershipIds.Contains(project.BaselineSetByMemberId.Value)),
                cancellationToken)
            || await dbContext.Set<ProjectEpic>().AnyAsync(
                epic => epic.DeliveryRecordedByMemberId != null && membershipIds.Contains(epic.DeliveryRecordedByMemberId.Value),
                cancellationToken)
            || await dbContext.ProjectStories.AnyAsync(
                story => story.AssigneeMemberId != null && membershipIds.Contains(story.AssigneeMemberId.Value), cancellationToken)
            || await dbContext.StoryActivities.AnyAsync(
                row => (row.ActorMemberId != null && membershipIds.Contains(row.ActorMemberId.Value))
                    || (row.FromMemberId != null && membershipIds.Contains(row.FromMemberId.Value))
                    || (row.ToMemberId != null && membershipIds.Contains(row.ToMemberId.Value)),
                cancellationToken)
            || await dbContext.StatusChanges.AnyAsync(
                change => change.ActorMemberId != null && membershipIds.Contains(change.ActorMemberId.Value), cancellationToken)
            || await dbContext.TimeEntries.AnyAsync(entry => membershipIds.Contains(entry.MemberId), cancellationToken)
            || await dbContext.StoryTimers.AnyAsync(timer => membershipIds.Contains(timer.MemberId), cancellationToken)
            || await dbContext.TeamMembers.AnyAsync(member => membershipIds.Contains(member.MemberId), cancellationToken)
            || await dbContext.ChargeLines.AnyAsync(line => membershipIds.Contains(line.MemberId), cancellationToken)
            || await dbContext.Charges.AnyAsync(
                charge => (charge.CreatedByMemberId != null && membershipIds.Contains(charge.CreatedByMemberId.Value))
                    || (charge.InvoicedResponsibleMemberId != null && membershipIds.Contains(charge.InvoicedResponsibleMemberId.Value)),
                cancellationToken);
    }
}

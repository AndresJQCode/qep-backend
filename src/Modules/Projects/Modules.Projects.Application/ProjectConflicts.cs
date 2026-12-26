using BuildingBlocks.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>
/// Los 409 del estado del proyecto (tarjeta 804), calco de <c>PurchasesConflicts</c>: salen de Application, antes de llamar al dominio, porque el
/// mapeo central responde 422 a todo error de dominio. El dominio repite la guarda como red, y qué es «terminado» lo responde sólo
/// <see cref="Project.IsFinishedStatus"/>.
/// </summary>
internal static class ProjectConflicts
{
    public static void EnsureNotFinished(ProjectStatus status)
    {
        if (Project.IsFinishedStatus(status))
        {
            throw new ResourceConflictException(ProjectsErrorCodes.ProjectFinished, "The project is finished.");
        }
    }

    /// <summary>Para quien escribe trabajo: 409 si está terminado y, si no, lo que diga el agregado (422 <c>paused</c>).</summary>
    public static void EnsureWritable(ProjectStatus status)
    {
        EnsureNotFinished(status);
        Project.EnsureWritable(status);
    }

    public static void EnsureTransition(bool allowed)
    {
        if (!allowed)
        {
            throw new ResourceConflictException(ProjectsErrorCodes.InvalidTransition, "The project status does not allow this action.");
        }
    }
}

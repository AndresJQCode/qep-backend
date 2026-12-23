using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>El cuerpo de <c>PUT …/charges/{chargeId}/lines</c> (spec 2026-12-23, tarjeta 651): la lista <b>completa</b> de horas desmarcadas. Vacía
/// vuelve a marcar todo. Es anulable para que su ausencia sea 422 <c>validation.failed</c> y no un 400 del binding.</summary>
public sealed record SetProjectChargeLinesRequest(IReadOnlyList<Guid>? ExcludedEntryIds);

public sealed record SetProjectChargeLinesCommand(
    Guid TenantId, Guid ProjectId, Guid ChargeId, long ExpectedVersion, SetProjectChargeLinesRequest Request) : ICommand<ProjectChargeDetailDto>;

/// <summary>La lista presente, sin un id vacío y de hasta <see cref="MaxEntries"/>. La clave del 422 queda <c>excludedEntryIds</c>.</summary>
public sealed class SetProjectChargeLinesValidator : AbstractValidator<SetProjectChargeLinesRequest>
{
    public const int MaxEntries = 5000;

    public SetProjectChargeLinesValidator()
    {
        RuleFor(request => request.ExcludedEntryIds)
            .NotNull().WithMessage("Falta la lista de horas desmarcadas.")
            .Must(ids => ids is null || ids.Count <= MaxEntries)
            .WithMessage($"Se desmarcan hasta {MaxEntries} horas.");
        RuleFor(request => request.ExcludedEntryIds)
            .Must(ids => ids is null || ids.Count > MaxEntries || ids.All(id => id != Guid.Empty))
            .WithMessage("Hay una hora sin identificador.");
    }
}

/// <summary>
/// Las escrituras del borrador de cobro (tarjeta 651), aparte de <see cref="ProjectChargeWriter"/>: aquí no nace ningún cobro, así que no hay
/// candado del consecutivo, y dos a la vez las separa el token de concurrencia del cobro. Orden: cobro 404, versión 412, no es borrador 422
/// <c>not_draft</c> y las reglas propias. La auditoría sólo lleva nombres de campos y va en el mismo <c>SaveChanges</c>.
/// </summary>
public sealed class ProjectChargeDraftWriter(
    IClock clock,
    IExecutionContext executionContext,
    IProjectsUnitOfWork unitOfWork,
    IProjectChargeRepository charges,
    ITimeEntryRepository timeEntries,
    IProjectsAuditPublisher auditPublisher)
{
    private static readonly string[] LinesFields = ["excludedEntryIds"];

    /// <summary>Reemplaza las horas desmarcadas. Un id que no es del borrador es 404 <c>time_entry.not_found</c> y no cambia nada; la misma lista
    /// no sube la versión ni audita.</summary>
    internal async Task SetLinesAsync(
        ProjectChargeReference reference, IReadOnlyList<Guid> excluded, CancellationToken cancellationToken)
    {
        var charge = await ProjectChargeWriter.FindExpectedAsync(charges, reference, cancellationToken);
        charge.EnsureDraft();
        var claimed = (await timeEntries.ListByChargeAsync(reference.TenantId, charge.Id, cancellationToken))
            .Select(entry => entry.Id)
            .ToHashSet();
        foreach (var id in excluded)
        {
            if (!claimed.Contains(id))
            {
                throw ProjectsNotFound.TimeEntry(id);
            }
        }

        var now = clock.UtcNow;
        if (charge.ExcludeEntries(excluded, now))
        {
            await SaveAsync(reference.TenantId, charge, ProjectsAuditActions.ChargeLinesSet, LinesFields, now, cancellationToken);
        }
    }

    private async Task SaveAsync(
        Guid tenantId, ProjectCharge charge, string action, string[] fields, DateTimeOffset now, CancellationToken cancellationToken)
    {
        auditPublisher.Publish(
            tenantId,
            executionContext.SubjectId,
            action,
            ProjectsAuditActions.Resources.Charge,
            charge.Id.ToString(),
            "success",
            fields,
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>
/// Desmarca horas del borrador (tarjeta 651). El endpoint exige <c>If-Match</c> (428) antes del handler. Orden: permiso de cobros (403),
/// validador (422), proyecto 404 y lo de <see cref="ProjectChargeDraftWriter.SetLinesAsync"/>. Responde 200 con el detalle.
/// </summary>
public sealed class SetProjectChargeLinesHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ProjectChargeDraftWriter writer,
    ProjectChargeDetailComposer detailComposer,
    IValidator<SetProjectChargeLinesRequest> validator)
    : ICommandHandler<SetProjectChargeLinesCommand, ProjectChargeDetailDto>
{
    public async Task<ProjectChargeDetailDto> HandleAsync(SetProjectChargeLinesCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        await writer.SetLinesAsync(
            new ProjectChargeReference(command.TenantId, project, command.ChargeId, command.ExpectedVersion),
            command.Request.ExcludedEntryIds!,
            cancellationToken);
        return await detailComposer.ComposeAsync(command.TenantId, project, command.ChargeId, cancellationToken);
    }
}

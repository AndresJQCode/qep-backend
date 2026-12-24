using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>El cuerpo de <c>PUT …/charges/{chargeId}/lines</c> (spec 2026-12-23, tarjeta 651): la lista <b>completa</b> de horas desmarcadas. Vacía
/// vuelve a marcar todo. Es anulable para que su ausencia sea 422 <c>validation.failed</c> y no un 400 del binding. <c>Note</c> (tarjeta 668) es
/// la nota para el cliente y es distinta: ausente o <c>null</c> conserva la guardada, y vacía o en blanco la borra, para que el frontend viejo, que
/// no la manda, no la pierda al desmarcar una hora.</summary>
public sealed record SetProjectChargeLinesRequest(IReadOnlyList<Guid>? ExcludedEntryIds, string? Note = null);

public sealed record SetProjectChargeLinesCommand(
    Guid TenantId, Guid ProjectId, Guid ChargeId, long ExpectedVersion, SetProjectChargeLinesRequest Request) : ICommand<ProjectChargeDetailDto>;

public sealed record ConfirmProjectChargeCommand(Guid TenantId, Guid ProjectId, Guid ChargeId, long ExpectedVersion)
    : ICommand<ProjectChargeDetailDto>;

public sealed record DeleteProjectChargeDraftCommand(Guid TenantId, Guid ProjectId, Guid ChargeId, long ExpectedVersion)
    : ICommand<ProjectBillingDto>;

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
        RuleFor(request => request.Note)
            .Must(note => note!.Trim().Length <= ProjectCharge.ClientNoteMaxLength)
            .When(request => request.Note is not null)
            .WithMessage($"La nota admite hasta {ProjectCharge.ClientNoteMaxLength} caracteres.")
            .WithoutNullCharacter("La nota tiene un carácter no permitido.");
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
    IProjectsAuditPublisher auditPublisher,
    ProjectChargeDraftReader draftReader,
    ProjectPreInvoiceGenerator preInvoices)
{
    private const string ExcludedEntriesField = "excludedEntryIds";

    private const string NoteField = "note";

    private static readonly string[] ConfirmedFields =
        ["status", "amounts", "billingCompany", "phases", "excludedEntryIds", "advanceApplied", "advanceChargeId"];

    private static readonly string[] DeletedFields = ["number", "status"];

    /// <summary>Reemplaza las horas desmarcadas y, si <paramref name="note"/> no es <c>null</c>, la nota para el cliente, en un solo guardado. Un id
    /// que no es del borrador es 404 <c>time_entry.not_found</c> y no cambia nada. Sólo se auditan los campos que cambiaron; si nada cambió, no
    /// sube la versión ni audita.</summary>
    internal async Task SetLinesAsync(
        ProjectChargeReference reference, IReadOnlyList<Guid> excluded, string? note, CancellationToken cancellationToken)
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
        List<string> changed = [];
        if (charge.ExcludeEntries(excluded, now))
        {
            changed.Add(ExcludedEntriesField);
        }

        if (note is not null && charge.SetClientNote(note, now))
        {
            changed.Add(NoteField);
        }

        if (changed.Count > 0)
        {
            await SaveAsync(reference.TenantId, charge, ProjectsAuditActions.ChargeLinesSet, [.. changed], now, cancellationToken);
        }
    }

    /// <summary>Confirma el borrador: congela lo que vale ahora, calculado con las mismas horas rastreadas cuya <c>Version</c> sube. Las incluidas
    /// se sostienen; las desmarcadas y las no valorables se sueltan para el siguiente borrador. Si descuenta del anticipo, su cobro sube de
    /// <c>Version</c> (tarjeta 655): quitarle el pago a la vez da 412 a quien pierda. Todo va en un solo guardado.</summary>
    internal async Task ConfirmAsync(ProjectChargeReference reference, CancellationToken cancellationToken)
    {
        var (tenantId, project, _, _) = reference;
        var charge = await ProjectChargeWriter.FindExpectedAsync(charges, reference, cancellationToken);
        charge.EnsureDraft();
        var entries = await timeEntries.ListByChargeForUpdateAsync(tenantId, charge.Id, cancellationToken);
        var all = await charges.ListByProjectAsync(tenantId, project.Id, cancellationToken);
        var view = await draftReader.ReadAsync(tenantId, project, charge, entries, all, cancellationToken);
        var company = view.Company ?? throw ProjectWriteRules.ChargeCompanyRequired();

        var now = clock.UtcNow;
        if (view.Draft.AdvanceApplied > 0m)
        {
            // Con la versión de la foto con que se calculó: si el anticipo cambió desde entonces, 412.
            var advance = await ProjectChargeWriter.FindExpectedAsync(
                charges,
                new ProjectChargeReference(tenantId, project, view.Advance!.ChargeId!.Value, view.Advance.ChargeVersion),
                cancellationToken);
            advance.HoldAsAdvance(now);
        }

        var lines = charge.Confirm(
            view.Draft, new ProjectChargeIssuer(company.Id, company.Name, company.ChargesVat), view.Advance?.ChargeId, now);
        charges.AddLines(lines);
        var included = lines.Select(line => line.TimeEntryId).ToHashSet();
        foreach (var entry in entries)
        {
            if (included.Contains(entry.Id))
            {
                project.HoldTimeEntry(entry, charge.Id, now);
            }
            else
            {
                project.ReleaseTimeEntry(entry, charge.Id, now);
            }
        }

        // La prefactura (tarjeta 658) pide su número dentro de una transacción: si el guardado falla, el número vuelve.
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await preInvoices.GenerateIfRequiredAsync(
            tenantId, project.QuotationId is not null, view.Plan.Issuer, charge, now, cancellationToken);

        await SaveAsync(tenantId, charge, ProjectsAuditActions.ChargeConfirmed, ConfirmedFields, now, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Borra el borrador: suelta todas sus horas, que suben su <c>Version</c>, y quita el cobro en el mismo guardado. Su número no se
    /// reutiliza.</summary>
    internal async Task DeleteAsync(ProjectChargeReference reference, CancellationToken cancellationToken)
    {
        var (tenantId, project, _, _) = reference;
        var charge = await ProjectChargeWriter.FindExpectedAsync(charges, reference, cancellationToken);
        charge.EnsureDraft();

        var now = clock.UtcNow;
        foreach (var entry in await timeEntries.ListByChargeForUpdateAsync(tenantId, charge.Id, cancellationToken))
        {
            project.ReleaseTimeEntry(entry, charge.Id, now);
        }

        charges.Remove(charge);
        await SaveAsync(tenantId, charge, ProjectsAuditActions.ChargeDeleted, DeletedFields, now, cancellationToken);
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
            command.Request.Note,
            cancellationToken);
        return await detailComposer.ComposeAsync(command.TenantId, project, command.ChargeId, cancellationToken);
    }
}

/// <summary>
/// Confirma el borrador (tarjeta 651). El endpoint exige <c>If-Match</c> (428) antes del handler. Sin cuerpo. Orden: permiso de cobros (403),
/// proyecto 404 y lo de <see cref="ProjectChargeDraftWriter.ConfirmAsync"/>. Responde 200 con el detalle congelado.
/// </summary>
public sealed class ConfirmProjectChargeHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ProjectChargeDraftWriter writer,
    ProjectChargeDetailComposer detailComposer)
    : ICommandHandler<ConfirmProjectChargeCommand, ProjectChargeDetailDto>
{
    public async Task<ProjectChargeDetailDto> HandleAsync(ConfirmProjectChargeCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        await writer.ConfirmAsync(
            new ProjectChargeReference(command.TenantId, project, command.ChargeId, command.ExpectedVersion), cancellationToken);
        return await detailComposer.ComposeAsync(command.TenantId, project, command.ChargeId, cancellationToken);
    }
}

/// <summary>
/// Borra el borrador (tarjeta 651). El endpoint exige <c>If-Match</c> (428) antes del handler. Orden: permiso de cobros (403), proyecto 404 y lo de
/// <see cref="ProjectChargeDraftWriter.DeleteAsync"/>. Responde 200 con el plan de cobro, el mismo de <c>GET …/billing</c>: el cobro ya no existe
/// y la pantalla vuelve al plan sin otro viaje.
/// </summary>
public sealed class DeleteProjectChargeDraftHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IProjectRepository projects,
    IProjectBillingSettingsRepository settingsRepository,
    ProjectBillingPlanReader planReader,
    ProjectChargeDraftWriter writer,
    ProjectBillingComposer billingComposer)
    : ICommandHandler<DeleteProjectChargeDraftCommand, ProjectBillingDto>
{
    public async Task<ProjectBillingDto> HandleAsync(DeleteProjectChargeDraftCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        await writer.DeleteAsync(
            new ProjectChargeReference(command.TenantId, project, command.ChargeId, command.ExpectedVersion), cancellationToken);

        var plan = await planReader.ReadAsync(command.TenantId, project, cancellationToken);
        var settings = await settingsRepository.FindAsync(command.TenantId, project.Id, cancellationToken);
        var today = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).Today;
        return await billingComposer.ComposeAsync(command.TenantId, project, plan, settings, today, cancellationToken);
    }
}

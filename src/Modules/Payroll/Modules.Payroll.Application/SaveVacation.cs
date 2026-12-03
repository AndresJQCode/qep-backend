using System.Globalization;
using BuildingBlocks.Application;
using FluentValidation;
using Modules.Payroll.Domain;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

public sealed record CreateVacationCommand(Guid TenantId, Guid CompanyId, Guid EmployeeId, VacationRequest Request)
    : ICommand<IReadOnlyList<VacationDto>>;

/// <param name="IfMatch">La versión de las vacaciones que la pantalla cargó; crudo: el caso de uso lo lee ya autorizado.</param>
public sealed record UpdateVacationCommand(
    Guid TenantId, Guid CompanyId, Guid EmployeeId, Guid VacationId, VacationRequest Request, string? IfMatch)
    : ICommand<IReadOnlyList<VacationDto>>;

/// <summary>Lo que comparten crear y editar: de la solicitud ya validada a lo que se guarda.</summary>
internal static class VacationWrites
{
    /// <summary>
    /// Lo que la solicitud ya validada dice de la forma: tipo, origen, fechas y días compensados. Una compensada termina el mismo día
    /// que se paga (spec 2026-12-03, «Dominio»).
    /// </summary>
    public static (VacationKind Kind, VacationOrigin Origin, DateOnly Start, DateOnly End, decimal? CompensatedDays) ShapeOf(
        VacationRequest request)
    {
        VacationRequestValidator.KindOf(request, out var kind);
        var origin = Enum.Parse<VacationOrigin>(request.Origin!);
        var start = request.StartDate!.Value;
        return kind == VacationKind.Compensated
            ? (kind, origin, start, start, request.CompensatedDays)
            : (kind, origin, start, request.EndDate!.Value, null);
    }

    /// <summary>
    /// Los días hábiles que se guardan: los calculados con <c>Qep</c>, los tecleados (los de Siigo) con <c>External</c>, ninguno con
    /// una compensada.
    /// </summary>
    public static int BusinessDaysOf(VacationKind kind, VacationOrigin origin, VacationRequest request, VacationFacts facts) =>
        kind == VacationKind.Compensated ? 0 : origin == VacationOrigin.Qep ? facts.ComputedBusinessDays : request.BusinessDays!.Value;

    /// <summary>Una compensada no tiene regreso: es la fecha de pago.</summary>
    public static DateOnly ReturnDateOf(VacationKind kind, DateOnly start, VacationFacts facts) =>
        kind == VacationKind.Compensated ? start : facts.ReturnDate;

    /// <summary>Un monto ausente vale 0, salvo el pago de vacaciones, que sigue nulo: entonces el valor del día sale del salario.</summary>
    public static IReadOnlyList<ExternalVacationMonth> MonthsOf(VacationRequest request) =>
        (request.ExternalMonths ?? [])
            .Select(month => new ExternalVacationMonth(
                DateOnly.ParseExact(month.Month! + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture),
                month.VacationPay,
                month.HealthAdvance ?? 0m,
                month.PensionAdvance ?? 0m,
                month.SolidarityFundAdvance ?? 0m))
            .OrderBy(month => month.Month)
            .ToList();

    /// <summary>
    /// El solapamiento con las demás del empleado en la empresa, ignorando <paramref name="ignored"/> (la que se edita). La base lo
    /// frena también (<c>EX_vacations_no_overlap</c>) para dos registros simultáneos que esta lectura no ve.
    /// </summary>
    public static void EnsureNoOverlap(
        IEnumerable<Vacation> others, IEnumerable<Absence> absences, VacationId? ignored, DateOnly start, DateOnly end, VacationKind kind) =>
        PayrollConflicts.Run(() =>
        {
            // A compensated vacation takes no days: it never overlaps, and two in the same quincena are allowed. An enjoyed one does
            // not see the compensated others either (Vacation.Overlaps).
            if (kind == VacationKind.Compensated)
            {
                return;
            }

            // An absence in the same days is the same conflict for the screen: the days cannot be vacation and absence at once.
            if (others.Any(other => other.Id != ignored && other.Overlaps(start, end)))
            {
                throw new PayrollDomainException(
                    PayrollErrorCodes.VacationOverlap, "The employee already has vacations that overlap those dates.");
            }

            if (absences.Any(absence => absence.Overlaps(start, end)))
            {
                throw new PayrollDomainException(
                    PayrollErrorCodes.VacationOverlap, "The employee already has an absence that overlaps those dates.");
            }
        });
}

public sealed class CreateVacationHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    VacationRules rules,
    IVacationRepository vacations,
    IAbsenceRepository absences,
    VacationLocks locks,
    VacationComposer composer,
    PeriodActors actors,
    IPayrollUnitOfWork unitOfWork,
    IPayrollAuditPublisher auditPublisher,
    IValidator<VacationRequest> validator)
    : ICommandHandler<CreateVacationCommand, IReadOnlyList<VacationDto>>
{
    public async Task<IReadOnlyList<VacationDto>> HandleAsync(CreateVacationCommand command, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken,
            PayrollPermissions.PeriodRead, PayrollPermissions.PeriodManage);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var request = command.Request;
        var (kind, origin, start, end, compensatedDays) = VacationWrites.ShapeOf(request);
        var facts = await rules.CheckAsync(
            command.TenantId, command.CompanyId, command.EmployeeId, origin, start, end, cancellationToken, kind);

        var today = await vacations.ListByEmployeeAsync(command.TenantId, command.CompanyId, command.EmployeeId, cancellationToken);
        VacationWrites.EnsureNoOverlap(
            today, await absences.ListByEmployeeAsync(command.TenantId, command.CompanyId, command.EmployeeId, cancellationToken), null, start, end, kind);

        var now = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).UtcNow;
        var created = Vacation.Create(
            VacationId.New(), command.TenantId, command.CompanyId, command.EmployeeId, origin, start, end,
            VacationWrites.BusinessDaysOf(kind, origin, request, facts), VacationWrites.ReturnDateOf(kind, start, facts),
            request.PreviousMonthIbc, VacationWrites.MonthsOf(request), now, kind, compensatedDays);

        await locks.EnsureUnlockedAsync(command.TenantId, command.CompanyId, command.EmployeeId, today, [.. today, created], cancellationToken);
        vacations.Add(created);
        await locks.MarkReachedOutdatedAsync(
            command.TenantId, command.CompanyId, [created], await actors.CurrentAsync(command.TenantId, cancellationToken), now, cancellationToken);

        // Sólo nombres de campo, nunca valores (audit.entries).
        PayrollSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, PayrollAuditActions.VacationCreated,
            PayrollAuditActions.Resources.Vacation, created.Id.ToString(),
            ["kind", "origin", "startDate", "endDate", "previousMonthIbc", "businessDays", "externalMonths", "compensatedDays"], now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ListAsync(command.TenantId, command.CompanyId, command.EmployeeId, cancellationToken);
    }
}

public sealed class UpdateVacationHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    VacationRules rules,
    IVacationRepository vacations,
    IAbsenceRepository absences,
    VacationLocks locks,
    VacationComposer composer,
    PeriodActors actors,
    IPayrollUnitOfWork unitOfWork,
    IPayrollAuditPublisher auditPublisher,
    IValidator<VacationRequest> validator)
    : ICommandHandler<UpdateVacationCommand, IReadOnlyList<VacationDto>>
{
    public async Task<IReadOnlyList<VacationDto>> HandleAsync(UpdateVacationCommand command, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken,
            PayrollPermissions.PeriodRead, PayrollPermissions.PeriodManage);
        var expectedVersion = PayrollIfMatch.Require(command.IfMatch);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        // The repository filters by tenant and id only: the company and the employee of the route must be the vacation's own.
        var found = await vacations.FindAsync(command.TenantId, new VacationId(command.VacationId), cancellationToken);
        if (found is null || found.CompanyId != command.CompanyId || found.EmployeeId != command.EmployeeId)
        {
            throw PayrollNotFound.Vacation(command.VacationId);
        }

        PayrollSupport.EnsureVersion(found.Version, expectedVersion);

        var request = command.Request;
        var (kind, origin, start, end, compensatedDays) = VacationWrites.ShapeOf(request);
        var facts = await rules.CheckAsync(
            command.TenantId, command.CompanyId, command.EmployeeId, origin, start, end, cancellationToken, kind);

        var today = await vacations.ListByEmployeeAsync(command.TenantId, command.CompanyId, command.EmployeeId, cancellationToken);
        VacationWrites.EnsureNoOverlap(
            today, await absences.ListByEmployeeAsync(command.TenantId, command.CompanyId, command.EmployeeId, cancellationToken), found.Id, start, end, kind);

        var now = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).UtcNow;
        var businessDays = VacationWrites.BusinessDaysOf(kind, origin, request, facts);
        var returnDate = VacationWrites.ReturnDateOf(kind, start, facts);
        var months = VacationWrites.MonthsOf(request);

        // The vacation as it would be, not saved: the lock plans the quincenas with it before anything is written.
        var replacement = Vacation.Create(
            found.Id, command.TenantId, command.CompanyId, command.EmployeeId, origin, start, end, businessDays, returnDate,
            request.PreviousMonthIbc, months, now, kind, compensatedDays);
        var after = today.Select(item => item.Id == found.Id ? replacement : item).ToList();
        await locks.EnsureUnlockedAsync(command.TenantId, command.CompanyId, command.EmployeeId, today, after, cancellationToken);

        var changed = new List<string>(8);
        PayrollSupport.Diff(changed, "kind", found.Kind, kind);
        PayrollSupport.Diff(changed, "origin", found.Origin, origin);
        PayrollSupport.Diff(changed, "startDate", found.StartDate, start);
        PayrollSupport.Diff(changed, "endDate", found.EndDate, end);
        PayrollSupport.Diff(changed, "previousMonthIbc", found.PreviousMonthIbc, request.PreviousMonthIbc);
        PayrollSupport.Diff(changed, "businessDays", found.BusinessDays, businessDays);
        if (!found.ExternalMonths.SequenceEqual(months))
        {
            changed.Add("externalMonths");
        }

        PayrollSupport.Diff(changed, "compensatedDays", found.CompensatedDays, compensatedDays);

        // What the old range reached and what the new one reaches both stop being up to date.
        var old = today.Single(item => item.Id == found.Id);
        found.Update(origin, start, end, businessDays, returnDate, request.PreviousMonthIbc, months, now, kind, compensatedDays);
        await locks.MarkReachedOutdatedAsync(
            command.TenantId, command.CompanyId, [old, replacement], await actors.CurrentAsync(command.TenantId, cancellationToken), now, cancellationToken);

        PayrollSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, PayrollAuditActions.VacationUpdated,
            PayrollAuditActions.Resources.Vacation, found.Id.ToString(), changed, now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ListAsync(command.TenantId, command.CompanyId, command.EmployeeId, cancellationToken);
    }
}

using System.Globalization;
using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Inbound;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>Body of <c>PUT …/wms/settings/shifts</c> (spec 2026-12-01 §7.2). Both values are optional (a missing one keeps its value) and
/// come as <c>int</c> so that a value out of range is a 422 with the field, not a binding error. A missing <c>version</c> is <c>0</c>.</summary>
public sealed record UpdateShiftSettingsRequest(int? ShiftGraceMinutes, int? MaxShiftMinutes, long Version);

public sealed record UpdateShiftSettingsCommand(Guid TenantId, int? ShiftGraceMinutes, int? MaxShiftMinutes, long Version)
    : ICommand<WmsSettingsDto>
{
    public static UpdateShiftSettingsCommand From(Guid tenantId, UpdateShiftSettingsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, request.ShiftGraceMinutes, request.MaxShiftMinutes, request.Version);
    }
}

/// <summary>Spec §7.2: <c>errors["shiftGraceMinutes"]</c> fuera de 0–120 y <c>errors["maxShiftMinutes"]</c> fuera de 60–960.</summary>
public sealed class UpdateShiftSettingsValidator : AbstractValidator<UpdateShiftSettingsCommand>
{
    public UpdateShiftSettingsValidator()
    {
        RuleFor(command => command.Version).GreaterThanOrEqualTo(0);

        RuleFor(command => command.ShiftGraceMinutes)
            .InclusiveBetween(WmsSettings.MinShiftGraceMinutes, WmsSettings.MaxShiftGraceMinutes)
            .When(command => command.ShiftGraceMinutes is not null)
            .OverridePropertyName("shiftGraceMinutes")
            .WithMessage($"La tolerancia va de {WmsSettings.MinShiftGraceMinutes} a {WmsSettings.MaxShiftGraceMinutes} minutos.");

        RuleFor(command => command.MaxShiftMinutes)
            .InclusiveBetween(WmsSettings.MinMaxShiftMinutes, WmsSettings.MaxMaxShiftMinutes)
            .When(command => command.MaxShiftMinutes is not null)
            .OverridePropertyName("maxShiftMinutes")
            .WithMessage($"La duración máxima del turno va de {WmsSettings.MinMaxShiftMinutes} a {WmsSettings.MaxMaxShiftMinutes} minutos.");
    }
}

/// <summary>
/// <c>PUT /settings/shifts</c> (spec 2026-12-01 §7.2): tolerancia y duración máxima del tenant, con <c>wms.task.manage</c> (D-6). Ruta propia y
/// no campos de <c>/settings/assignment</c> porque la consola los muestra en otra sección; la <c>version</c> es la de la fila de
/// <c>wms.settings</c> (<c>0</c> la crea; vieja, 412; dos creaciones a la vez chocan en <c>PK_settings</c>, el mismo 412). Repetir lo mismo es
/// 200 sin subirla y sin auditar; la auditoría atómica (<c>wms.settings.updated</c>) lleva sólo lo que cambió. La tolerancia mueve el cierre de
/// los turnos ya abiertos; la duración máxima rige desde el siguiente turno (spec §4.4).
/// </summary>
public sealed class UpdateShiftSettingsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWmsSettingsRepository settings,
    ITaskAssignmentModeRepository modes,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IValidator<UpdateShiftSettingsCommand> validator)
    : ICommandHandler<UpdateShiftSettingsCommand, WmsSettingsDto>
{
    public async Task<WmsSettingsDto> HandleAsync(UpdateShiftSettingsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.TaskManage, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        var now = clock.UtcNow;
        var row = await settings.FindForUpdateAsync(command.TenantId, cancellationToken);
        WmsVersions.Ensure(row?.Version ?? 0, command.Version);

        var created = row is null;
        if (row is null)
        {
            row = WmsSettings.Create(command.TenantId, now);
            settings.Add(row);
        }

        var grace = (short)(command.ShiftGraceMinutes ?? row.ShiftGraceMinutes);
        var max = (short)(command.MaxShiftMinutes ?? row.MaxShiftMinutes);
        var (graceBefore, maxBefore) = (row.ShiftGraceMinutes, row.MaxShiftMinutes);
        var changed = new Dictionary<string, string?>();
        if (row.SetShiftLimits(grace, max))
        {
            if (graceBefore != grace)
            {
                changed["shiftGraceMinutes"] = grace.ToString(CultureInfo.InvariantCulture);
            }

            if (maxBefore != max)
            {
                changed["maxShiftMinutes"] = max.ToString(CultureInfo.InvariantCulture);
            }
        }

        if (created || changed.Count > 0)
        {
            if (!created)
            {
                row.MarkChanged(now);
            }

            auditRecorder.Record(
                command.TenantId,
                executionContext.SubjectId,
                WmsActorType.Human,
                SettingsUpdated,
                Resources.Settings,
                command.TenantId.ToString(),
                changed,
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return WmsSettingsDto.Of(row, await modes.FindAsync(command.TenantId, cancellationToken));
    }
}

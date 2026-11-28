using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Inbound;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>
/// Spec WMS 2026-11-28 §4.7 (cambio aprobado por el owner el 2026-11-28): the tenant's <c>wms.settings</c> row as the screen draws it. A
/// tenant without a row gets every switch at its default and <c>version = 0</c>, which is what the first <c>PUT</c> sends back to create it.
/// <see cref="UrgentFreeTaskPush"/> travels by name (<c>Off</c> or <c>WarehouseOperators</c>), like the other enums: the dictionary is
/// the screen's. <see cref="ReceivingEnabled"/> is the stored switch, not the effective gate (that one also asks for the <c>wms</c> module).
/// </summary>
public sealed record WmsSettingsDto(bool ReceivingEnabled, string UrgentFreeTaskPush, long Version)
{
    public static WmsSettingsDto Defaults { get; } = new(false, nameof(UrgentFreeTaskPushMode.Off), 0);

    public static WmsSettingsDto Of(WmsSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return new(settings.ReceivingEnabled, settings.UrgentFreeTaskPush.ToString(), settings.Version);
    }
}

public sealed record GetWmsSettingsQuery(Guid TenantId) : IQuery<WmsSettingsDto>;

/// <summary>Reading needs <c>wms.document.read</c>, the permission of the board that shows the setting.</summary>
public sealed class GetWmsSettingsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWmsSettingsRepository settings)
    : IQueryHandler<GetWmsSettingsQuery, WmsSettingsDto>
{
    public async Task<WmsSettingsDto> HandleAsync(GetWmsSettingsQuery query, CancellationToken cancellationToken)
    {
        await authorization.EnsureAsync(executionContext, query.TenantId, WmsPermissions.DocumentRead, ct: cancellationToken);

        var row = await settings.FindAsync(query.TenantId, cancellationToken);
        return row is null ? WmsSettingsDto.Defaults : WmsSettingsDto.Of(row);
    }
}

/// <summary>Body of <c>PUT …/wms/settings/task-push</c>. A missing <c>version</c> is read as <c>0</c>: the same 412 as a stale one once the
/// row exists, and the creation when it does not.</summary>
public sealed record UpdateTaskPushRequest(string? UrgentFreeTaskPush, long Version);

public sealed record UpdateTaskPushSettingCommand(Guid TenantId, string UrgentFreeTaskPush, long Version) : ICommand<WmsSettingsDto>
{
    public static UpdateTaskPushSettingCommand From(Guid tenantId, UpdateTaskPushRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new(tenantId, request.UrgentFreeTaskPush ?? string.Empty, request.Version);
    }
}

public sealed class UpdateTaskPushSettingValidator : AbstractValidator<UpdateTaskPushSettingCommand>
{
    public UpdateTaskPushSettingValidator()
    {
        RuleFor(command => command.UrgentFreeTaskPush)
            .Must(value => UrgentFreeTaskPushModes.TryParse(value, out _))
            .OverridePropertyName("urgentFreeTaskPush")
            .WithMessage("El valor debe ser Off o WarehouseOperators.");
    }
}

/// <summary>
/// Changing the switch needs <c>wms.task.manage</c> (the supervisor's permission). The row's <c>version</c> comes in the body, like the
/// other WMS writes: <c>0</c> creates the row, anything else must be the current one (412). Two requests creating it at once lose to the
/// primary key, which <c>WmsUnitOfWork</c> turns into the same 412. The audit entry commits atomically with the change.
/// </summary>
public sealed class UpdateTaskPushSettingHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWmsSettingsRepository settings,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IValidator<UpdateTaskPushSettingCommand> validator)
    : ICommandHandler<UpdateTaskPushSettingCommand, WmsSettingsDto>
{
    public async Task<WmsSettingsDto> HandleAsync(UpdateTaskPushSettingCommand command, CancellationToken cancellationToken)
    {
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.TaskManage, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        // The validator already refused anything else; the check keeps the handler honest if it is ever called without it.
        if (!UrgentFreeTaskPushModes.TryParse(command.UrgentFreeTaskPush, out var mode))
        {
            throw new ArgumentOutOfRangeException(nameof(command), "The task push mode is not valid.");
        }

        var now = clock.UtcNow;
        var row = await settings.FindForUpdateAsync(command.TenantId, cancellationToken);
        WmsSettings saved;
        if (row is null)
        {
            WmsVersions.Ensure(0, command.Version);
            saved = WmsSettings.CreateWithTaskPush(command.TenantId, mode, now);
            settings.Add(saved);
        }
        else
        {
            WmsVersions.Ensure(row.Version, command.Version);
            row.SetUrgentFreeTaskPush(mode, now);
            saved = row;
        }

        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            SettingsUpdated,
            Resources.Settings,
            command.TenantId.ToString(),
            new Dictionary<string, string?> { ["urgentFreeTaskPush"] = saved.UrgentFreeTaskPush.ToString() },
            now);

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return WmsSettingsDto.Of(saved);
    }
}

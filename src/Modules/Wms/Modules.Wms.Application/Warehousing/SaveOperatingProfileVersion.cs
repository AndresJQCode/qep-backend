using System.Globalization;
using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>
/// <c>POST /warehouses/{warehouseId}/operating-profile/versions</c> (spec 2026-12-07 §3.4). Aplanado (S25): la clave del mapa
/// <c>errors</c> es <c>profile.…</c> y no <c>request.profile.…</c>. El perfil llega sin validar: lo revisa
/// <see cref="OperatingProfileValidator"/> y, si falla, el handler lanza <c>WmsDomainException</c> con el mapa por campo.
/// </summary>
public sealed record SaveOperatingProfileVersionCommand(
    Guid TenantId,
    Guid WarehouseId,
    OperatingProfileSettingsRequest? Profile,
    bool Activate) : ICommand<OperatingProfileDto>
{
    public static SaveOperatingProfileVersionCommand From(Guid tenantId, Guid warehouseId, SaveOperatingProfileRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new(tenantId, warehouseId, request.Profile, request.Activate);
    }
}

/// <summary>
/// Guarda una versión nueva (spec 2026-12-07 §5.4). Ruta IK. Orden: permiso → bodega del tenant (403) → membresía de quien llama →
/// forma (422 <c>invalid</c>) → cortes repetidos → objetivos → referencias (todo sin transacción: una petición inválida no espera a
/// otra) → transacción y candado <c>operating-profile:{warehouseId}</c> → número siguiente → si activa, reemplaza la anterior y la
/// envía antes de insertar la nueva (el índice parcial de «una activa por bodega» no le dice a EF en qué orden escribir) → auditoría →
/// enviar, componer, recibo y guardar. Activar no crea ni cambia tareas.
/// </summary>
public sealed class SaveOperatingProfileVersionHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    WmsCaller caller,
    IWarehouseRepository warehouses,
    IValidator<SaveOperatingProfileVersionCommand> validator,
    OperatingProfileReferences references,
    IOperatingProfileRepository versions,
    OperatingProfileComposer composer,
    IWmsUnitOfWork unitOfWork,
    IOperationReceipts receipts,
    IWmsAuditRecorder auditRecorder,
    IClock clock)
    : ICommandHandler<SaveOperatingProfileVersionCommand, OperatingProfileDto>
{
    private const string InvalidMessage = "El perfil tiene datos que corregir.";
    private static readonly string[] RepeatedCutoff = ["Ese horario de corte está repetido."];

    public async Task<OperatingProfileDto> HandleAsync(SaveOperatingProfileVersionCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.IntelligenceManage, warehouseId: command.WarehouseId, ct: cancellationToken);
        // Con el árbol de ubicaciones: las zonas se comprueban contra él.
        var warehouse = await warehouses.GetAsync(command.TenantId, new WarehouseId(command.WarehouseId), cancellationToken)
            ?? throw WmsAuthorization.Denied();
        var member = await caller.RequireAsync(command.TenantId, cancellationToken);

        var settings = await EnsureValidAsync(command, warehouse, cancellationToken);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync($"operating-profile:{command.WarehouseId:N}", cancellationToken);

        var number = await versions.MaxNumberAsync(command.TenantId, command.WarehouseId, cancellationToken) + 1;
        var now = clock.UtcNow;
        var version = OperatingProfileVersion.Save(
            Guid.CreateVersion7(), command.TenantId, command.WarehouseId, number, settings, member, now);

        int? previousNumber = null;
        if (command.Activate)
        {
            var previous = await versions.FindActiveAsync(command.TenantId, command.WarehouseId, cancellationToken);
            if (previous is not null)
            {
                previousNumber = previous.Number;
                previous.Supersede(member, now);
                await unitOfWork.FlushAsync(cancellationToken);
            }

            version.Activate(member, now);
        }

        versions.Add(version);
        Audit(command, version, OperatingProfileSaved, now, ("activate", command.Activate ? "true" : "false"));
        if (command.Activate)
        {
            Audit(
                command,
                version,
                OperatingProfileActivated,
                now,
                ("previousActiveNumber", previousNumber?.ToString(CultureInfo.InvariantCulture)));
        }

        // Enviado antes de componer: la lectura trae la versión recién guardada.
        await unitOfWork.FlushAsync(cancellationToken);
        var dto = await composer.ComposeAsync(command.TenantId, command.WarehouseId, cancellationToken);
        receipts.Record(dto);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return dto;
    }

    /// <summary>Forma, cortes repetidos, objetivos y referencias, en ese orden y cada uno con su código; todos llevan <c>errors</c>
    /// por campo, que es el único 422 que el formulario sabe leer para marcar el input.</summary>
    private async Task<OperatingProfileSettings> EnsureValidAsync(
        SaveOperatingProfileVersionCommand command, Warehouse warehouse, CancellationToken cancellationToken)
    {
        var result = await validator.ValidateAsync(command, cancellationToken);
        if (!result.IsValid)
        {
            throw Invalid(result.Errors
                .GroupBy(failure => failure.PropertyName, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Select(failure => failure.ErrorMessage).Distinct().ToArray(), StringComparer.Ordinal));
        }

        // El validador ya exigió el perfil y sus listas.
        var request = command.Profile!;
        var repeated = OperatingProfileChecks.CutoffDuplicates(request.CutoffTimes!);
        if (repeated.Count > 0)
        {
            throw new WmsDomainException(
                WmsErrorCodes.OperatingProfileCutoffDuplicated,
                "Hay horarios de corte repetidos.",
                repeated.ToDictionary(index => $"profile.cutoffTimes[{index}]", _ => RepeatedCutoff, StringComparer.Ordinal));
        }

        if (OperatingProfileChecks.GoalsProblem(request.Goals) is { } goals)
        {
            throw new WmsDomainException(
                WmsErrorCodes.OperatingProfileGoalsIncomplete,
                "Ordena todos los objetivos.",
                new Dictionary<string, string[]>(StringComparer.Ordinal) { ["profile.goals"] = [goals] });
        }

        var settings = OperatingProfileMapper.ToSettings(request);
        var problems = await references.FindProblemsAsync(command.TenantId, warehouse, settings, cancellationToken);
        return problems.Count == 0 ? settings : throw Invalid(problems);
    }

    private static WmsDomainException Invalid(IReadOnlyDictionary<string, string[]> errors) =>
        new(WmsErrorCodes.OperatingProfileInvalid, InvalidMessage, errors);

    private void Audit(
        SaveOperatingProfileVersionCommand command,
        OperatingProfileVersion version,
        string action,
        DateTimeOffset now,
        (string Name, string? Value) extra) =>
        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            action,
            Resources.OperatingProfile,
            version.Id.ToString(),
            new Dictionary<string, string?>
            {
                ["warehouseId"] = command.WarehouseId.ToString(),
                ["number"] = version.Number.ToString(CultureInfo.InvariantCulture),
                [extra.Name] = extra.Value,
            },
            now);
}

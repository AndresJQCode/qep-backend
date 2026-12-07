using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Lo que cambia de una llamada de IA a otra.</summary>
/// <param name="Question">Sólo en <c>Question</c>, ya redactada: es lo que viaja y lo que se guarda.</param>
/// <param name="Parse">La respuesta del modelo hecha DTO, o <c>null</c> si no sirve.</param>
internal sealed record IntelligenceAiCall<TAnswer>(
    Guid TenantId,
    Guid WarehouseId,
    Guid MemberId,
    IntelligenceAiKind Kind,
    string? Question,
    Guid? ProposalId,
    string Purpose,
    string Instructions,
    string InputJson,
    string OutputSchemaJson,
    Func<string, TAnswer?> Parse,
    Func<TAnswer, Guid, TAnswer> WithRequestId)
    where TAnswer : class;

/// <summary>
/// Spec 2026-12-07 (reubicación asistida por IA) §6.7: lo que comparten las tres rutas de IA. Disponibilidad → una transacción corta
/// con el candado del miembro, su tope y la fila <c>Pending</c> → la llamada <b>fuera</b> de toda transacción → otra transacción que
/// completa la fila y audita. No recibe tareas, ledger, recibos ni propuestas: la IA no puede ejecutar nada. Es público sólo para que
/// Infrastructure lo registre y los handlers lo reciban.
/// </summary>
public sealed class IntelligenceAiRunner(
    IWarehouseAiAnalyst analyst,
    IIntelligenceAiRequestRepository requests,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IExecutionContext executionContext,
    IntelligenceAiLimits limits,
    IClock clock)
{
    private static readonly TimeSpan ProviderRetryAfter = TimeSpan.FromSeconds(30);

    private Guid? _availableTenant;

    /// <summary>422 <c>ai_unavailable</c> sin escribir nada (DV-5). El handler la pide antes de armar el resumen; el runner no la vuelve a
    /// preguntar en la misma petición.</summary>
    internal async Task EnsureAvailableAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        if (_availableTenant == tenantId)
        {
            return;
        }

        if (!(await analyst.DescribeAsync(tenantId, cancellationToken)).Available)
        {
            throw Unavailable();
        }

        _availableTenant = tenantId;
    }

    internal async Task<TAnswer> RunAsync<TAnswer>(IntelligenceAiCall<TAnswer> call, CancellationToken cancellationToken)
        where TAnswer : class
    {
        await EnsureAvailableAsync(call.TenantId, cancellationToken);
        var id = await StartAsync(call, cancellationToken);

        // Sin el token de quien llama (DV-25): el proveedor cobra aunque el cliente corte, así que se espera y se registra. El tope de
        // tiempo lo pone el cliente del proveedor.
        var result = await analyst.AnalyzeAsync(
            new WarehouseAiAsk(
                call.TenantId, call.Purpose, call.Instructions, call.InputJson, call.Question, call.OutputSchemaJson),
            CancellationToken.None);

        var answer = result is { Outcome: WarehouseAiOutcome.Ok, OutputJson: { } json } ? call.Parse(json) : null;
        var (status, errorCode) = result.Outcome switch
        {
            WarehouseAiOutcome.Ok when answer is not null => (IntelligenceAiStatus.Ok, (string?)null),
            WarehouseAiOutcome.Ok or WarehouseAiOutcome.InvalidAnswer =>
                (IntelligenceAiStatus.InvalidAnswer, IntelligenceAiErrorCodes.AiInvalidAnswer),
            WarehouseAiOutcome.Unavailable =>
                (IntelligenceAiStatus.Unavailable, result.Reason ?? IntelligenceAiErrorCodes.AiUnavailable),
            WarehouseAiOutcome.RateLimited => (IntelligenceAiStatus.RateLimited, IntelligenceAiErrorCodes.AiRateLimited),
            _ => (IntelligenceAiStatus.ProviderFailed, result.Reason ?? IntelligenceAiErrorCodes.AiProviderFailed),
        };

        await CompleteAsync(call, id, status, answer is null ? null : Stored(answer), errorCode, result);

        return status switch
        {
            IntelligenceAiStatus.Ok => call.WithRequestId(answer!, id),
            IntelligenceAiStatus.Unavailable => throw Unavailable(),
            IntelligenceAiStatus.RateLimited =>
                throw new IntelligenceAiRateLimitedException(result.RetryAfter ?? ProviderRetryAfter),
            IntelligenceAiStatus.InvalidAnswer => throw new UpstreamServiceException(
                IntelligenceAiErrorCodes.AiInvalidAnswer, "La IA respondió algo que no se puede usar. Intenta de nuevo."),
            _ => throw new UpstreamServiceException(
                IntelligenceAiErrorCodes.AiProviderFailed,
                "No pudimos hablar con el proveedor de IA. Intenta de nuevo en unos minutos."),
        };
    }

    // El candado pone en fila dos preguntas paralelas del mismo miembro: la segunda cuenta la primera.
    private async Task<Guid> StartAsync<TAnswer>(IntelligenceAiCall<TAnswer> call, CancellationToken cancellationToken)
        where TAnswer : class
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync($"intelligence-ai-member:{call.MemberId:N}", cancellationToken);

        var now = clock.UtcNow;
        var times = await requests.ListMemberTimesAsync(
            call.TenantId, call.MemberId, now - IntelligenceAiLimits.Day, cancellationToken);
        if (limits.RetryAfter(times, now) is { } wait)
        {
            throw new IntelligenceAiRateLimitedException(wait);
        }

        var request = IntelligenceAiRequest.Start(
            Guid.CreateVersion7(), call.TenantId, call.WarehouseId, call.Kind, call.MemberId, call.Question, call.ProposalId, now);
        requests.Add(request);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return request.Id;
    }

    // Con CancellationToken.None: lo pagado queda registrado aunque el cliente haya cortado.
    private async Task CompleteAsync<TAnswer>(
        IntelligenceAiCall<TAnswer> call,
        Guid id,
        IntelligenceAiStatus status,
        string? answerJson,
        string? errorCode,
        WarehouseAiResult result)
        where TAnswer : class
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(CancellationToken.None);
        var request = await requests.FindAsync(call.TenantId, call.WarehouseId, id, tracked: true, CancellationToken.None)
            ?? throw new InvalidOperationException("The AI request that was just started is gone.");
        var now = clock.UtcNow;
        request.Complete(
            status, answerJson, errorCode, result.Provider, result.Model, result.InputTokens, result.OutputTokens, now);
        auditRecorder.Record(
            call.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            IntelligenceAiAudit.Called,
            IntelligenceAiAudit.Resource,
            id.ToString(),
            new Dictionary<string, string?>
            {
                ["warehouseId"] = call.WarehouseId.ToString(),
                ["kind"] = call.Kind.ToString(),
                ["status"] = status.ToString(),
                ["proposalId"] = call.ProposalId?.ToString(),
                ["provider"] = result.Provider,
                ["model"] = result.Model,
                ["inputTokens"] = result.InputTokens?.ToString(CultureInfo.InvariantCulture),
                ["outputTokens"] = result.OutputTokens?.ToString(CultureInfo.InvariantCulture),
                ["errorCode"] = errorCode,
            },
            now);
        await unitOfWork.SaveChangesAsync(CancellationToken.None);
    }

    // «El DTO mostrado, sin AiRequestId» (§7.1): el id es el de la fila.
    private static string Stored<TAnswer>(TAnswer answer)
    {
        var node = JsonSerializer.SerializeToNode(answer, JsonSerializerOptions.Web)!.AsObject();
        node.Remove("aiRequestId");
        return node.ToJsonString();
    }

    private static WmsDomainException Unavailable() => new(
        IntelligenceAiErrorCodes.AiUnavailable, "La IA no está disponible en tu organización: usa el motor de reglas.");
}

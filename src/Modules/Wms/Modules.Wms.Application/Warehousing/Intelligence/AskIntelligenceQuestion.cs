using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Aplanado: la clave del mapa <c>errors</c> es <c>Question</c>.</summary>
public sealed record AskIntelligenceQuestionCommand(Guid TenantId, Guid WarehouseId, string? Question)
    : ICommand<IntelligenceAnswerDto>;

/// <summary>De 3 a 500 caracteres recortados. Una de sólo caracteres invisibles quedaría vacía al redactarla: es el mismo error.</summary>
public sealed class AskIntelligenceQuestionValidator : AbstractValidator<AskIntelligenceQuestionCommand>
{
    private const int MinLength = 3;

    public AskIntelligenceQuestionValidator()
    {
        RuleFor(command => command.Question)
            .Must(value => value?.Trim().Length is >= MinLength and <= IntelligenceAiRequest.QuestionMaxLength
                && IntelligenceQuestionText.Redact(value).Length > 0)
            .WithMessage($"Escribe una pregunta de {MinLength} a {IntelligenceAiRequest.QuestionMaxLength} caracteres.");
    }
}

/// <summary>
/// <c>POST /warehouses/{warehouseId}/intelligence/questions</c> (spec 2026-12-07 de la IA §6.8). Orden: permiso → validador → bodega
/// del tenant (403) → membresía → disponibilidad (422) → la foto (422 <c>no_layout</c>; el perfil es opcional) → la pregunta redactada
/// (lo que viaja y lo que se guarda) → llamada. La respuesta es texto y, a lo sumo, parámetros: nada se ejecuta.
/// </summary>
public sealed class AskIntelligenceQuestionHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    WmsCaller caller,
    IWarehouseRepository warehouses,
    RelocationSnapshotLoader loader,
    IntelligenceAiRunner runner,
    IClock clock,
    IValidator<AskIntelligenceQuestionCommand> validator)
    : ICommandHandler<AskIntelligenceQuestionCommand, IntelligenceAnswerDto>
{
    public async Task<IntelligenceAnswerDto> HandleAsync(
        AskIntelligenceQuestionCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.IntelligenceRead, warehouseId: command.WarehouseId, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        await EquipmentRules.EnsureWarehouseAsync(warehouses, command.TenantId, command.WarehouseId, cancellationToken);
        var member = await caller.RequireAsync(command.TenantId, cancellationToken);
        await runner.EnsureAvailableAsync(command.TenantId, cancellationToken);

        var snapshot = await loader.LoadAsync(command.TenantId, command.WarehouseId, clock.UtcNow, cancellationToken);
        var question = IntelligenceQuestionText.Redact(command.Question!);
        var brief = IntelligenceBrief.ForWarehouse(snapshot);
        return await runner.RunAsync(
            new IntelligenceAiCall<IntelligenceAnswerDto>(
                command.TenantId,
                command.WarehouseId,
                member,
                IntelligenceAiKind.Question,
                question,
                ProposalId: null,
                IntelligenceAiPrompts.QuestionPurpose,
                IntelligenceAiPrompts.Question,
                brief.InputJson,
                IntelligenceAiSchemas.Question,
                json => IntelligenceAiAnswers.TryParseQuestion(json, brief),
                (answer, id) => answer with { AiRequestId = id }),
            cancellationToken);
    }
}

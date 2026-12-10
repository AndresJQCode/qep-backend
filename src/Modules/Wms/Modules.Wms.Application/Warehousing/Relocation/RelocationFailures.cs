using BuildingBlocks.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Los errores de las propuestas (spec 2026-12-07 §5.1). El status lo pone el tipo de excepción en
/// <c>ApiExceptionHandler</c>.</summary>
internal static class RelocationFailures
{
    public static WmsDomainException NoActiveProfile() =>
        new(RelocationErrorCodes.NoActiveProfile, "Activa un perfil operativo de la bodega antes de calcular.");

    public static WmsDomainException AiRequestInvalid()
    {
        const string Message = "Esa recomendación no se puede usar: pide una nueva.";
        return new WmsDomainException(
            IntelligenceAiErrorCodes.RelocationAiRequestInvalid,
            Message,
            new Dictionary<string, string[]>(StringComparer.Ordinal) { ["AiRequestId"] = [Message] });
    }

    public static ResourceNotFoundException NotFound() =>
        new(RelocationErrorCodes.ProposalNotFound, "No encontramos esa propuesta en esta bodega.");

    public static ResourceConflictException Stale() =>
        new(RelocationErrorCodes.ProposalStale, "La bodega cambió desde que se calculó la propuesta: vuelve a calcularla.");

    public static ResourceConflictException AlreadyResolved() =>
        new(RelocationErrorCodes.AlreadyResolved, "Esta propuesta ya se aprobó o se descartó.");
}

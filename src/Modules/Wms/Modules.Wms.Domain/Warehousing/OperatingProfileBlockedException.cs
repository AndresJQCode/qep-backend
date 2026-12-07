using BuildingBlocks.Domain;

namespace Modules.Wms.Domain.Warehousing;

/// <summary>
/// 422 de activar una versión con hallazgos <c>Blocking</c> (spec 2026-12-07 §3.3). La extensión <c>findings</c> lleva la lista entera
/// con la forma del diagnóstico (DV-5): el paso 10 dice por qué no activa sin volver a llamarlo. Se arma con diccionarios para que la
/// severidad viaje por nombre y las claves salgan como están escritas.
/// </summary>
public sealed class OperatingProfileBlockedException : DomainException, IHasProblemExtensions
{
    public OperatingProfileBlockedException(IReadOnlyList<DiagnosisFinding> findings)
        : base(WmsErrorCodes.OperatingProfileHasBlockingFindings, "El perfil operativo tiene hallazgos que impiden activarlo.")
    {
        ArgumentNullException.ThrowIfNull(findings);
        ProblemExtensions = new Dictionary<string, object?>
        {
            ["findings"] = findings
                .Select(finding => new Dictionary<string, object?>
                {
                    ["code"] = finding.Code,
                    ["severity"] = finding.Severity.ToString(),
                    ["step"] = finding.Step,
                    ["params"] = finding.Params,
                    ["group"] = finding.Group,
                })
                .ToList(),
        };
    }

    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; }
}

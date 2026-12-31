using System.Text.Json;
using BuildingBlocks.Application;

namespace Modules.Hr.Application;

/// <summary>
/// El cuerpo de <c>POST /hr/sites</c> y <c>PUT /hr/sites/{id}</c>. Todo es anulable para que el validador devuelva el campo y no
/// un 400 de binding. <c>CompanyId</c>: requerido, empresa activa al crear; en el <c>PUT</c> igual a la guardada (la empresa de
/// una sede es fija).
/// </summary>
public sealed record SiteRequest(Guid? CompanyId, string? Name, string? Address, Guid? CityId, string? CompensationFund);

/// <param name="HighRiskPension">Nulo es <c>false</c>.</param>
/// <param name="RiskClass">El nombre del miembro de <c>ArlRiskClass</c>: «III», no «3».</param>
public sealed record WorkplaceRequest(string? Name, Guid? SiteId, string? CiiuCode, string? RiskClass, bool? HighRiskPension);

/// <summary>Área: sólo un nombre. El nombre del cargo se valida con su misma regla.</summary>
public sealed record NamedSettingRequest(string? Name);

/// <summary>
/// El cuerpo de <c>POST /hr/positions</c> y <c>PUT /hr/positions/{id}</c>. Los dos campos distinguen ausente de <c>null</c>: en el
/// <c>PUT</c> ausente conserva, <c>null</c> quita y un valor guarda, así un frontend que sólo manda el nombre no borra nada.
/// </summary>
public sealed record PositionRequest(string? Name)
{
    // Propiedades y no parámetros del constructor: con un valor por defecto en el constructor, /openapi/v1.json responde 500 (ver
    // UpdateTaxRateRequest). JsonFieldType es lo que hace que el OpenAPI publique su tipo.
    [JsonFieldType(typeof(Guid))]
    public JsonElement ReportsToId { get; init; }

    [JsonFieldType(typeof(int))]
    public JsonElement ExamFrequencyMonths { get; init; }
}

using System.Text.Json;
using BuildingBlocks.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// Lee el <c>operationCityId</c> de un cuerpo (plan P1, spec ReteICA por empresa §9.4): ausente es <c>Keep</c>, <c>null</c>
/// es <c>Company</c> («el de la empresa») y un GUID es <c>Explicit</c>. Cualquier otra cosa —un texto que no es GUID, un
/// número, un objeto— es <c>{prefijo}.billing.operation_city_invalid</c>, el mismo código que un municipio que no existe.
/// </summary>
public static class OperationCityChoices
{
    /// <param name="codePrefix"><c>quotation</c> u <c>order</c>.</param>
    public static OperationCityChoice From(JsonElement value, string codePrefix)
    {
        if (!JsonFieldChoice.TryRead(
                value,
                JsonValueKind.String,
                static (JsonElement text, out Guid id) => text.TryGetGuid(out id) && id != Guid.Empty,
                out var field))
        {
            throw new QuotationsDomainException(
                $"{codePrefix}.billing.operation_city_invalid",
                "The operation municipality must be a municipality id or null.");
        }

        if (field.Keeps)
        {
            return OperationCityChoice.Keep;
        }

        return field.Value is { } cityId ? OperationCityChoice.Explicit(cityId) : OperationCityChoice.Company;
    }
}

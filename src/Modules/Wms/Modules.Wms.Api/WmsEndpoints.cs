using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Modules.Wms.Api;

public static class WmsEndpoints
{
    public static IEndpointRouteBuilder MapWmsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        // Tenant en la ruta: la política frena a quien no tiene el permiso y el handler (WmsAuthorization) a quien lo tiene en
        // otro tenant. Cada archivo de endpoints cuelga sus rutas de este grupo, como Pipeline.
        var group = endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/wms")
            .WithTags("Wms");

        // Cualquier ruta que mueva stock puede responder saldo insuficiente: la regla de qué se dice va una sola vez, en el grupo.
        group.AddEndpointFilter(new StockQuantityVisibilityFilter());

        WarehouseEndpoints.Map(group);
        LocationEndpoints.Map(group);
        LayoutEndpoints.Map(group);
        EquipmentEndpoints.Map(group);
        OperatingProfileEndpoints.Map(group);
        OwnerEndpoints.Map(group);
        UomEndpoints.Map(group);
        VariantProfileEndpoints.Map(group);
        RfidTagEndpoints.Map(group);
        RfidCountEndpoints.Map(group);
        StockEndpoints.Map(group);
        AdjustmentEndpoints.Map(group);
        ImportEndpoints.Map(group);
        TaskEndpoints.Map(group);
        IncidentEndpoints.Map(group);
        InboundEndpoints.Map(group);
        OutboundEndpoints.Map(group);
        InventoryEventStopEndpoints.Map(group);
        SettingsEndpoints.Map(group);
        AvailabilityEndpoints.Map(group);
        ShiftEndpoints.Map(group);
        HandlingUnitEndpoints.Map(group);
        ProductivityEndpoints.Map(group);
        RelocationEndpoints.Map(group);
        IntelligenceAiEndpoints.Map(group);

        return endpoints;
    }
}

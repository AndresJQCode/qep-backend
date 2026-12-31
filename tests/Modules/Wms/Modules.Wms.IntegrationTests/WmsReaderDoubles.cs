using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Wms.Application;

namespace Modules.Wms.IntegrationTests;

/// <summary>
/// Los lectores de Quotations y Purchases de un host del pool: el préstamo pone su doble y, sin doble, responde el adaptador real de
/// Bootstrapper. El pool llama <see cref="Reset"/> al devolver el par. Sin esto, cada prueba que cambia sólo estos dos puertos
/// pagaría un host propio.
/// </summary>
internal sealed class WmsReaderDoubles
{
    public IWmsOrderReader? Orders { get; set; }

    public IWmsPurchaseOrderReader? PurchaseOrders { get; set; }

    public void Reset()
    {
        Orders = null;
        PurchaseOrders = null;
    }

    public void Install(IServiceCollection services)
    {
        var realOrders = RealTypeOf<IWmsOrderReader>(services);
        var realPurchaseOrders = RealTypeOf<IWmsPurchaseOrderReader>(services);
        services.RemoveAll<IWmsOrderReader>();
        services.RemoveAll<IWmsPurchaseOrderReader>();
        services.AddScoped<IWmsOrderReader>(provider =>
            Orders ?? (IWmsOrderReader)ActivatorUtilities.CreateInstance(provider, realOrders));
        services.AddScoped<IWmsPurchaseOrderReader>(provider =>
            PurchaseOrders ?? (IWmsPurchaseOrderReader)ActivatorUtilities.CreateInstance(provider, realPurchaseOrders));
    }

    private static Type RealTypeOf<TPort>(IServiceCollection services) =>
        services.Last(descriptor => descriptor.ServiceType == typeof(TPort)).ImplementationType!;
}

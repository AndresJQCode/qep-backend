using Modules.Quotations.Domain;
using Modules.Reporting.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>
/// El filtro «origen» de los reportes se redeclara en Reporting (no referencia Quotations): cada valor tiene que llegar al
/// <see cref="OrderSource"/> que filtra. Un origen nuevo sin mapeo tumba el reporte con una excepción.
/// </summary>
public sealed class OrdersReportSourceTests
{
    [Fact]
    public void WholesaleFilterMapsToTheWholesaleSource()
    {
        Assert.Equal(OrderSource.Wholesale, OrdersReportSource.MapSource(OrderSourceFilter.Wholesale));
        Assert.Equal(OrderSource.Wholesale, MarginReportSource.MapSource(OrderSourceFilter.Wholesale));
    }

    [Fact]
    public void EveryFilterMapsWithoutThrowing()
    {
        foreach (var filter in Enum.GetValues<OrderSourceFilter>())
        {
            var orders = OrdersReportSource.MapSource(filter);
            if (filter == OrderSourceFilter.Project)
            {
                // El margen no acepta Project (spec 666, D-9): el validador lo rechaza y el mapeo lanza.
                Assert.Throws<ArgumentOutOfRangeException>(() => MarginReportSource.MapSource(filter));
                continue;
            }

            Assert.Equal(orders, MarginReportSource.MapSource(filter));
        }
    }

    [Fact]
    public void ProjectIsNotAnOrderSource()
    {
        Assert.Null(OrdersReportSource.MapSource(OrderSourceFilter.Project));
        Assert.Throws<ArgumentOutOfRangeException>(() => MarginReportSource.MapSource(OrderSourceFilter.Project));
    }
}

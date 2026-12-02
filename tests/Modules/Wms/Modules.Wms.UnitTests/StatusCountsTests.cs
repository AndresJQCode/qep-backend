using System.Text.Json;
using Modules.Wms.Application;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.UnitTests;

/// <summary>G-9: los conteos por estado de las pestañas. Siempre vienen todos, también en cero, con el nombre del estado como clave
/// y <c>all</c> como la suma (mismo estilo que <c>PurchaseOrderStatusCountsDto</c>).</summary>
public sealed class StatusCountsTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public void AdjustmentCountsComeCompleteInZeroAndAllIsTheSum()
    {
        var empty = AdjustmentStatusCountsDto.From(new Dictionary<AdjustmentStatus, int>());
        var some = AdjustmentStatusCountsDto.From(
            new Dictionary<AdjustmentStatus, int> { [AdjustmentStatus.Proposed] = 2, [AdjustmentStatus.Posted] = 5 });

        Assert.Equal(new AdjustmentStatusCountsDto(0, 0, 0, 0, 0), empty);
        Assert.Equal(new AdjustmentStatusCountsDto(2, 0, 5, 0, 7), some);
    }

    [Fact]
    public void AdjustmentCountsSerializeWithTheStatusNamesAndLowercaseAll()
    {
        var json = JsonSerializer.Serialize(new AdjustmentStatusCountsDto(1, 2, 3, 4, 10), Web);

        Assert.Equal("""{"Proposed":1,"Approved":2,"Posted":3,"Rejected":4,"all":10}""", json);
    }

    [Fact]
    public void TaskCountsComeCompleteInZeroAndAllIsTheSum()
    {
        var empty = TaskStatusCountsDto.From([]);
        var some = TaskStatusCountsDto.From(
            [new TaskStatusCount(WarehouseTaskStatus.Ready, 3), new TaskStatusCount(WarehouseTaskStatus.Done, 4)]);

        Assert.Equal(new TaskStatusCountsDto(0, 0, 0, 0, 0, 0, 0, 0, 0), empty);
        Assert.Equal(new TaskStatusCountsDto(0, 3, 0, 0, 4, 0, 0, 0, 7), some);
    }

    [Fact]
    public void TaskCountsSerializeWithTheStatusNamesAndLowercaseAll()
    {
        var json = JsonSerializer.Serialize(new TaskStatusCountsDto(1, 2, 3, 4, 5, 6, 7, 8, 36), Web);

        Assert.Equal(
            """{"Planned":1,"Ready":2,"Assigned":3,"InProgress":4,"Done":5,"Cancelled":6,"Blocked":7,"NeedsRecovery":8,"all":36}""",
            json);
    }

    // Un estado nuevo en el enum obliga a revisar el registro: la prueba lo canta en vez de dejarlo fuera del total.
    [Fact]
    public void EveryStatusHasItsOwnProperty()
    {
        Assert.Equal(
            Enum.GetNames<AdjustmentStatus>().Append("all").Order(),
            typeof(AdjustmentStatusCountsDto).GetProperties().Select(property => JsonPropertyNameOf(property)).Order());
        Assert.Equal(
            Enum.GetNames<WarehouseTaskStatus>().Append("all").Order(),
            typeof(TaskStatusCountsDto).GetProperties().Select(property => JsonPropertyNameOf(property)).Order());
    }

    private static string JsonPropertyNameOf(System.Reflection.PropertyInfo property) =>
        ((System.Text.Json.Serialization.JsonPropertyNameAttribute)Attribute.GetCustomAttribute(
            property, typeof(System.Text.Json.Serialization.JsonPropertyNameAttribute))!).Name;
}

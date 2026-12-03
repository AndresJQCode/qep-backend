using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Modules.Wms.Domain.Availability;
using Modules.Wms.Infrastructure.Persistence;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>Spec 2026-11-30 §4.5: las dos tablas de R1, sus claves, índices y <c>CHECK</c>, leídos del modelo de EF sin abrir una base.</summary>
public sealed class OperatorAvailabilityMappingTests
{
    private static WmsDbContext Context() =>
        new(new DbContextOptionsBuilder<WmsDbContext>()
            .UseNpgsql("Host=localhost;Database=none", npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", WmsDbContext.Schema))
            .Options);

    [Fact]
    public void TheStateTableIsKeyedByMembershipWithTheChecksOfTheSpec()
    {
        using var context = Context();
        var entity = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(OperatorAvailability))!;

        Assert.Equal("operator_availability", entity.GetTableName());
        Assert.Equal("wms", entity.GetSchema());
        Assert.Equal(["tenant_id", "member_id"], entity.FindPrimaryKey()!.Properties.Select(ColumnOf));
        Assert.Equal(
            ["CK_operator_availability_pause", "CK_operator_availability_state"],
            entity.GetCheckConstraints().Select(check => check.Name!).Order(StringComparer.Ordinal));
        var index = Assert.Single(entity.GetIndexes());
        Assert.Equal("IX_operator_availability_warehouse", index.GetDatabaseName());
        Assert.Equal(["tenant_id", "warehouse_id"], index.Properties.Select(ColumnOf));
        Assert.True(entity.FindProperty(nameof(OperatorAvailability.Version))!.IsConcurrencyToken);
        Assert.Equal(16, entity.FindProperty(nameof(OperatorAvailability.State))!.GetMaxLength());
        Assert.Equal(64, entity.FindProperty(nameof(OperatorAvailability.DeviceId))!.GetMaxLength());
    }

    [Fact]
    public void TheHistoryIsIndexedByMemberAndTime()
    {
        using var context = Context();
        var entity = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(OperatorAvailabilityEvent))!;

        Assert.Equal("operator_availability_events", entity.GetTableName());
        var index = Assert.Single(entity.GetIndexes());
        Assert.Equal(["tenant_id", "member_id", "occurred_at"], index.Properties.Select(ColumnOf));
        Assert.Contains(entity.GetCheckConstraints(), check => check.Name == "CK_operator_availability_events_source");
    }

    private static string ColumnOf(IReadOnlyProperty property) => property.GetColumnName();
}

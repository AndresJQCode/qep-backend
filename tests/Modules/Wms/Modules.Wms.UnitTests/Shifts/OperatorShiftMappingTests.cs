using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Modules.Wms.Domain.Shifts;
using Modules.Wms.Infrastructure.Persistence;

namespace Modules.Wms.UnitTests.Shifts;

/// <summary>Spec 2026-12-01 §4.8: <c>wms.operator_shifts</c>, sus <c>CHECK</c> y sus índices, leídos del modelo de EF sin abrir una base.</summary>
public sealed class OperatorShiftMappingTests
{
    private static WmsDbContext Context() =>
        new(new DbContextOptionsBuilder<WmsDbContext>()
            .UseNpgsql("Host=localhost;Database=none", npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", WmsDbContext.Schema))
            .Options);

    [Fact]
    public void OnlyOneOpenShiftPerMember()
    {
        using var context = Context();
        var entity = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(OperatorShift))!;

        Assert.Equal(("operator_shifts", "wms"), (entity.GetTableName(), entity.GetSchema()));
        var open = entity.GetIndexes().Single(index => index.GetDatabaseName() == "IX_operator_shifts_open");
        Assert.True(open.IsUnique);
        Assert.Equal("ended_at IS NULL", open.GetFilter());
        Assert.Equal(["tenant_id", "member_id"], open.Properties.Select(ColumnOf));
        var due = entity.GetIndexes().Single(index => index.GetDatabaseName() == "IX_operator_shifts_due");
        Assert.Equal(("ended_at IS NULL", false), (due.GetFilter(), due.IsUnique));
        Assert.Equal(["ends_at"], due.Properties.Select(ColumnOf));
        Assert.Contains(entity.GetIndexes(), index => index.GetDatabaseName() == "IX_operator_shifts_day");
        Assert.Equal(
            ["CK_operator_shifts_end", "CK_operator_shifts_end_kind"],
            entity.GetCheckConstraints().Select(check => check.Name!).Order(StringComparer.Ordinal));
        Assert.Equal(16, entity.FindProperty(nameof(OperatorShift.EndReason))!.GetMaxLength());
    }

    private static string ColumnOf(IReadOnlyProperty property) => property.GetColumnName();
}

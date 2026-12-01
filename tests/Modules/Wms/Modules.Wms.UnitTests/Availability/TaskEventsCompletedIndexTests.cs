using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Infrastructure.Persistence;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>Spec 2026-11-30 §7.1 (D-7, revisión M-1): <c>tasksCompleted</c> cuenta los <c>Completed</c> de un miembro por
/// <c>tenant_id, member_id, recorded_at</c>; el índice parcial lo sirve sin recorrer <c>wms.task_events</c>.</summary>
public sealed class TaskEventsCompletedIndexTests
{
    [Fact]
    public void TheCompletedEventsOfAMemberHaveTheirPartialIndex()
    {
        using var context = new WmsDbContext(
            new DbContextOptionsBuilder<WmsDbContext>()
                .UseNpgsql("Host=localhost;Database=none", npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", WmsDbContext.Schema))
                .Options);
        var entity = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(WarehouseTaskEvent))!;

        var index = Assert.Single(entity.GetIndexes(), candidate => candidate.GetDatabaseName() == "IX_task_events_member_completed");
        Assert.Equal(["tenant_id", "member_id", "recorded_at"], index.Properties.Select(property => property.GetColumnName()));
        Assert.Equal($"kind = '{nameof(TaskEventKind.Completed)}'", index.GetFilter());
        // El predicado compara texto: el tipo se guarda por nombre.
        Assert.Equal(typeof(string), entity.FindProperty(nameof(WarehouseTaskEvent.Kind))!.GetProviderClrType());
    }
}

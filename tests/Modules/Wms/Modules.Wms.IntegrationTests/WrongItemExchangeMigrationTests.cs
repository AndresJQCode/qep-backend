using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Tasks;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>La migración <c>AddWrongItemExchange</c> (spec T7 §5.10 y §8): el tipo de tarea <c>Exchange</c>, la novedad <c>WrongItemPicked</c>, la
/// resolución <c>Adjust</c> y la tarea de seguimiento de una novedad (<c>incidents.follow_up_task_id</c>).</summary>
public sealed class WrongItemExchangeMigrationTests
{
    [Fact]
    public async Task IncidentsTakeAFollowUpTask()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        Assert.Equal(
            "uuid|YES",
            await ScalarAsync<string>(
                database,
                """
                SELECT data_type || '|' || is_nullable FROM information_schema.columns
                 WHERE table_schema = 'wms' AND table_name = 'incidents' AND column_name = 'follow_up_task_id'
                """));
        var checks = await ScalarAsync<string>(
            database,
            """
            SELECT string_agg(pg_get_constraintdef(oid), ' | ' ORDER BY conname) FROM pg_constraint
             WHERE conname IN ('CK_tasks_type', 'CK_task_assignment_modes_type', 'CK_incidents_type', 'CK_incidents_resolution')
            """);
        Assert.Equal(2, checks.Split($"'{nameof(WarehouseTaskType.Exchange)}'").Length - 1);
        Assert.Contains($"'{nameof(IncidentType.WrongItemPicked)}'", checks, StringComparison.Ordinal);
        Assert.Contains($"'{nameof(IncidentResolution.Adjust)}'", checks, StringComparison.Ordinal);
        Assert.Equal(
            1L,
            await ScalarAsync<long>(database, "SELECT count(*) FROM pg_indexes WHERE indexname = 'IX_incidents_follow_up'"));
    }
}

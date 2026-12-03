using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Infrastructure.Persistence;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>Spec 2026-11-30 §4.5 (migración <c>AddAssignmentSettings</c>): los umbrales en <c>wms.settings</c> y la tabla de modos, leídos
/// del modelo de EF sin abrir una base.</summary>
public sealed class AssignmentSettingsMappingTests
{
    private static IModel Model()
    {
        using var context = new WmsDbContext(
            new DbContextOptionsBuilder<WmsDbContext>()
                .UseNpgsql("Host=localhost;Database=none", npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", WmsDbContext.Schema))
                .Options);
        return context.GetService<IDesignTimeModel>().Model;
    }

    [Fact]
    public void TheThresholdsAreSmallintColumnsWithDefaultsAndRanges()
    {
        var settings = Model().FindEntityType(typeof(WmsSettings))!;

        var signal = settings.FindProperty(nameof(WmsSettings.SignalLostMinutes))!;
        var inactivity = settings.FindProperty(nameof(WmsSettings.InactivityMinutes))!;
        Assert.Equal(("signal_lost_minutes", "smallint", (object?)(short)10), (signal.GetColumnName(), signal.GetColumnType(), signal.GetDefaultValue()));
        Assert.Equal(("inactivity_minutes", "smallint", (object?)(short)30), (inactivity.GetColumnName(), inactivity.GetColumnType(), inactivity.GetDefaultValue()));
        var checks = settings.GetCheckConstraints().ToDictionary(check => check.Name!, check => check.Sql);
        Assert.Equal("signal_lost_minutes BETWEEN 2 AND 60", checks["CK_settings_signal_lost_minutes"]);
        Assert.Equal("inactivity_minutes BETWEEN 5 AND 240", checks["CK_settings_inactivity_minutes"]);
    }

    [Fact]
    public void TheModesAreOneRowPerTenantAndTypeHangingFromTheSettings()
    {
        var modes = Model().FindEntityType(typeof(TaskAssignmentModeSetting))!;

        Assert.Equal(("task_assignment_modes", "wms"), (modes.GetTableName(), modes.GetSchema()));
        Assert.Equal(["tenant_id", "task_type"], modes.FindPrimaryKey()!.Properties.Select(property => property.GetColumnName()));
        var checks = modes.GetCheckConstraints().ToDictionary(check => check.Name!, check => check.Sql);
        Assert.Equal("mode IN ('Automatic','Manual','Free')", checks["CK_task_assignment_modes_mode"]);
        Assert.Equal("task_type IN ('Move','Count','Putaway','Replenish','Pick','Pack','Stage','Exchange','CrossDock')", checks["CK_task_assignment_modes_type"]);
        var foreignKey = Assert.Single(modes.GetForeignKeys());
        Assert.Equal(typeof(WmsSettings), foreignKey.PrincipalEntityType.ClrType);
        Assert.Equal(DeleteBehavior.Cascade, foreignKey.DeleteBehavior);
        Assert.Equal("FK_task_assignment_modes_settings", foreignKey.GetConstraintName());
    }
}

using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Modules.Projects.Infrastructure.Persistence.Migrations;

namespace Modules.Projects.IntegrationTests;

/// <summary>La migración <c>AddProjects</c> (spec 2026-12-19, rebanada 1 de la entrega 2): su <c>Up</c> es lo que corre en un despliegue y
/// sólo crea las tres tablas nuevas con sus índices y llaves; no toca ni borra nada de lo que ya existía.</summary>
public sealed class ProjectsMigrationTests
{
    [Fact]
    public void TheUpOnlyCreatesTheThreeProjectTables()
    {
        string[] tables = ["projects", "project_epics", "project_stories"];

        var touched = new AddProjects().UpOperations.Select(operation => operation switch
        {
            CreateTableOperation create => create.Name,
            CreateIndexOperation index => index.Table,
            AddForeignKeyOperation foreignKey => foreignKey.Table,
            _ => operation.GetType().Name,
        }).ToList();

        Assert.NotEmpty(touched);
        Assert.All(touched, name => Assert.Contains(name, tables));
        Assert.Equal(tables.Order(), touched.Distinct().Order());
    }

    /// <summary>La migración <c>AddStoryDetail</c> (spec 2026-12-19, rebanada 2): su <c>Up</c> sólo agrega columnas nulas o con default a
    /// <c>project_stories</c> y crea las dos tablas nuevas con sus índices y llaves. Nada se borra ni se reescribe.</summary>
    [Fact]
    public void TheStoryDetailUpOnlyAddsColumnsAndCreatesTheTwoTables()
    {
        string[] newTables = ["project_story_criteria", "project_story_activities"];
        string[] newColumns = ["description", "due_date", "activity_count"];

        var operations = new AddStoryDetail().UpOperations;

        Assert.NotEmpty(operations);
        var columns = new List<string>();
        foreach (var operation in operations)
        {
            switch (operation)
            {
                case AddColumnOperation column:
                    Assert.Equal("project_stories", column.Table);
                    Assert.True(column.IsNullable || column.DefaultValue is not null, $"{column.Name} must be nullable or have a default");
                    columns.Add(column.Name);
                    break;
                case CreateTableOperation create:
                    Assert.Contains(create.Name, newTables);
                    break;
                case CreateIndexOperation index:
                    Assert.Contains(index.Table, newTables);
                    break;
                case AddForeignKeyOperation foreignKey:
                    Assert.Contains(foreignKey.Table, newTables);
                    break;
                default:
                    Assert.Fail($"Unexpected operation in the Up: {operation.GetType().Name}");
                    break;
            }
        }

        Assert.Equal(newColumns.Order(), columns.Order());
        Assert.Equal(
            newTables.Order(),
            operations.OfType<CreateTableOperation>().Select(create => create.Name).Order());
    }

    /// <summary>La migración <c>AddStoryNumberCounter</c> (spec 2026-12-19, rebanada 3): su <c>Up</c> agrega la columna no nula con default
    /// 0 y la rellena con un <c>UPDATE</c> que escribe sólo esa columna recién creada. Ni un <c>DELETE</c>, <c>TRUNCATE</c> o <c>DROP</c>.</summary>
    [Fact]
    public void TheStoryNumberCounterUpOnlyAddsTheColumnAndFillsIt()
    {
        var operations = new AddStoryNumberCounter().UpOperations;

        Assert.Equal(2, operations.Count);
        var column = Assert.IsType<AddColumnOperation>(operations[0]);
        Assert.Equal("projects", column.Schema);
        Assert.Equal("projects", column.Table);
        Assert.Equal("last_story_number", column.Name);
        Assert.False(column.IsNullable);
        Assert.Equal(0, column.DefaultValue);
        var sql = Assert.IsType<SqlOperation>(operations[1]).Sql;
        Assert.StartsWith("UPDATE projects.projects", sql.TrimStart(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["last_story_number"], SetColumns(sql));
        Assert.DoesNotContain("DELETE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("TRUNCATE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DROP", sql, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>La migración <c>AddProjectChargeInvoicedResponsible</c> (spec 2026-12-25, tarjeta 817): su <c>Up</c> agrega una columna nula y
    /// llena sólo esa columna, sólo donde sigue en <c>NULL</c>.</summary>
    [Fact]
    public void TheInvoicedResponsibleUpOnlyAddsTheColumnAndFillsIt()
    {
        var operations = new AddProjectChargeInvoicedResponsible().UpOperations;

        Assert.Equal(2, operations.Count);
        var column = Assert.IsType<AddColumnOperation>(operations[0]);
        Assert.Equal("projects", column.Schema);
        Assert.Equal("project_charges", column.Table);
        Assert.Equal("invoiced_responsible_member_id", column.Name);
        Assert.True(column.IsNullable);
        Assert.Null(column.DefaultValue);
        Assert.Null(column.DefaultValueSql);
        var sql = Assert.IsType<SqlOperation>(operations[1]).Sql;
        Assert.StartsWith("UPDATE projects.project_charges", sql.TrimStart(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["invoiced_responsible_member_id"], SetColumns(sql));
        Assert.Contains("invoiced_responsible_member_id IS NULL", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DELETE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("TRUNCATE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DROP", sql, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>La migración <c>AddTimeTracking</c> (spec 2026-12-20, rebanada 7): su <c>Up</c> sólo crea las dos tablas nuevas del tiempo con
    /// sus índices, su CHECK y sus llaves. Ni toca ni borra nada de lo que ya existía.</summary>
    [Fact]
    public void TheTimeTrackingUpOnlyCreatesTheTwoTimeTables()
    {
        string[] newTables = ["project_time_entries", "project_story_timers"];

        var operations = new AddTimeTracking().UpOperations;

        Assert.NotEmpty(operations);
        foreach (var operation in operations)
        {
            var table = operation switch
            {
                CreateTableOperation create => create.Name,
                CreateIndexOperation index => index.Table,
                AddForeignKeyOperation foreignKey => foreignKey.Table,
                AddCheckConstraintOperation check => check.Table,
                _ => null,
            };
            Assert.True(table is not null, $"Unexpected operation in the Up: {operation.GetType().Name}");
            Assert.Contains(table, newTables);
        }

        Assert.Equal(newTables.Order(), operations.OfType<CreateTableOperation>().Select(create => create.Name).Order());
        Assert.DoesNotContain(operations, operation => operation is DropTableOperation or DropColumnOperation or AlterColumnOperation or SqlOperation);
    }

    /// <summary>La migración <c>AddTimerRunningLongNotice</c> (spec 2026-12-20, rebanada 8): su <c>Up</c> sólo agrega una columna nullable al
    /// cronómetro. No borra, no convierte ni pisa ningún valor: las filas que ya existen quedan con <c>NULL</c> («no avisado»).</summary>
    [Fact]
    public void TheRunningLongNoticeUpOnlyAddsOneNullableColumn()
    {
        var operations = new AddTimerRunningLongNotice().UpOperations;

        var column = Assert.IsType<AddColumnOperation>(Assert.Single(operations));
        Assert.Equal("project_story_timers", column.Table);
        Assert.Equal("projects", column.Schema);
        Assert.Equal("running_long_notified_at", column.Name);
        Assert.True(column.IsNullable);
        Assert.DoesNotContain(
            operations,
            operation => operation is DropTableOperation or DropColumnOperation or AlterColumnOperation or CreateTableOperation or SqlOperation);
    }

    /// <summary>La migración <c>AddProjectCharges</c> (spec 2026-12-22, tarjeta 633): su <c>Up</c> sólo crea las dos tablas nuevas de los cobros
    /// con sus índices y su llave. Ni toca ni borra nada de lo que ya existía, y no corre SQL.</summary>
    [Fact]
    public void TheProjectChargesUpOnlyCreatesTheTwoChargeTables()
    {
        string[] newTables = ["project_charges", "project_charge_number_counters"];

        var operations = new AddProjectCharges().UpOperations;

        Assert.NotEmpty(operations);
        foreach (var operation in operations)
        {
            var table = operation switch
            {
                CreateTableOperation create => create.Name,
                CreateIndexOperation index => index.Table,
                AddForeignKeyOperation foreignKey => foreignKey.Table,
                _ => null,
            };
            Assert.True(table is not null, $"Unexpected operation in the Up: {operation.GetType().Name}");
            Assert.Contains(table, newTables);
        }

        Assert.Equal(newTables.Order(), operations.OfType<CreateTableOperation>().Select(create => create.Name).Order());
        Assert.DoesNotContain(
            operations,
            operation => operation is DropTableOperation or DropColumnOperation or DropIndexOperation or AlterColumnOperation or AddColumnOperation or SqlOperation);
    }

    /// <summary>La migración <c>AddProjectChargeInvoiceAndPayment</c> (spec 2026-12-22, tarjeta 635): su <c>Up</c> sólo agrega siete columnas que
    /// admiten nulo, sin valor por defecto, a <c>project_charges</c>. No borra, no altera, no crea índices ni corre SQL, y las filas que ya existen
    /// quedan con <c>NULL</c> («sin factura y sin pago»).</summary>
    [Fact]
    public void TheChargeInvoiceAndPaymentUpOnlyAddsNullableColumns()
    {
        string[] newColumns =
        [
            "invoice_number", "invoice_issued_on", "invoice_source", "invoice_removed_reason", "invoice_removed_at", "paid_on", "payment_note",
        ];

        var operations = new AddProjectChargeInvoiceAndPayment().UpOperations;

        Assert.Equal(7, operations.Count);
        var columns = operations.Select(operation => Assert.IsType<AddColumnOperation>(operation)).ToList();
        Assert.All(columns, column =>
        {
            Assert.Equal("projects", column.Schema);
            Assert.Equal("project_charges", column.Table);
            Assert.True(column.IsNullable, $"{column.Name} must admit null");
            Assert.Null(column.DefaultValue);
        });
        Assert.Equal(newColumns.Order(), columns.Select(column => column.Name).Order());
        Assert.DoesNotContain(
            operations,
            operation => operation is DropTableOperation or DropColumnOperation or DropIndexOperation or AlterColumnOperation or CreateTableOperation or CreateIndexOperation or SqlOperation);
    }

    /// <summary>La migración <c>AddProjectAdvanceWaivers</c> (spec 2026-12-22, tarjeta 638): su <c>Up</c> es una sola operación, crear la tabla
    /// de las exigencias quitadas. No agrega columnas a lo que ya existía, no corre SQL y no borra nada.</summary>
    [Fact]
    public void TheAdvanceWaiversUpOnlyCreatesItsTable()
    {
        var operations = new AddProjectAdvanceWaivers().UpOperations;

        var create = Assert.IsType<CreateTableOperation>(Assert.Single(operations));
        Assert.Equal("projects", create.Schema);
        Assert.Equal("project_advance_waivers", create.Name);
    }

    /// <summary>La migración <c>AddProjectSupportNotices</c> (spec 2026-12-26, tarjeta 806): su <c>Up</c> sólo crea la tabla de los cierres ya
    /// avisados, con su llave por cierre y en cascada con el proyecto, y el índice de esa llave. No altera nada, no corre SQL y no borra ni rellena
    /// filas.</summary>
    [Fact]
    public void TheSupportNoticesUpOnlyCreatesItsTable()
    {
        var operations = new AddProjectSupportNotices().UpOperations;

        Assert.Equal(2, operations.Count);
        var create = Assert.IsType<CreateTableOperation>(operations[0]);
        Assert.Equal(("projects", "project_support_notices"), (create.Schema, create.Name));
        Assert.Equal(["closing_id"], create.PrimaryKey!.Columns);
        var foreignKey = Assert.Single(create.ForeignKeys);
        Assert.Equal(("projects", ReferentialAction.Cascade), (foreignKey.PrincipalTable, foreignKey.OnDelete));
        Assert.Equal(["project_id"], foreignKey.Columns);
        var index = Assert.IsType<CreateIndexOperation>(operations[1]);
        Assert.Equal("project_support_notices", index.Table);
        Assert.Equal(["project_id"], index.Columns);
    }

    /// <summary>La migración <c>AddProjectSupportNoticeWindows</c> (spec 2026-12-27, tarjeta 848): su <c>Up</c> sólo crea la tabla de las ventanas del
    /// aviso, con su llave por cierre, en cascada con el proyecto y con las dos fechas anulables, y el índice de esa llave. No altera nada, no corre
    /// SQL y no borra ni rellena filas.</summary>
    [Fact]
    public void TheSupportNoticeWindowsUpOnlyCreatesItsTable()
    {
        var operations = new AddProjectSupportNoticeWindows().UpOperations;

        Assert.Equal(2, operations.Count);
        var create = Assert.IsType<CreateTableOperation>(operations[0]);
        Assert.Equal(("projects", "project_support_notice_windows"), (create.Schema, create.Name));
        Assert.Equal(["closing_id"], create.PrimaryKey!.Columns);
        var foreignKey = Assert.Single(create.ForeignKeys);
        Assert.Equal(("projects", ReferentialAction.Cascade), (foreignKey.PrincipalTable, foreignKey.OnDelete));
        Assert.Equal(["project_id"], foreignKey.Columns);
        Assert.Equal(["notify_from", "notify_until"], create.Columns.Where(column => column.IsNullable).Select(column => column.Name).Order());
        var index = Assert.IsType<CreateIndexOperation>(operations[1]);
        Assert.Equal("project_support_notice_windows", index.Table);
        Assert.Equal(["project_id"], index.Columns);
    }

    /// <summary>La migración <c>AddProjectAddedMilestones</c> (spec 2026-12-23, tarjeta 670): su <c>Up</c> sólo crea la tabla de los hitos agregados
    /// y su índice único por proyecto y fase. No altera nada, no corre SQL y no borra ni rellena filas: las fases agregadas antes quedan sin hito.</summary>
    [Fact]
    public void TheAddedMilestonesUpOnlyCreatesItsTable()
    {
        var operations = new AddProjectAddedMilestones().UpOperations;

        Assert.Equal(2, operations.Count);
        var create = Assert.IsType<CreateTableOperation>(operations[0]);
        Assert.Equal(("projects", "project_added_milestones"), (create.Schema, create.Name));
        var index = Assert.IsType<CreateIndexOperation>(operations[1]);
        Assert.Equal(("IX_project_added_milestones_project_phase", "project_added_milestones"), (index.Name, index.Table));
        Assert.True(index.IsUnique);
        Assert.Equal(["project_id", "phase_id"], index.Columns);
    }

    /// <summary>La migración <c>AddProjectBillingSettings</c> (spec 2026-12-22, tarjeta 645): su <c>Up</c> sólo crea las dos tablas nuevas (los
    /// ajustes de cobro y el equipo) con sus llaves e índices. No agrega columnas a lo que ya existía, no corre SQL y no borra nada.</summary>
    [Fact]
    public void AddProjectBillingSettingsOnlyCreatesItsTables()
    {
        string[] newTables = ["project_billing_settings", "project_team_members"];

        var operations = new AddProjectBillingSettings().UpOperations;

        Assert.NotEmpty(operations);
        foreach (var operation in operations)
        {
            var table = operation switch
            {
                CreateTableOperation create => create.Name,
                CreateIndexOperation index => index.Table,
                AddForeignKeyOperation foreignKey => foreignKey.Table,
                _ => null,
            };
            Assert.True(table is not null, $"Unexpected operation in the Up: {operation.GetType().Name}");
            Assert.Contains(table, newTables);
        }

        Assert.Equal(newTables.Order(), operations.OfType<CreateTableOperation>().Select(create => create.Name).Order());
        Assert.DoesNotContain(
            operations,
            operation => operation is DropTableOperation or DropColumnOperation or DropIndexOperation or AlterColumnOperation or AddColumnOperation or SqlOperation);
    }

    /// <summary>La migración <c>AddProjectChargeAdvance</c> (tarjeta 655): su <c>Up</c> sólo agrega a <c>project_charges</c> lo descontado del
    /// anticipo, no nulo con valor por defecto, y de qué cobro salió, que admite nulo. No borra, no altera y no corre SQL.</summary>
    [Fact]
    public void TheChargeAdvanceUpOnlyAddsTwoColumns()
    {
        var operations = new AddProjectChargeAdvance().UpOperations;

        Assert.Equal(2, operations.Count);
        var columns = operations.Select(operation => Assert.IsType<AddColumnOperation>(operation)).ToDictionary(column => column.Name);
        Assert.All(columns.Values, column => Assert.Equal(("projects", "project_charges"), (column.Schema, column.Table)));
        Assert.False(columns["advance_applied"].IsNullable);
        Assert.NotNull(columns["advance_applied"].DefaultValue);
        Assert.True(columns["advance_charge_id"].IsNullable);
    }

    /// <summary>La migración <c>AddProjectPreInvoices</c> (tarjeta 658): su <c>Up</c> sólo agrega la opción a los ajustes, no nula y apagada, y
    /// crea las dos tablas nuevas con sus índices. No borra, no altera y no corre SQL.</summary>
    [Fact]
    public void ThePreInvoicesUpOnlyAddsTablesAndOneColumn()
    {
        string[] newTables = ["project_pre_invoice_number_counters", "project_pre_invoices"];

        var operations = new AddProjectPreInvoices().UpOperations;

        var column = Assert.Single(operations.OfType<AddColumnOperation>());
        Assert.Equal(("projects", "project_billing_settings", "pre_invoice_enabled"), (column.Schema, column.Table, column.Name));
        Assert.False(column.IsNullable);
        Assert.Equal(false, column.DefaultValue);
        Assert.Equal(newTables, operations.OfType<CreateTableOperation>().Select(create => create.Name).Order());
        Assert.All(operations, operation => Assert.True(
            operation is AddColumnOperation or CreateTableOperation or CreateIndexOperation,
            $"Unexpected operation in the Up: {operation.GetType().Name}"));
    }

    /// <summary>La migración <c>AddProjectPreInvoiceSending</c> (tarjeta 659): su <c>Up</c> sólo agrega las tres columnas del envío, nulas, y crea
    /// la tabla de enlaces con sus índices. No borra, no altera y no corre SQL.</summary>
    [Fact]
    public void ThePreInvoiceSendingUpOnlyAdds()
    {
        string[] newColumns = ["send_id", "sending_since", "sent_at"];

        var operations = new AddProjectPreInvoiceSending().UpOperations;

        var columns = operations.OfType<AddColumnOperation>().ToList();
        Assert.Equal(newColumns, columns.Select(column => column.Name).Order(StringComparer.Ordinal));
        Assert.All(columns, column =>
        {
            Assert.Equal(("projects", "project_pre_invoices"), (column.Schema, column.Table));
            Assert.True(column.IsNullable);
            Assert.Null(column.DefaultValue);
        });
        Assert.Equal("project_pre_invoice_links", Assert.Single(operations.OfType<CreateTableOperation>()).Name);
        Assert.All(operations, operation => Assert.True(
            operation is AddColumnOperation or CreateTableOperation or CreateIndexOperation,
            $"Unexpected operation in the Up: {operation.GetType().Name}"));
    }

    /// <summary>La migración <c>AddClientPurchaseOrders</c> (tarjeta 664): su <c>Up</c> sólo crea la tabla con sus índices y agrega dos
    /// columnas, una nula y otra apagada. No borra, no altera y no corre SQL.</summary>
    [Fact]
    public void TheClientPurchaseOrdersUpOnlyAdds()
    {
        var operations = new AddClientPurchaseOrders().UpOperations;

        Assert.Equal("client_purchase_orders", Assert.Single(operations.OfType<CreateTableOperation>()).Name);
        var columns = operations.OfType<AddColumnOperation>().OrderBy(column => column.Name, StringComparer.Ordinal).ToList();
        Assert.Equal(["purchase_order_id", "purchase_order_required"], columns.Select(column => column.Name));
        Assert.Equal(("projects", "project_charges"), (columns[0].Schema, columns[0].Table));
        Assert.True(columns[0].IsNullable);
        Assert.Equal(("projects", "project_billing_settings"), (columns[1].Schema, columns[1].Table));
        Assert.False(columns[1].IsNullable);
        Assert.Equal(false, columns[1].DefaultValue);
        Assert.All(operations, operation => Assert.True(
            operation is AddColumnOperation or CreateTableOperation or CreateIndexOperation,
            $"Unexpected operation in the Up: {operation.GetType().Name}"));
    }

    /// <summary>La migración <c>AddProjectChargeClientNote</c> (tarjeta 668): su <c>Up</c> sólo agrega una columna nula a
    /// <c>project_charges</c>.</summary>
    [Fact]
    public void TheClientNoteUpOnlyAddsANullableColumn()
    {
        var column = Assert.IsType<AddColumnOperation>(Assert.Single(new AddProjectChargeClientNote().UpOperations));
        Assert.Equal(("projects", "project_charges", "client_note"), (column.Schema, column.Table, column.Name));
        Assert.True(column.IsNullable);
        Assert.Null(column.DefaultValue);
        Assert.Equal(500, column.MaxLength);
    }

    /// <summary>La migración <c>AddStoryStartDate</c> (tarjeta 782): su <c>Up</c> sólo agrega la columna nula <c>start_date</c> a
    /// <c>project_stories</c>.</summary>
    [Fact]
    public void TheStoryStartDateUpOnlyAddsANullableColumn()
    {
        var column = Assert.IsType<AddColumnOperation>(Assert.Single(new AddStoryStartDate().UpOperations));
        Assert.Equal(("projects", "project_stories", "start_date"), (column.Schema, column.Table, column.Name));
        Assert.Equal("date", column.ColumnType);
        Assert.True(column.IsNullable);
        Assert.Null(column.DefaultValue);
        Assert.Null(column.DefaultValueSql);
    }

    /// <summary>La migración <c>AddEpicDelivery</c> (tarjeta 802): su <c>Up</c> sólo agrega a <c>project_epics</c> las cinco columnas nulas de la
    /// entrega de una fase.</summary>
    [Fact]
    public void TheEpicDeliveryUpOnlyAddsNullableColumns()
    {
        var operations = new AddEpicDelivery().UpOperations;

        var columns = operations.Select(operation => Assert.IsType<AddColumnOperation>(operation)).ToList();
        Assert.All(columns, column =>
        {
            Assert.Equal(("projects", "project_epics"), (column.Schema, column.Table));
            Assert.True(column.IsNullable);
            Assert.Null(column.DefaultValue);
            Assert.Null(column.DefaultValueSql);
        });
        Assert.Equal(
            [
                ("delivery_accepted_by_name", "character varying(200)", 200),
                ("delivery_accepted_on", "date", null),
                ("delivery_note", "character varying(2000)", 2000),
                ("delivery_recorded_at", "timestamp with time zone", null),
                ("delivery_recorded_by_member_id", "uuid", null),
            ],
            columns.Select(column => (column.Name, column.ColumnType!, column.MaxLength)).OrderBy(column => column.Name, StringComparer.Ordinal));
    }

    /// <summary>La migración <c>AddProjectClosing</c> (tarjeta 804): su <c>Up</c> sólo agrega cuatro columnas nulas y crea la tabla de los pasos de
    /// estado con su índice. Ninguna fila cambia de estado.</summary>
    [Fact]
    public void TheProjectClosingUpOnlyAdds()
    {
        var operations = new AddProjectClosing().UpOperations;

        Assert.Equal(6, operations.Count);
        var columns = operations.OfType<AddColumnOperation>().ToList();
        Assert.All(columns, column =>
        {
            Assert.Equal(("projects", "projects"), (column.Schema, column.Table));
            Assert.True(column.IsNullable);
            Assert.Null(column.DefaultValue);
            Assert.Null(column.DefaultValueSql);
        });
        Assert.Equal(
            [
                ("cancel_reason", "character varying(2000)", 2000),
                ("cancelled_at", "timestamp with time zone", null),
                ("closed_on", "date", null),
                ("closing_note", "character varying(2000)", 2000),
            ],
            columns.Select(column => (column.Name, column.ColumnType!, column.MaxLength)).OrderBy(column => column.Name, StringComparer.Ordinal));
        var table = Assert.Single(operations.OfType<CreateTableOperation>());
        Assert.Equal(("projects", "project_status_changes"), (table.Schema, table.Name));
        // CASCADE: el purgador de un pod viejo no conoce la tabla y borra los proyectos.
        Assert.Equal(ReferentialAction.Cascade, Assert.Single(table.ForeignKeys).OnDelete);
        var index = Assert.Single(operations.OfType<CreateIndexOperation>());
        Assert.Equal(("projects", "project_status_changes"), (index.Schema, index.Table));
        Assert.Equal(["project_id", "occurred_at"], index.Columns);
    }

    /// <summary>La migración <c>AddProjectHoursNotices</c> (tarjeta 790): su <c>Up</c> sólo crea la tabla del aviso de horas.</summary>
    [Fact]
    public void TheHoursNoticesUpOnlyCreatesItsTable()
    {
        var table = Assert.IsType<CreateTableOperation>(Assert.Single(new AddProjectHoursNotices().UpOperations));
        Assert.Equal(("projects", "project_hours_notices"), (table.Schema, table.Name));
        // CASCADE: el purgador de un pod viejo no conoce la tabla y borra los proyectos.
        Assert.Equal(ReferentialAction.Cascade, Assert.Single(table.ForeignKeys).OnDelete);
    }

    /// <summary>La migración <c>AddStoryDependencies</c> (tarjeta 786): su <c>Up</c> sólo crea la tabla de dependencias y su índice.</summary>
    [Fact]
    public void TheStoryDependenciesUpOnlyCreatesItsTable()
    {
        var operations = new AddStoryDependencies().UpOperations;

        Assert.Equal(2, operations.Count);
        var table = Assert.Single(operations.OfType<CreateTableOperation>());
        var index = Assert.Single(operations.OfType<CreateIndexOperation>());
        Assert.Equal(("projects", "project_story_dependencies"), (table.Schema, table.Name));
        Assert.Equal(("projects", "project_story_dependencies"), (index.Schema, index.Table));
        Assert.NotNull(table.PrimaryKey);
        Assert.Equal(["story_id", "depends_on_story_id"], table.PrimaryKey.Columns);
        // CASCADE: un pod viejo borra historias, y purga empresas, sin conocer la tabla.
        Assert.Equal([ReferentialAction.Cascade, ReferentialAction.Cascade], table.ForeignKeys.Select(key => key.OnDelete));
    }

    /// <summary>La migración <c>AddScheduleBaseline</c> (tarjeta 788): su <c>Up</c> sólo agrega cinco columnas nulas.</summary>
    [Fact]
    public void TheScheduleBaselineUpOnlyAddsNullableColumns()
    {
        var operations = new AddScheduleBaseline().UpOperations;

        var columns = operations.Select(operation => Assert.IsType<AddColumnOperation>(operation)).ToList();
        Assert.Equal(
            [
                ("projects", "project_stories", "baseline_due_date", "date"),
                ("projects", "project_stories", "baseline_start_date", "date"),
                ("projects", "projects", "baseline_ends_on", "date"),
                ("projects", "projects", "baseline_set_at", "timestamp with time zone"),
                ("projects", "projects", "baseline_set_by_member_id", "uuid"),
            ],
            columns
                .Select(column => (column.Schema!, column.Table, column.Name, column.ColumnType!))
                .OrderBy(column => column.Item2, StringComparer.Ordinal)
                .ThenBy(column => column.Item3, StringComparer.Ordinal));
        Assert.All(columns, column =>
        {
            Assert.True(column.IsNullable);
            Assert.Null(column.DefaultValue);
            Assert.Null(column.DefaultValueSql);
        });
    }

    /// <summary>Las columnas que asigna el <c>SET</c> del <c>UPDATE</c>, sin el prefijo del alias.</summary>
    private static string[] SetColumns(string sql)
    {
        var set = System.Text.RegularExpressions.Regex.Match(
            sql, @"\bSET\b(?<assignments>.*?)\bFROM\b", System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        Assert.True(set.Success, "The UPDATE must have a SET ... FROM");
        return set.Groups["assignments"].Value
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(assignment => assignment.Split('=')[0].Trim())
            .ToArray();
    }
}

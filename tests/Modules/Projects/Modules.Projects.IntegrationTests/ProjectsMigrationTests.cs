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
}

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
}

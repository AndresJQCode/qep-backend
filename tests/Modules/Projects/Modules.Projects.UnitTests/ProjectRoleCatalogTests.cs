using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

public sealed class ProjectRoleCatalogTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    private static ProjectRole Saved(string name, decimal rate, bool archived, int position) =>
        ProjectRole.Create(Tenant, Guid.CreateVersion7(), name, rate, archived, position, Now.AddDays(-1));

    [Fact]
    public void ReplaceCreatesRenamesChangesTheRateArchivesRestoresAndKeepsTheOrder()
    {
        var roleA = Saved("Desarrollador", 100_000m, archived: false, position: 1);
        var roleB = Saved("Diseñador", 80_000m, archived: true, position: 2);
        var newId = Guid.CreateVersion7();
        ProjectRoleInput[] inputs =
        [
            new(newId, "QA", 70_000m, false),
            new(roleB.Id, "Diseñadora UX", 85_000m, false),
            new(roleA.Id, "Desarrollador senior", 120_000m, true),
        ];

        var created = ProjectRoleCatalog.Replace(Tenant, [roleA, roleB], inputs, Now);

        var added = Assert.Single(created);
        Assert.Equal(newId, added.Id);
        Assert.Equal(Tenant, added.TenantId);
        Assert.Equal("QA", added.Name);
        Assert.Equal(70_000m, added.HourlyRate);
        Assert.False(added.IsArchived);
        Assert.Equal(1, added.Position);

        Assert.Equal("Diseñadora UX", roleB.Name);
        Assert.Equal(85_000m, roleB.HourlyRate);
        Assert.False(roleB.IsArchived);
        Assert.Equal(2, roleB.Position);

        Assert.Equal("Desarrollador senior", roleA.Name);
        Assert.Equal(120_000m, roleA.HourlyRate);
        Assert.True(roleA.IsArchived);
        Assert.Equal(3, roleA.Position);
    }

    [Fact]
    public void AMissingSavedRoleIsAValidationErrorOnRoles()
    {
        var roleA = Saved("Desarrollador", 100_000m, false, 1);
        var roleB = Saved("Diseñador", 80_000m, false, 2);

        var exception = Assert.Throws<ProjectsDomainException>(() =>
            ProjectRoleCatalog.Replace(Tenant, [roleA, roleB], [new(roleA.Id, "Cambiado", 1m, false)], Now));

        Assert.Equal("validation.failed", exception.Code);
        Assert.Equal(["Roles"], exception.FieldErrors.Keys);
        Assert.Equal("Desarrollador", roleA.Name);
        Assert.Equal(100_000m, roleA.HourlyRate);
    }

    [Fact]
    public void ANameRepeatedIgnoringCaseIsNameTakenOnTheRepeatedRow()
    {
        ProjectRoleInput[] inputs =
        [
            new(Guid.CreateVersion7(), "Desarrollador", 100_000m, false),
            new(Guid.CreateVersion7(), " desarrollador ", 90_000m, false),
        ];

        var exception = Assert.Throws<ProjectsDomainException>(() => ProjectRoleCatalog.Replace(Tenant, [], inputs, Now));

        Assert.Equal("projects.role.name_taken", exception.Code);
        Assert.Equal(["Roles[1].Name"], exception.FieldErrors.Keys);
    }

    [Fact]
    public void ARepeatedIdIsAValidationErrorOnRoles()
    {
        var id = Guid.CreateVersion7();
        ProjectRoleInput[] inputs = [new(id, "Uno", 1m, false), new(id, "Dos", 2m, false)];

        var exception = Assert.Throws<ProjectsDomainException>(() => ProjectRoleCatalog.Replace(Tenant, [], inputs, Now));

        Assert.Equal("validation.failed", exception.Code);
        Assert.Equal(["Roles"], exception.FieldErrors.Keys);
    }

    [Fact]
    public void MoreThanMaxRolesIsAValidationErrorOnRoles()
    {
        var inputs = Enumerable.Range(0, 101)
            .Select(index => new ProjectRoleInput(Guid.CreateVersion7(), $"Rol {index}", 1m, false))
            .ToArray();

        var exception = Assert.Throws<ProjectsDomainException>(() => ProjectRoleCatalog.Replace(Tenant, [], inputs, Now));

        Assert.Equal("validation.failed", exception.Code);
        Assert.Equal(["Roles"], exception.FieldErrors.Keys);
    }

    [Fact]
    public void AnEmptyListWithNothingSavedIsValid()
    {
        var created = ProjectRoleCatalog.Replace(Tenant, [], [], Now);

        Assert.Empty(created);
    }
}

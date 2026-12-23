using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-22 (tarjeta 645), paso 6: la forma del cuerpo de <c>PUT …/team</c>. Quién puede estar y qué roles valen no se decide
/// acá (es del handler), sólo si el cuerpo trae lo que hace falta y marca la fila que falla.</summary>
public sealed class ProjectTeamValidatorTests
{
    private static readonly ReplaceProjectTeamValidator Validator = new();
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000f4");
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000f3");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");

    [Fact]
    public void MissingMembersIsMarked()
    {
        var result = Validator.Validate(new ReplaceProjectTeamRequest(null));

        var error = Assert.Single(result.Errors);
        Assert.Equal("Members", error.PropertyName);
    }

    [Fact]
    public void AnEmptyListIsValid() =>
        Assert.True(Validator.Validate(new ReplaceProjectTeamRequest([])).IsValid);

    [Fact]
    public void ANullRowIsMarked()
    {
        var result = Validator.Validate(new ReplaceProjectTeamRequest([new ProjectTeamMemberRequest(Lina, Developer), null]));

        var error = Assert.Single(result.Errors);
        Assert.Equal("Members[1]", error.PropertyName);
    }

    [Fact]
    public void AMissingOrEmptyMemberIdIsMarked()
    {
        var result = Validator.Validate(new ReplaceProjectTeamRequest(
            [new ProjectTeamMemberRequest(null, Developer), new ProjectTeamMemberRequest(Guid.Empty, Developer)]));

        Assert.Equal(["Members[0].MemberId", "Members[1].MemberId"], result.Errors.Select(error => error.PropertyName).Order());
    }

    [Fact]
    public void ARepeatedMemberIsMarkedOnTheRepeatedRow()
    {
        var result = Validator.Validate(new ReplaceProjectTeamRequest(
            [
                new ProjectTeamMemberRequest(Lina, Developer),
                new ProjectTeamMemberRequest(Lina, null),
                new ProjectTeamMemberRequest(Walter, Developer),
            ]));

        var error = Assert.Single(result.Errors);
        Assert.Equal("Members[1].MemberId", error.PropertyName);
        Assert.Equal("Esta persona ya está en la lista.", error.ErrorMessage);
    }

    [Fact]
    public void TooManyMembersIsMarkedOnceWithoutCheckingTheRows()
    {
        // Filas malas dentro (nula, sin persona, rol vacío, repetida): con más del tope no se mira ninguna, sólo se marca la lista.
        var rows = Enumerable.Range(0, ProjectBillingSettings.MaxTeamMembers + 1)
            .Select(index => (ProjectTeamMemberRequest?)new ProjectTeamMemberRequest(Guid.NewGuid(), Developer))
            .ToList();
        rows[0] = null;
        rows[1] = new ProjectTeamMemberRequest(null, Developer);
        rows[2] = new ProjectTeamMemberRequest(Lina, Guid.Empty);
        rows[3] = new ProjectTeamMemberRequest(Lina, Developer);

        var result = Validator.Validate(new ReplaceProjectTeamRequest(rows));

        var error = Assert.Single(result.Errors);
        Assert.Equal("Members", error.PropertyName);
        Assert.Contains(ProjectBillingSettings.MaxTeamMembers.ToString(System.Globalization.CultureInfo.InvariantCulture), error.ErrorMessage);
    }

    [Fact]
    public void ExactlyTheMaximumOfMembersIsValid()
    {
        var rows = Enumerable.Range(0, ProjectBillingSettings.MaxTeamMembers)
            .Select(index => (ProjectTeamMemberRequest?)new ProjectTeamMemberRequest(Guid.NewGuid(), Developer))
            .ToList();

        Assert.True(Validator.Validate(new ReplaceProjectTeamRequest(rows)).IsValid);
    }

    [Fact]
    public void AnEmptyRoleIdIsMarked()
    {
        var result = Validator.Validate(new ReplaceProjectTeamRequest([new ProjectTeamMemberRequest(Lina, Guid.Empty)]));

        var error = Assert.Single(result.Errors);
        Assert.Equal("Members[0].RoleId", error.PropertyName);
    }

    [Fact]
    public void ANullRoleIsValid() =>
        Assert.True(Validator.Validate(new ReplaceProjectTeamRequest([new ProjectTeamMemberRequest(Lina, null)])).IsValid);
}

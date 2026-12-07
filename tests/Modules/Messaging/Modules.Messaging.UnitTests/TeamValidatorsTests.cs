using FluentValidation.Results;
using Modules.Messaging.Application;

namespace Modules.Messaging.UnitTests;

/// <summary>Spec 2026-12-06 §6 A2: las reglas de forma del cuerpo de crear y editar un equipo, con las claves del mapa <c>errors</c>.</summary>
public sealed class TeamValidatorsTests
{
    private static ValidationResult Validate(string? name, IReadOnlyList<Guid>? memberIds) =>
        new SaveTeamRequestValidator().Validate(new SaveTeamRequest(name, memberIds));

    private static string[] Keys(ValidationResult result) =>
        result.Errors.Select(failure => failure.PropertyName).Distinct().Order(StringComparer.Ordinal).ToArray();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("    ")]
    public void AnEmptyNameFailsOnName(string? name)
    {
        var failure = Assert.Single(Validate(name, []).Errors);

        Assert.Equal(("Name", TeamMessages.Name), (failure.PropertyName, failure.ErrorMessage));
    }

    [Fact]
    public void TheNameIsRequiredAndUpTo60()
    {
        Assert.Equal(["Name"], Keys(Validate(new string('a', 61), [])));
        Assert.Empty(Validate(new string('a', 60), []).Errors);
        Assert.Empty(Validate("  Ventas  ", []).Errors);
        Assert.Empty(Validate("  " + new string('a', 60) + "  ", []).Errors);
    }

    [Fact]
    public void MemberIdsAreRequiredEvenIfEmpty()
    {
        var failure = Assert.Single(Validate("Ventas", null).Errors);

        Assert.Equal(("MemberIds", TeamMessages.MemberIdsRequired), (failure.PropertyName, failure.ErrorMessage));
        Assert.True(Validate("Ventas", []).IsValid);
    }

    [Fact]
    public void ARepeatedMemberIsRejectedOnMemberIds()
    {
        var member = Guid.CreateVersion7();

        var failure = Assert.Single(Validate("Ventas", [member, Guid.CreateVersion7(), member]).Errors);

        Assert.Equal(("MemberIds", TeamMessages.MemberIds), (failure.PropertyName, failure.ErrorMessage));
    }
}

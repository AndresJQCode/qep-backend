using FluentValidation.Results;
using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-26 (tarjeta 804), paso 7: la fecha y la nota al cerrar y el motivo al cancelar. Los topes se miden recortados.</summary>
public sealed class ProjectClosingValidatorTests
{
    private static readonly CloseProjectValidator Close = new();
    private static readonly CancelProjectValidator Cancel = new();
    private static readonly DateOnly ClosedOn = new(2026, 12, 26);

    private static void AssertSingle(ValidationResult result, string property, string message)
    {
        var error = Assert.Single(result.Errors);
        Assert.Equal((property, message), (error.PropertyName, error.ErrorMessage));
    }

    [Fact]
    public void ClosingWithoutADateFailsInClosedOn() =>
        AssertSingle(Close.Validate(new CloseProjectRequest(null, null)), "ClosedOn", "Elige la fecha de cierre.");

    [Fact]
    public void TheClosingNoteIsOptionalAndAdmits2000Characters()
    {
        Assert.True(Close.Validate(new CloseProjectRequest(ClosedOn, null)).IsValid);
        Assert.True(Close.Validate(new CloseProjectRequest(ClosedOn, $"  {new string('a', 2000)}  ")).IsValid);
        AssertSingle(
            Close.Validate(new CloseProjectRequest(ClosedOn, new string('a', 2001))), "Note", "La nota admite hasta 2000 caracteres.");
        AssertSingle(
            Close.Validate(new CloseProjectRequest(ClosedOn, "Entregado\u0000")), "Note", "La nota tiene un carácter no permitido.");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void CancellingWithoutAReasonFailsInReason(string? reason) =>
        AssertSingle(Cancel.Validate(new CancelProjectRequest(reason)), "Reason", "Escribe el motivo.");

    [Fact]
    public void TheCancelReasonAdmits2000Characters()
    {
        Assert.True(Cancel.Validate(new CancelProjectRequest(new string('a', 2000))).IsValid);
        AssertSingle(
            Cancel.Validate(new CancelProjectRequest(new string('a', 2001))), "Reason", "El motivo admite hasta 2000 caracteres.");
        AssertSingle(
            Cancel.Validate(new CancelProjectRequest("No sigue\u0000")), "Reason", "El motivo tiene un carácter no permitido.");
    }
}

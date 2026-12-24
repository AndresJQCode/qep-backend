using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-20 (cronómetro y registro de tiempo), paso 6: el validador del cuerpo de un registro. Los esperados son las claves
/// del contrato (<c>Date</c>, <c>Minutes</c>, <c>Note</c>), que <c>ApiExceptionHandler</c> baja a camelCase. La fecha futura no se valida
/// acá: depende del «hoy» del tenant y la da el dominio.</summary>
public sealed class TimeEntryWriteValidatorTests
{
    private static readonly TimeEntryWriteValidator Validator = new();
    private static readonly DateOnly Date = new(2026, 12, 19);

    [Fact]
    public void AValidBodyPasses()
    {
        Assert.True(Validator.Validate(new TimeEntryWriteRequest(Date, 90, "Taller")).IsValid);
        Assert.True(Validator.Validate(new TimeEntryWriteRequest(Date, 1, null)).IsValid);
    }

    [Fact]
    public void MissingDateAndMinutesAreMarked()
    {
        var errors = Validator.Validate(new TimeEntryWriteRequest(null, null, null)).Errors;

        Assert.Equal(["Date", "Minutes"], errors.Select(error => error.PropertyName).Order());
        Assert.Equal("Elige la fecha.", errors.Single(error => error.PropertyName == "Date").ErrorMessage);
        Assert.Equal("Escribe los minutos.", errors.Single(error => error.PropertyName == "Minutes").ErrorMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(1441)]
    public void MinutesOutsideOneTo1440AreMarked(int minutes)
    {
        var errors = Validator.Validate(new TimeEntryWriteRequest(Date, minutes, null)).Errors;

        var error = Assert.Single(errors);
        Assert.Equal("Minutes", error.PropertyName);
        Assert.Equal("Registra entre 1 y 1440 minutos.", error.ErrorMessage);
    }

    [Fact]
    public void Exactly1440MinutesPass() =>
        Assert.True(Validator.Validate(new TimeEntryWriteRequest(Date, 1440, null)).IsValid);

    [Fact]
    public async Task InEditModeMinutesOver1440PassButBelowOneAreMarked()
    {
        await TimeEntryWriteValidation.ValidateEditingAsync(Validator, new TimeEntryWriteRequest(Date, 1500, null), CancellationToken.None);

        var thrown = await Assert.ThrowsAsync<FluentValidation.ValidationException>(
            () => TimeEntryWriteValidation.ValidateEditingAsync(Validator, new TimeEntryWriteRequest(Date, 0, null), CancellationToken.None));

        var error = Assert.Single(thrown.Errors);
        Assert.Equal("Minutes", error.PropertyName);
        Assert.Equal("Registra entre 1 y 1440 minutos.", error.ErrorMessage);
    }

    [Fact]
    public void ANoteOver500TrimmedCharactersIsMarked()
    {
        var tooLong = Validator.Validate(new TimeEntryWriteRequest(Date, 30, new string('a', 501))).Errors;

        Assert.Equal("Note", Assert.Single(tooLong).PropertyName);
        Assert.True(Validator.Validate(new TimeEntryWriteRequest(Date, 30, $"  {new string('a', 500)}  ")).IsValid);
    }
}

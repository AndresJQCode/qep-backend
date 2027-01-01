using FluentValidation.Results;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>Los textos libres de las acciones del operario, de la novedad suelta y del conteo de recepción.</summary>
public sealed class OperatorTextValidatorTests
{
    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset At = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    private static ValidationResult Confirm(string deviceId = "zebra-01", string? overrideReason = null) =>
        new ConfirmTaskLineValidator().Validate(ConfirmTaskLineCommand.From(
            Id, Id, Id, new ConfirmTaskLineRequest(Id, Id, Id, null, 1, overrideReason, At, deviceId)));

    private static ValidationResult Take(IReadOnlyList<string>? serials) =>
        new TakeTaskLineValidator().Validate(
            TakeTaskLineCommand.From(Id, Id, Id, new TakeTaskLineRequest(Id, Id, null, 1, At, "zebra-01", serials)));

    private static ValidationResult ReportIncident(string note = "Caja rota", string? rawCode = null) =>
        new ReportIncidentValidator().Validate(ReportIncidentCommand.From(
            Id,
            new ReportIncidentRequest(Id, "LocationMismatch", null, null, null, null, rawCode, note, null, null, At, "zebra-01")));

    private static ValidationResult ReceiptCount(
        string? lotCode = null, string? serial = null, string? rawCode = null, string? deviceId = null) =>
        new RecordReceiptCountValidator().Validate(RecordReceiptCountCommand.From(
            Id, Id,
            new RecordReceiptCountRequest(
                Id, null, 1, lotCode, null, null, null, rawCode, deviceId, At, false, false, Serial: serial)));

    private static void AssertOnly(string field, ValidationResult result) =>
        Assert.Equal(field, Assert.Single(result.Errors).PropertyName);

    // Un elemento nulo del cuerpo tiene que seguir siendo del campo, no un 500 al recortar.
    [Fact]
    public void ANullSerialIsAFieldError() => AssertOnly("Serials", Take([null!, "S1"]));

    [Fact]
    public void ADeviceWithANullCharacterIsInvalid()
    {
        string[] devices = ['\0' + "zebra", "zeb" + '\0' + "ra", "zebra" + '\0', "" + '\0'];

        Assert.All(devices, device =>
        {
            AssertOnly("DeviceId", Confirm(device));
            AssertOnly(
                "DeviceId",
                new ChangeMyAvailabilityValidator().Validate(
                    ChangeMyAvailabilityCommand.From(Id, new ChangeAvailabilityRequest("Available", null, Id, device))));
        });
    }

    [Fact]
    public void AReceiptDeviceWithANullCharacterIsInvalid()
    {
        AssertOnly("DeviceId", ReceiptCount(deviceId: "zebra" + '\0'));
        Assert.True(ReceiptCount().IsValid);
    }

    [Fact]
    public void AnOverrideReasonWithANullCharacterIsInvalid() =>
        AssertOnly("OverrideReason", Confirm(overrideReason: "Bin" + '\0'));

    [Fact]
    public void ANoteWithANullCharacterIsInvalid()
    {
        var note = "Caja" + '\0';

        AssertOnly(
            "Note",
            new ShortTaskLineValidator().Validate(ShortTaskLineCommand.From(
                Id, Id, Id, new ShortTaskLineRequest(Id, 1, null, "ShortMove", note, At, "zebra-01"))));
        AssertOnly(
            "Note",
            new LocationFullTaskLineValidator().Validate(LocationFullTaskLineCommand.From(
                Id, Id, Id, new LocationFullRequest(Id, Id, note, null, At, "zebra-01"))));
        AssertOnly(
            "Note",
            new WrongItemTaskLineValidator().Validate(WrongItemTaskLineCommand.From(
                Id, Id, Id, new WrongItemTaskLineRequest(Id, "7701", Id, null, 1, false, note, null, At, "zebra-01"))));
    }

    [Fact]
    public void ASerialWithANullCharacterIsInvalid() => AssertOnly("Serials", Take(["S1", "S" + '\0']));

    [Fact]
    public void AScannedCodeWithANullCharacterIsInvalid() =>
        AssertOnly(
            "ScannedCode",
            new WrongItemTaskLineValidator().Validate(WrongItemTaskLineCommand.From(
                Id, Id, Id,
                new WrongItemTaskLineRequest(Id, "77" + '\0', Id, null, 1, false, null, null, At, "zebra-01"))));

    [Fact]
    public void AStandaloneIncidentTextWithANullCharacterIsInvalid()
    {
        AssertOnly("Note", ReportIncident(note: "Caja" + '\0'));
        AssertOnly("RawCode", ReportIncident(rawCode: "77" + '\0'));
        Assert.True(ReportIncident().IsValid);
    }

    [Fact]
    public void AReceiptTextWithANullCharacterIsInvalid()
    {
        AssertOnly("LotCode", ReceiptCount(lotCode: "L" + '\0'));
        AssertOnly("Serial", ReceiptCount(serial: "S" + '\0'));
        AssertOnly("RawCode", ReceiptCount(rawCode: "77" + '\0'));
        Assert.True(ReceiptCount().IsValid);
    }
}

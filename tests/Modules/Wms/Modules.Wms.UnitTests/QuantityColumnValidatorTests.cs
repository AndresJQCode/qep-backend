using System.Globalization;
using FluentValidation;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests;

/// <summary>Las columnas de cantidad son <c>numeric(18,6)</c>: un billón no cabe, y 999999999999.9999999 tampoco porque PostgreSQL lo
/// redondea al billón. Sin el validador sale un 500 (tarjeta 988).</summary>
public sealed class QuantityColumnValidatorTests
{
    private const string AtTheLimit = "1000000000000";
    private const string RoundsToTheLimit = "999999999999.9999999";
    private const string Largest = "999999999999.999999";

    public static TheoryData<string, bool> Quantities =>
        new() { { AtTheLimit, false }, { RoundsToTheLimit, false }, { Largest, true } };

    // Una diferencia también puede ser negativa.
    public static TheoryData<string, bool> SignedQuantities =>
        new()
        {
            { AtTheLimit, false },
            { RoundsToTheLimit, false },
            { Largest, true },
            { "-" + AtTheLimit, false },
            { "-" + RoundsToTheLimit, false },
            { "-" + Largest, true },
        };

    private static decimal Number(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);

    // Sólo mira el campo de la cantidad: lo demás del comando no importa aquí.
    private static void AssertFits<T>(IValidator<T> validator, T command, string property, bool fits) =>
        Assert.Equal(fits, validator.Validate(command).Errors.All(error => error.PropertyName != property));

    [Theory]
    [MemberData(nameof(Quantities))]
    public void CountTaskLine(string quantity, bool fits) =>
        AssertFits(
            new CountTaskLineValidator(),
            new CountTaskLineCommand(default, default, default, default, default, null, Number(quantity), null, "zebra-01"),
            "QuantityCounted",
            fits);

    [Theory]
    [MemberData(nameof(Quantities))]
    public void ShortTaskLine(string quantity, bool fits) =>
        AssertFits(
            new ShortTaskLineValidator(),
            new ShortTaskLineCommand(
                default, default, default, default, Number(quantity), null, "ShortMove", null, null, "zebra-01", null),
            "QuantityFound",
            fits);

    [Theory]
    [MemberData(nameof(Quantities))]
    public void ReportIncident(string quantity, bool fits) =>
        AssertFits(
            new ReportIncidentValidator(),
            new ReportIncidentCommand(
                default, default, "LocationMismatch", null, null, null, Number(quantity), null, "Nota", [], null, null, "zebra-01"),
            "Quantity",
            fits);

    [Theory]
    [MemberData(nameof(Quantities))]
    public void TakeTaskLine(string quantity, bool fits) =>
        AssertFits(
            new TakeTaskLineValidator(),
            new TakeTaskLineCommand(default, default, default, default, default, null, Number(quantity), null, "zebra-01"),
            "Quantity",
            fits);

    [Theory]
    [MemberData(nameof(Quantities))]
    public void PackTaskLine(string quantity, bool fits) =>
        AssertFits(
            new PackTaskLineValidator(),
            new PackTaskLineCommand(default, default, default, default, default, null, Number(quantity), null, "zebra-01"),
            "Quantity",
            fits);

    [Theory]
    [MemberData(nameof(Quantities))]
    public void UnpackTaskLine(string quantity, bool fits) =>
        AssertFits(
            new UnpackTaskLineValidator(),
            new UnpackTaskLineCommand(default, default, default, default, default, Number(quantity), null, "zebra-01"),
            "Quantity",
            fits);

    [Theory]
    [MemberData(nameof(Quantities))]
    public void WrongItem(string quantity, bool fits) =>
        AssertFits(
            new WrongItemTaskLineValidator(),
            new WrongItemTaskLineCommand(
                default, default, default, default, "770", Guid.NewGuid(), null, Number(quantity), false, null, null, null, "zebra-01"),
            "Quantity",
            fits);

    [Theory]
    [MemberData(nameof(Quantities))]
    public void ConfirmTaskLine(string quantity, bool fits) =>
        AssertFits(
            new ConfirmTaskLineValidator(),
            new ConfirmTaskLineCommand(
                default, default, default, default, default, default, null, Number(quantity), null, null, "zebra-01"),
            "Quantity",
            fits);

    [Theory]
    [MemberData(nameof(Quantities))]
    public void CreateMoveTask(string quantity, bool fits) =>
        AssertFits(
            new CreateMoveTaskValidator(),
            new CreateMoveTaskCommand(
                default, default, null, null, null, null, true, null,
                [new MoveTaskLineRequest(Guid.NewGuid(), null, null, Guid.NewGuid(), Guid.NewGuid(), Number(quantity))]),
            "Lines[0].Quantity",
            fits);

    [Theory]
    [MemberData(nameof(Quantities))]
    public void CreatePutawayTask(string quantity, bool fits) =>
        AssertFits(
            new CreatePutawayTaskValidator(),
            new CreatePutawayTaskCommand(
                default, default, null, null, [new PutawayTaskLineRequest(Guid.NewGuid(), null, Number(quantity))], null),
            "Lines[0].Quantity",
            fits);

    [Theory]
    [MemberData(nameof(SignedQuantities))]
    public void RecordReceiptCount(string quantity, bool fits) =>
        AssertFits(
            new RecordReceiptCountValidator(),
            new RecordReceiptCountCommand(
                default, default, Guid.NewGuid(), null, Number(quantity), null, null, "Good", [], null, null, default, false, false),
            "Delta",
            fits);

    [Theory]
    [MemberData(nameof(SignedQuantities))]
    public void ProposeAdjustmentDelta(string quantity, bool fits) =>
        AssertFits(new ProposeAdjustmentValidator(), Proposal(Number(quantity), null), "Lines[0].QuantityDelta", fits);

    [Theory]
    [MemberData(nameof(SignedQuantities))]
    public void ProposeAdjustmentCapturedQuantity(string quantity, bool fits) =>
        AssertFits(new ProposeAdjustmentValidator(), Proposal(1m, Number(quantity)), "Lines[0].CapturedQty", fits);

    private static ProposeAdjustmentCommand Proposal(decimal delta, decimal? captured) =>
        new(
            default,
            default,
            null,
            "Found",
            null,
            null,
            [new AdjustmentLineRequest(default, default, null, null, "Available", delta, null, captured)],
            false);
}

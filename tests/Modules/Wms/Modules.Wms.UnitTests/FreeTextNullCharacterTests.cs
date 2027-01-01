using FluentValidation.Results;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests;

/// <summary>PostgreSQL no admite el carácter nulo: en un texto libre que se guarda es un 422 del campo, no un 500.</summary>
public sealed class FreeTextNullCharacterTests
{
    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset At = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
    private static readonly string Text = "ab" + '\0';

    private static ValidationResult ProposeAdjustment(string? note = null, string? lotCode = null, string? capturedUom = null) =>
        new ProposeAdjustmentValidator().Validate(new ProposeAdjustmentCommand(
            Id, Id, null, "Damage", note, At,
            [new AdjustmentLineRequest(Id, Id, lotCode, null, "Available", 1, capturedUom, null)], false));

    private static ValidationResult Dispatch(string? carrier = null, string? tracking = null) =>
        new DispatchOutboundOrderValidator().Validate(
            new DispatchOutboundOrderCommand(Id, Id, 1, [Id], carrier, tracking, At, null));

    private static ValidationResult Validate(string field) => field switch
    {
        "resolve-note" => new ResolveIncidentValidator().Validate(new ResolveIncidentCommand(Id, Id, 1, "Accept", Text)),
        "resolve-lot" => new ResolveIncidentValidator().Validate(
            new ResolveIncidentCommand(Id, Id, 1, "AcceptIntoStock", null, Text)),
        "reject-incident" => new RejectIncidentValidator().Validate(new RejectIncidentCommand(Id, Id, 1, Text)),
        "adjustment-note" => ProposeAdjustment(note: Text),
        "adjustment-lot" => ProposeAdjustment(lotCode: Text),
        "adjustment-uom" => ProposeAdjustment(capturedUom: Text),
        "reject-adjustment" => new RejectAdjustmentValidator().Validate(new RejectAdjustmentCommand(Id, Id, 1, Text)),
        "cancel-order" => new CancelOutboundOrderValidator().Validate(new CancelOutboundOrderCommand(Id, Id, Text, 1)),
        "accept-short" => new AcceptShortOutboundOrderValidator().Validate(new AcceptShortOutboundOrderCommand(Id, Id, 1, Text)),
        "carrier" => Dispatch(carrier: Text),
        "tracking" => Dispatch(tracking: Text),
        "move-note" => new CreateMoveTaskValidator().Validate(
            new CreateMoveTaskCommand(Id, Id, null, null, null, Text, true, null, [new MoveTaskLineRequest(Id, null, null, Id, Id, 1)])),
        "putaway-note" => new CreatePutawayTaskValidator().Validate(
            new CreatePutawayTaskCommand(Id, Id, null, Text, [new PutawayTaskLineRequest(Id, null, 1)])),
        "hold" => new HoldTaskValidator().Validate(new HoldTaskCommand(Id, Id, 1, Text)),
        "assign" => new AssignTaskValidator().Validate(new AssignTaskCommand(Id, Id, Id, 1, Text)),
        "cancel-task" => new CancelTaskValidator().Validate(new CancelTaskCommand(Id, Id, Text, 1)),
        "cancel-line" => new CancelTaskLineValidator().Validate(new CancelTaskLineCommand(Id, Id, Id, Text, 1)),
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, "Unknown field."),
    };

    [Theory]
    [InlineData("resolve-note", "Note")]
    [InlineData("resolve-lot", "LotCode")]
    [InlineData("reject-incident", "Note")]
    [InlineData("adjustment-note", "Note")]
    [InlineData("adjustment-lot", "Lines[0].LotCode")]
    [InlineData("adjustment-uom", "Lines[0].CapturedUom")]
    [InlineData("reject-adjustment", "Note")]
    [InlineData("cancel-order", "Reason")]
    [InlineData("accept-short", "Note")]
    [InlineData("carrier", "CarrierName")]
    [InlineData("tracking", "TrackingNumber")]
    [InlineData("move-note", "Note")]
    [InlineData("putaway-note", "Note")]
    [InlineData("hold", "Reason")]
    [InlineData("assign", "Reason")]
    [InlineData("cancel-task", "Reason")]
    [InlineData("cancel-line", "Reason")]
    public void ATextWithANullCharacterIsAFieldError(string field, string property) =>
        Assert.Equal(property, Assert.Single(Validate(field).Errors).PropertyName);
}

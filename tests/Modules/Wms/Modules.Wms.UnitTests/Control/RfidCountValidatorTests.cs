using FluentValidation.Results;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Control;

/// <summary>Los dos validadores del conteo por RFID comparten las reglas del lote de EPC: esos casos se prueban en los dos.</summary>
public sealed class RfidCountValidatorTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid Warehouse = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    private static ValidationResult Submit(
        IReadOnlyList<string>? epcs = null,
        IReadOnlyList<RfidCountQuantityRequest?>? quantities = null,
        DateTimeOffset? occurredAt = null,
        string? deviceId = "c72-01",
        bool noDate = false) =>
        new SubmitRfidCountValidator().Validate(SubmitRfidCountCommand.From(
            Tenant,
            Warehouse,
            new SubmitRfidCountRequest(
                Guid.CreateVersion7(), epcs ?? [], quantities, noDate ? null : occurredAt ?? Now, deviceId)));

    private static IReadOnlyList<ValidationResult> Both(IReadOnlyList<string>? epcs) =>
    [
        new PreviewRfidCountValidator().Validate(
            PreviewRfidCountQuery.From(Tenant, Warehouse, new PreviewRfidCountRequest(Guid.CreateVersion7(), epcs))),
        new SubmitRfidCountValidator().Validate(SubmitRfidCountCommand.From(
            Tenant, Warehouse, new SubmitRfidCountRequest(Guid.CreateVersion7(), epcs, null, Now, "c72-01"))),
    ];

    private static string[] Epcs(int count, string epc = "ABCD") => [.. Enumerable.Repeat(epc, count)];

    private static string[] Fields(ValidationResult result) => [.. result.Errors.Select(error => error.PropertyName).Distinct()];

    private static RfidCountQuantityRequest Quantity(decimal? quantity, Guid? variant = null) =>
        new(variant ?? Guid.CreateVersion7(), quantity);

    [Theory]
    [InlineData(0, true)]
    [InlineData(2000, true)]
    [InlineData(2001, false)]
    public void UpToTwoThousandEpcsAndNoneIsValid(int count, bool valid) =>
        Assert.All(Both(Epcs(count)), result =>
        {
            Assert.Equal(valid, result.IsValid);
            Assert.Equal(valid ? 0 : 1, result.Errors.Count);
            Assert.All(result.Errors, error => Assert.Equal("Epcs", error.PropertyName));
        });

    [Fact]
    public void MoreThanTwoThousandMalformedEpcsAnswerOneErrorOnly() =>
        Assert.All(Both(Epcs(2001, "XYZ")), result => Assert.Single(result.Errors));

    // Un cuerpo sin la lista no es «no se leyó nada»: propondría dar de baja todo.
    [Fact]
    public void AnAbsentEpcListIsRejected() =>
        Assert.All(Both(null), result => Assert.Equal("Epcs", Assert.Single(result.Errors).PropertyName));

    [Fact]
    public void AMalformedEpcNamesItsPosition() =>
        Assert.All(Both(["ABCD", "XYZ"]), result => Assert.Equal("Epcs[1]", Assert.Single(result.Errors).PropertyName));

    [Theory]
    [InlineData(null)]
    [InlineData("-1")]
    [InlineData("1000000000000")]
    public void AQuantityIsRequiredAndNeverNegative(string? quantity)
    {
        var parsed = quantity is null ? (decimal?)null : decimal.Parse(quantity, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(["Quantities[0].Quantity"], Fields(Submit(quantities: [Quantity(parsed)])));
    }

    [Fact]
    public void ZeroAndDecimalQuantitiesAreValid() =>
        Assert.True(Submit(quantities: [Quantity(0m), Quantity(2.5m), Quantity(999_999_999_999.999999m)]).IsValid);

    [Fact]
    public void ARepeatedVariantOrMoreThanFiveHundredQuantitiesFail()
    {
        var variant = Guid.CreateVersion7();

        Assert.Equal(["Quantities"], Fields(Submit(quantities: [Quantity(1m, variant), Quantity(2m, variant)])));
        Assert.True(Submit(quantities: [.. Enumerable.Range(0, 500).Select(_ => Quantity(1m))]).IsValid);
        Assert.Equal(["Quantities"], Fields(Submit(quantities: [.. Enumerable.Range(0, 501).Select(_ => Quantity(1m))])));
        Assert.Equal(["Quantities[0]"], Fields(Submit(quantities: [null])));
    }

    [Fact]
    public void OccurredAtAndDeviceIdAreRequired()
    {
        Assert.Equal(["OccurredAt"], Fields(Submit(noDate: true)));
        Assert.Equal(["DeviceId"], Fields(Submit(deviceId: null)));
        Assert.Equal(["DeviceId"], Fields(Submit(deviceId: new string('d', 65))));
        Assert.True(Submit(deviceId: new string('d', 64)).IsValid);
    }
}

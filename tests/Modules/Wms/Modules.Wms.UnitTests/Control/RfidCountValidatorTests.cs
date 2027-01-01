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
        bool noDate = false,
        IReadOnlyList<RfidCountPlacementRequest?>? placements = null) =>
        new SubmitRfidCountValidator().Validate(SubmitRfidCountCommand.From(
            Tenant,
            Warehouse,
            new SubmitRfidCountRequest(
                Guid.CreateVersion7(), epcs ?? [], quantities, noDate ? null : occurredAt ?? Now, deviceId, placements)));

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

    // El validador mide recortado y el conteo guarda el comando en varchar(64): lo de los extremos no debe llegar a la columna.
    [Fact]
    public void TheDeviceTravelsTrimmed()
    {
        var device = new string('d', 60);
        var command = SubmitRfidCountCommand.From(
            Tenant, Warehouse,
            new SubmitRfidCountRequest(Guid.CreateVersion7(), [], null, Now, new string(' ', 10) + device));

        Assert.True(new SubmitRfidCountValidator().Validate(command).IsValid);
        Assert.Equal(device, command.DeviceId);
    }

    [Fact]
    public void PlacementsAreOptionalAndOnePerVariant()
    {
        var variant = Guid.CreateVersion7();
        var slot = Guid.CreateVersion7();
        RfidCountPlacementRequest Placement(Guid? of = null) => new(of ?? Guid.CreateVersion7(), slot);

        Assert.True(Submit().IsValid);
        Assert.True(Submit(placements: []).IsValid);
        // Dos productos pueden ir al mismo slot.
        Assert.True(Submit(placements: [Placement(), Placement()]).IsValid);
        Assert.True(Submit(placements: [.. Enumerable.Range(0, 500).Select(_ => Placement())]).IsValid);
        Assert.Equal(["Placements"], Fields(Submit(placements: [Placement(variant), Placement(variant)])));
        Assert.Equal(["Placements"], Fields(Submit(placements: [.. Enumerable.Range(0, 501).Select(_ => Placement())])));
        Assert.Equal(["Placements[0]"], Fields(Submit(placements: [null])));
    }

    // El recibo guarda este hash: si un envío sin «placements» cambiara de hash, un reintento que cruce el despliegue recibiría 409.
    // El literal se calculó con el cuerpo de la rebanada 1.
    [Fact]
    public void ABodyWithoutPlacementsKeepsItsHash()
    {
        var body = new SubmitRfidCountRequest(
            Guid.Parse("11111111-1111-1111-1111-111111111111"),
            ["ABCD"],
            [new RfidCountQuantityRequest(Guid.Parse("22222222-2222-2222-2222-222222222222"), 2.5m)],
            Now,
            "c72-01");

        Assert.Equal("993e7a7b6578d1e4df88afba190dd69e2163c65196ad0e8c906e6e62ad8d1260", RequestHasher.Hash("POST", "/wms/rfid-counts", body));
    }
}

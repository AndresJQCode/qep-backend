using FluentValidation.Results;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Warehousing;

/// <summary>Los dos validadores de las etiquetas RFID comparten las reglas del lote de EPC: cada caso se prueba en los dos.</summary>
public sealed class RfidTagValidatorTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();

    private static IReadOnlyList<ValidationResult> Validate(IReadOnlyList<string>? epcs) =>
    [
        new LookupRfidTagsValidator().Validate(LookupRfidTagsQuery.From(Tenant, new LookupRfidTagsRequest(epcs))),
        new AssignRfidTagsValidator().Validate(
            AssignRfidTagsCommand.From(Tenant, new AssignRfidTagsRequest(Guid.CreateVersion7(), epcs))),
    ];

    private static string[] Epcs(int count, string epc = "ABCD") => [.. Enumerable.Repeat(epc, count)];

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(500, true)]
    [InlineData(501, false)]
    public void BetweenOneAndFiveHundredEpcs(int count, bool valid) =>
        Assert.All(Validate(Epcs(count)), result =>
        {
            Assert.Equal(valid, result.IsValid);
            Assert.All(result.Errors, error => Assert.Equal("Epcs", error.PropertyName));
        });

    [Theory]
    [InlineData("XYZ")]
    [InlineData(null)]
    public void AMalformedEpcNamesItsPosition(string? second) =>
        Assert.All(Validate(["ABCD", second!]), result => Assert.Equal("Epcs[1]", Assert.Single(result.Errors).PropertyName));

    [Fact]
    public void MoreThanFiveHundredAnswersOneErrorOnly() =>
        Assert.All(Validate(Epcs(501, "XYZ")), result => Assert.Single(result.Errors));

    [Fact]
    public void AnAbsentListIsAnEmptyOne() =>
        Assert.All(Validate(null), result => Assert.Equal("Epcs", Assert.Single(result.Errors).PropertyName));
}

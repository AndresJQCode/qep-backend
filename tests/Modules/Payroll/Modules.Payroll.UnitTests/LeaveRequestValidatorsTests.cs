using FluentValidation;
using Modules.Payroll.Application;

namespace Modules.Payroll.UnitTests;

/// <summary>La forma del cuerpo de las solicitudes: las claves de <c>errors</c> son las del contrato HTTP.</summary>
public sealed class LeaveRequestValidatorsTests
{
    private static readonly DateOnly Start = new(2026, 12, 14);
    private static readonly DateOnly End = new(2026, 12, 18);

    private static string[] Failed<T>(AbstractValidator<T> validator, T request)
    {
        try
        {
            validator.ValidateAndThrow(request);
            return [];
        }
        catch (ValidationException exception)
        {
            return exception.Errors.Select(failure => failure.PropertyName).Distinct().Order().ToArray();
        }
    }

    private static LeaveRequestCreateRequest Valid() => new("Vacation", null, Start, End, null, null, null, null);

    private static string[] FailedCreate(LeaveRequestCreateRequest request) =>
        Failed(new LeaveRequestCreateRequestValidator(), request);

    private static string[] FailedPreview(LeaveRequestCreateRequest request) =>
        Failed(
            new LeaveRequestPreviewRequestValidator(),
            new LeaveRequestPreviewRequest(request.Type, request.CompanyId, request.StartDate, request.EndDate));

    [Fact]
    public void AValidRequestPasses()
    {
        Assert.Empty(FailedCreate(Valid()));
        Assert.Empty(FailedCreate(Valid() with { CompanyId = Guid.CreateVersion7(), Notes = "Viaje familiar" }));
        Assert.Empty(FailedCreate(Valid() with { Notes = new string('a', 500) }));
        Assert.Empty(FailedPreview(Valid()));
        Assert.Empty(FailedPreview(Valid() with { CompanyId = Guid.CreateVersion7() }));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Illness")]
    [InlineData("vacation")]
    public void TheTypeIsTheExactName(string? type)
    {
        Assert.Equal(["Type"], FailedCreate(Valid() with { Type = type }));
        Assert.Equal(["Type"], FailedPreview(Valid() with { Type = type }));
    }

    [Theory]
    [InlineData("Vacation")]
    [InlineData("GeneralIllness")]
    [InlineData("WorkAccident")]
    [InlineData("Maternity")]
    [InlineData("Paternity")]
    [InlineData("PaidLeave")]
    [InlineData("UnpaidLeave")]
    public void AnyOfTheSevenTypesIsValid(string type) =>
        Assert.Empty(FailedCreate(Valid() with { Type = type }));

    [Fact]
    public void AnUnknownTypeFailsOnType() =>
        Assert.Equal(["Type"], FailedCreate(Valid() with { Type = "Sick", IsExtension = true, FileId = Guid.CreateVersion7() }));

    [Fact]
    public void OnlyAnIllnessCanBeAnExtension()
    {
        Assert.Equal(["IsExtension"], FailedCreate(Valid() with { Type = "PaidLeave", IsExtension = true }));
        Assert.Empty(FailedCreate(Valid() with { Type = "PaidLeave", IsExtension = false }));
        Assert.Empty(FailedCreate(Valid() with { Type = "GeneralIllness", IsExtension = true }));
    }

    [Fact]
    public void AVacationCannotCarryAnAttachment()
    {
        Assert.Equal(["FileId"], FailedCreate(Valid() with { FileId = Guid.CreateVersion7() }));
        Assert.Empty(FailedCreate(Valid() with { Type = "PaidLeave", FileId = Guid.CreateVersion7() }));
    }

    [Fact]
    public void ThePreviewOnlyTakesVacations()
    {
        Assert.Equal(["Type"], FailedPreview(Valid() with { Type = "GeneralIllness" }));
        Assert.Equal(["Type"], FailedPreview(Valid() with { Type = "CompensatedVacation" }));
    }

    private static LeaveRequestCreateRequest Compensation() =>
        new("CompensatedVacation", null, null, null, "Viaje familiar", null, null, 6m);

    [Fact]
    public void ACompensationWithDaysAndNoDatesIsValid() => Assert.Empty(FailedCreate(Compensation()));

    [Theory]
    [InlineData("StartDate")]
    [InlineData("EndDate")]
    [InlineData("FileId")]
    [InlineData("IsExtension")]
    public void ACompensationRejectsDatesAttachmentAndExtension(string field)
    {
        var request = field switch
        {
            "StartDate" => Compensation() with { StartDate = Start },
            "EndDate" => Compensation() with { EndDate = End },
            "FileId" => Compensation() with { FileId = Guid.CreateVersion7() },
            _ => Compensation() with { IsExtension = true },
        };

        Assert.Equal([field], FailedCreate(request));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    [InlineData(360.01)]
    [InlineData(1.234)]
    public void ACompensationNeedsValidDays(double? days) =>
        Assert.Equal(["CompensatedDays"], FailedCreate(Compensation() with { CompensatedDays = (decimal?)days }));

    [Theory]
    [InlineData("Vacation")]
    [InlineData("PaidLeave")]
    public void OnlyACompensationCarriesCompensatedDays(string type) =>
        Assert.Equal(["CompensatedDays"], FailedCreate(Valid() with { Type = type, CompensatedDays = 2m }));

    private static string[] FailedUpload(string? fileName, string? mimeType, long? sizeBytes) =>
        Failed(new LeaveAttachmentUploadRequestValidator(), new LeaveAttachmentUploadRequest(fileName, mimeType, sizeBytes));

    [Theory]
    [InlineData("a.pdf", "application/pdf", 10_485_760)]
    [InlineData("b.jpg", "image/jpeg", 1)]
    [InlineData("c.png", "image/png", 182_044)]
    [InlineData("d.webp", "image/webp", 182_044)]
    public void TheUploadSessionAcceptsAPdfOrAnImageUpToTenMegabytes(string fileName, string mimeType, long sizeBytes) =>
        Assert.Empty(FailedUpload(fileName, mimeType, sizeBytes));

    [Theory]
    [InlineData("a.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", 100L, "FileName")]
    [InlineData("a.pdf", "image/png", 100L, "FileName")]
    [InlineData("", "application/pdf", 100L, "FileName")]
    [InlineData("../a.pdf", "application/pdf", 100L, "FileName")]
    [InlineData("a.pdf", "application/pdf", 10_485_761L, "SizeBytes")]
    [InlineData("a.pdf", "application/pdf", 0L, "SizeBytes")]
    [InlineData("a.pdf", "application/pdf", null, "SizeBytes")]
    public void TheUploadSessionRejectsTheRest(string fileName, string mimeType, long? sizeBytes, string field) =>
        Assert.Equal([field], FailedUpload(fileName, mimeType, sizeBytes));

    [Fact]
    public void TheUploadedNameGoesUpTo260CharactersWithoutControlCharacters()
    {
        Assert.Empty(FailedUpload(new string('a', 256) + ".pdf", "application/pdf", 100));
        Assert.Equal(["FileName"], FailedUpload(new string('a', 257) + ".pdf", "application/pdf", 100));
        Assert.Equal(["FileName"], FailedUpload("a\0.pdf", "application/pdf", 100));
    }

    // El nombre vuelve en el Content-Disposition de la descarga: un salto de línea lo parte y un override bidi lo disfraza.
    [Theory]
    [InlineData("a\r\n.pdf")]
    [InlineData("a\u202Egpj.pdf")]
    [InlineData("a\U000E0001.pdf")]
    public void TheUploadedNameRejectsControlAndFormatCharacters(string fileName) =>
        Assert.Equal(["FileName"], FailedUpload(fileName, "application/pdf", 100));

    [Fact]
    public void BothDatesAreRequired()
    {
        Assert.Equal(["StartDate"], FailedCreate(Valid() with { StartDate = null }));
        Assert.Equal(["EndDate"], FailedCreate(Valid() with { EndDate = null }));
        Assert.Equal(["StartDate"], FailedPreview(Valid() with { StartDate = null }));
        Assert.Equal(["EndDate"], FailedPreview(Valid() with { EndDate = null }));
    }

    [Fact]
    public void TheEndCannotPrecedeTheStartNorSpanMoreThan366Days()
    {
        var backwards = Valid() with { EndDate = Start.AddDays(-1) };
        var tooLong = Valid() with { EndDate = Start.AddDays(366) };

        Assert.Equal(["EndDate"], FailedCreate(backwards));
        Assert.Equal(["EndDate"], FailedCreate(tooLong));
        Assert.Equal(["EndDate"], FailedPreview(backwards));
        Assert.Equal(["EndDate"], FailedPreview(tooLong));
    }

    [Fact]
    public void TheNotesGoUpTo500Characters() =>
        Assert.Equal(["Notes"], FailedCreate(Valid() with { Notes = new string('a', 501) }));

    // PostgreSQL no guarda el carácter nulo: sin esta regla saldría como 500.
    [Fact]
    public void TheNotesRejectTheNullCharacter() =>
        Assert.Equal(["Notes"], FailedCreate(Valid() with { Notes = "a\0b" }));

    private static string[] FailedReject(string? reason) =>
        Failed(new LeaveRequestRejectRequestValidator(), new LeaveRequestRejectRequest(reason));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a\0b")]
    public void TheRejectionNeedsAReason(string? reason) =>
        Assert.Equal(["RejectionReason"], FailedReject(reason));

    [Fact]
    public void TheReasonGoesUpTo500Characters() =>
        Assert.Equal(["RejectionReason"], FailedReject(new string('a', 501)));

    [Fact]
    public void AReasonOf500Passes() => Assert.Empty(FailedReject(new string('a', 500)));
}

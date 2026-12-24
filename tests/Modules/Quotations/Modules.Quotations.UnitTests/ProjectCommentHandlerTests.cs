using BuildingBlocks.Application;
using FluentValidation;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Los comentarios de la cotización de proyecto con plan y sus adjuntos (spec 2026-12-15 §2): lo que se declara antes de subir y
/// los archivos que un comentario puede nombrar. Sólo se doblan los puertos del módulo, como en las pruebas vecinas.
/// </summary>
public sealed class ProjectCommentHandlerTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid SubjectId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly MemberId Lead = new(Guid.CreateVersion7());
    private static readonly Guid EstimatorId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static Quotation NewPlan() =>
        Quotation.CreateProjectPlan(
            QuotationId.New(), TenantId, "QUO-2026-0001", ClientId, Lead,
            new ProjectPlanHeader("Portal de pacientes", "Un portal para agendar citas", EstimatorId, null),
            "COP", false, [], Lead, Now);

    private static AddProjectCommentHandler NewAddHandler(
        Quotation quotation,
        InMemoryProjectQuotationCommentRepository comments,
        StubProjectCommentAttachmentStorage storage,
        TokenAwareQuotationsUnitOfWork unitOfWork,
        RecordingQuotationAuditPublisher audit) =>
        new(
            new StubQuotationRepository(quotation),
            comments,
            storage,
            unitOfWork,
            audit,
            new StubQuotationAdvisorLookup("lider@example.com", "Líder Uno"),
            new StubMembershipDirectory(Lead.Value),
            new StubExecutionContext(SubjectId, TenantId),
            new FixedClock(Now),
            FixedTenantModules.Simulated,
            new AddProjectCommentValidator());

    // CA-5 del lado del módulo: un archivo que Storage no encuentra para ESTA cotización (de otra, pendiente, rechazado o inexistente)
    // es el mismo 422 en el campo del archivo que sobra; no se guarda nada ni se audita.
    [Fact]
    public async Task AFileThatIsNotAvailableForThisQuotationIsCommentFileInvalid()
    {
        var quotation = NewPlan();
        var storage = new StubProjectCommentAttachmentStorage();
        var own = storage.Seed(quotation.Id.Value);
        var ofAnotherQuotation = storage.Seed(Guid.CreateVersion7());
        var comments = new InMemoryProjectQuotationCommentRepository();
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();
        var audit = new RecordingQuotationAuditPublisher();

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            NewAddHandler(quotation, comments, storage, unitOfWork, audit).HandleAsync(
                new AddProjectCommentCommand(
                    TenantId, quotation.Id.Value, new AddProjectCommentRequest("Con archivos.", [own, ofAnotherQuotation])),
                TestContext.Current.CancellationToken));

        Assert.Equal("quotation.project.comment_file_invalid", error.Code);
        Assert.Equal(["FileIds[1]"], error.FieldErrors.Keys);
        Assert.Empty(comments.Added);
        Assert.Equal(0, unitOfWork.Saves);
        Assert.Empty(audit.Actions);
    }

    [Fact]
    public async Task SixFilesOrARepeatedOneAreAValidationErrorOnFileIds()
    {
        var quotation = NewPlan();
        var storage = new StubProjectCommentAttachmentStorage();
        var files = Enumerable.Range(0, 6).Select(_ => storage.Seed(quotation.Id.Value)).ToList();

        foreach (var fileIds in new List<Guid>[] { files, [files[0], files[0]] })
        {
            var comments = new InMemoryProjectQuotationCommentRepository();
            var error = await Assert.ThrowsAsync<ValidationException>(() =>
                NewAddHandler(quotation, comments, storage, new TokenAwareQuotationsUnitOfWork(), new RecordingQuotationAuditPublisher())
                    .HandleAsync(
                        new AddProjectCommentCommand(TenantId, quotation.Id.Value, new AddProjectCommentRequest("Hola.", fileIds)),
                        TestContext.Current.CancellationToken));

            Assert.Equal("FileIds", Assert.Single(error.Errors).PropertyName);
            Assert.Empty(comments.Added);
        }
    }

    [Fact]
    public async Task ACommentKeepsTheFilesInOrderAndDoesNotBumpTheVersion()
    {
        var quotation = NewPlan();
        var storage = new StubProjectCommentAttachmentStorage();
        var first = storage.Seed(quotation.Id.Value, "b.pdf");
        var second = storage.Seed(quotation.Id.Value, "a.png", "image/png", 99);
        var comments = new InMemoryProjectQuotationCommentRepository();
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();
        var audit = new RecordingQuotationAuditPublisher();

        var saved = await NewAddHandler(quotation, comments, storage, unitOfWork, audit).HandleAsync(
            new AddProjectCommentCommand(
                TenantId, quotation.Id.Value, new AddProjectCommentRequest("  Revisa el alcance.  ", [second, first])),
            TestContext.Current.CancellationToken);

        Assert.Equal("Revisa el alcance.", saved.Text);
        Assert.Equal([("a.png", "image/png", 99L), ("b.pdf", "application/pdf", 2048L)],
            saved.Files.Select(file => (file.Name, file.MimeType, file.SizeBytes)));
        Assert.Equal([second, first], saved.Files.Select(file => file.FileId));
        Assert.Equal(Lead.Value, saved.AuthorMemberId);
        Assert.Equal("Líder Uno", saved.AuthorName);
        Assert.Single(comments.Added);
        Assert.Equal((1, 1L), (unitOfWork.Saves, quotation.Version));
        Assert.Equal(["quotation.project.comment_added"], audit.Actions);
    }

    // Un comentario se escribe en cualquier estado: la cotización anulada también tiene hilo.
    [Fact]
    public async Task AVoidedQuotationStillTakesComments()
    {
        var quotation = NewPlan();
        quotation.Void(Lead, Now);
        var comments = new InMemoryProjectQuotationCommentRepository();

        var saved = await NewAddHandler(
                quotation, comments, new StubProjectCommentAttachmentStorage(), new TokenAwareQuotationsUnitOfWork(),
                new RecordingQuotationAuditPublisher())
            .HandleAsync(
                new AddProjectCommentCommand(TenantId, quotation.Id.Value, new AddProjectCommentRequest("Sigue el hilo.", null)),
                TestContext.Current.CancellationToken);

        Assert.Empty(saved.Files);
        Assert.Single(comments.Added);
    }

    // CA-5, descarga: sólo se baja un archivo que un comentario de ESTA cotización nombra.
    [Fact]
    public async Task OnlyAFileOfACommentOfThisQuotationIsDownloaded()
    {
        var quotation = NewPlan();
        var storage = new StubProjectCommentAttachmentStorage();
        var own = storage.Seed(quotation.Id.Value);
        var ofAnother = storage.Seed(Guid.CreateVersion7());
        var uploadedButNotAttached = storage.Seed(quotation.Id.Value);
        var comments = new InMemoryProjectQuotationCommentRepository();
        comments.Add(ProjectQuotationComment.Create(
            Guid.CreateVersion7(), TenantId, quotation.Id, Lead.Value, "Con archivo.",
            [new ProjectQuotationCommentFile(own, "acta.pdf", "application/pdf", 2048)], Now));
        var handler = new GetProjectCommentFileDownloadHandler(
            new StubQuotationRepository(quotation), comments, storage, new StubExecutionContext(SubjectId, TenantId),
            FixedTenantModules.Simulated);

        var url = await handler.HandleAsync(
            new GetProjectCommentFileDownloadQuery(TenantId, quotation.Id.Value, own), TestContext.Current.CancellationToken);
        Assert.Equal($"https://r2.test/{own}", url.Url);

        foreach (var fileId in new[] { ofAnother, uploadedButNotAttached, Guid.CreateVersion7() })
        {
            var notFound = await Assert.ThrowsAsync<ResourceNotFoundException>(() => handler.HandleAsync(
                new GetProjectCommentFileDownloadQuery(TenantId, quotation.Id.Value, fileId), TestContext.Current.CancellationToken));
            Assert.Equal("quotation.project.comment_file_not_found", notFound.Code);
        }
    }

    // CA-5, completar: el archivo de otra cotización se responde como el que no existe (422), y uno de esta se completa.
    [Fact]
    public async Task CompletingAFileOfAnotherQuotationIsCommentFileInvalid()
    {
        var quotation = NewPlan();
        var storage = new StubProjectCommentAttachmentStorage();
        var own = storage.Seed(quotation.Id.Value);
        var ofAnother = storage.Seed(Guid.CreateVersion7());
        var handler = new CompleteProjectCommentAttachmentHandler(
            new StubQuotationRepository(quotation), storage, new StubExecutionContext(SubjectId, TenantId), FixedTenantModules.Simulated);

        var completed = await handler.HandleAsync(
            new CompleteProjectCommentAttachmentCommand(TenantId, quotation.Id.Value, own), TestContext.Current.CancellationToken);
        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() => handler.HandleAsync(
            new CompleteProjectCommentAttachmentCommand(TenantId, quotation.Id.Value, ofAnother), TestContext.Current.CancellationToken));

        Assert.Equal("available", completed.Status);
        Assert.Equal("quotation.project.comment_file_invalid", error.Code);

        storage.Completion = ProjectCommentAttachmentCompletion.Rejected;
        var rejected = await handler.HandleAsync(
            new CompleteProjectCommentAttachmentCommand(TenantId, quotation.Id.Value, own), TestContext.Current.CancellationToken);
        Assert.Equal("rejected", rejected.Status);
    }

    [Fact]
    public async Task TheUploadIsOpenedForTheQuotationAndTheUrlIsAbsolute()
    {
        var quotation = NewPlan();
        var storage = new StubProjectCommentAttachmentStorage();
        var handler = new OpenProjectCommentAttachmentHandler(
            new StubQuotationRepository(quotation), storage, new StubExecutionContext(SubjectId, TenantId), FixedTenantModules.Simulated,
            new OpenProjectCommentAttachmentValidator());

        var session = await handler.HandleAsync(
            new OpenProjectCommentAttachmentCommand(
                TenantId, quotation.Id.Value, new ProjectCommentAttachmentRequest(" acta.pdf ", "application/pdf", 2048)),
            TestContext.Current.CancellationToken);

        Assert.Equal([quotation.Id.Value], storage.OpenedFor);
        Assert.StartsWith("https://r2.test/", session.UploadUrl, StringComparison.Ordinal);
        Assert.Equal("application/pdf", session.Headers["Content-Type"]);
    }

    // Cada declaración fuera de forma se marca en su propio campo (el validador da el campo; Storage vuelve a revisar la
    // declaración). Los 10 MB son el tope de ProjectCommentAttachmentRules.
    [Theory]
    [InlineData("virus.exe", "application/octet-stream", 1000L, "Name")]
    [InlineData("../acta.pdf", "application/pdf", 1000L, "Name")]
    [InlineData("foto.png", "application/pdf", 1000L, "MimeType")]
    [InlineData("acta.pdf", "application/pdf", 0L, "SizeBytes")]
    [InlineData("acta.pdf", "application/pdf", 10_485_761L, "SizeBytes")]
    public void OpeningAnUploadOutOfShapeIsAValidationErrorOnItsField(
        string name, string mimeType, long sizeBytes, string field)
    {
        var result = new OpenProjectCommentAttachmentValidator().Validate(
            new ProjectCommentAttachmentRequest(name, mimeType, sizeBytes));

        Assert.False(result.IsValid);
        Assert.Equal([field], result.Errors.Select(error => error.PropertyName).Distinct());
    }

    [Theory]
    [InlineData("acta.pdf", "application/pdf", 1L)]
    [InlineData("foto.JPG", "image/jpg", 10_485_760L)]
    [InlineData("captura.webp", "image/webp", 2048L)]
    public void ADeclarationThatFitsTheRulesPasses(string name, string mimeType, long sizeBytes)
    {
        var result = new OpenProjectCommentAttachmentValidator().Validate(
            new ProjectCommentAttachmentRequest(name, mimeType, sizeBytes));

        Assert.True(result.IsValid);
    }
}

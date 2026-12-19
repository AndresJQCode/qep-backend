using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Los comentarios del hilo de la cotización de proyecto con plan y sus archivos por HTTP (spec 2026-12-15 §2, D-14), contra Postgres y
/// un R2 en memoria: subir, completar y adjuntar con sólo <c>projects.read</c>, y que un archivo de otra cotización no se pueda
/// adjuntar, completar ni descargar (CA-5). Cada prueba prende <c>projects</c> en su propio tenant. Datos de seed del harness y textos
/// inventados.
/// </summary>
public sealed class ProjectQuotationCommentsApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private static readonly byte[] PdfBytes = "%PDF-1.7\nacta de reunion"u8.ToArray();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Setup(
        QepApiFactory Factory,
        HttpClient Manager,
        HttpClient Reader,
        Guid TenantId,
        Guid LeadId,
        Guid ClientId,
        Guid EstimatorId,
        Guid ReaderMemberId);

    // Un tenant con el módulo prendido, el dueño como líder (gestor), un estimador y otro compañero que sólo lee y comenta.
    private async Task<Setup> SetUpAsync()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, manager) = await RegisterTenantAsync(factory, ProjectManagerPermissions);
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Projects);
        var clientId = await CreateActiveCustomerAsync(manager, tenantId);
        var leadId = await ExternalOrderServiceTests.OwnerMembershipIdAsync(factory, tenantId, ownerUserId);
        var (estimatorId, _) = await SeedProjectMemberAsync(factory, tenantId, "Estela Estimadora");
        var (readerMemberId, readerUserId) = await SeedMemberAsync(factory, tenantId, "Otto Otro");
        var reader = CreateClient(factory, readerUserId.ToString(), tenantId.ToString(), ProjectReaderPermissions);
        return new Setup(factory, manager, reader, tenantId, leadId, clientId, estimatorId, readerMemberId);
    }

    private static string QuotationsOf(Guid tenantId) => $"{ProjectsUrl(tenantId)}/quotations";

    private static Task<ProjectQuotationDto> NewQuotationAsync(Setup setup, string name = "Portal de pacientes") =>
        CreateAsync(
            setup.Manager,
            setup.TenantId,
            new
            {
                clientId = setup.ClientId,
                name,
                clientRequest = "Un portal para que los pacientes agenden y consulten sus citas.",
                leadMemberId = setup.LeadId,
                estimatorMemberId = setup.EstimatorId,
                promisedOn = "2027-02-01",
            });

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static async Task<string> StagingKeyAsync(QepApiFactory factory, Guid fileId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        return await dbContext.Database
            .SqlQuery<string>($"SELECT storage_key AS \"Value\" FROM storage.file_resources WHERE id = {fileId}")
            .SingleAsync(Ct);
    }

    private static async Task<IReadOnlyList<string>> AuditActionsOfAsync(QepApiFactory factory, Guid quotationId) =>
        [.. (await OutboxMessagesAsync(factory, "platform.audit.recorded.v1"))
            .Where(message => message.PayloadJson.Contains(quotationId.ToString(), StringComparison.OrdinalIgnoreCase))
            .Select(message => JsonDocument.Parse(message.PayloadJson).RootElement.GetProperty("action").GetString()!)];

    private static async Task<long> CommentCountAsync(QepApiFactory factory, Guid quotationId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        return await dbContext.ProjectQuotationComments.CountAsync(
            comment => comment.QuotationId == new QuotationId(quotationId), Ct);
    }

    private static Task<HttpResponseMessage> OpenAsync(
        HttpClient client, Guid tenantId, Guid quotationId, string name, string mimeType, long sizeBytes, string? evidence = null) =>
        SendAsync(
            client,
            HttpMethod.Post,
            $"{QuotationsOf(tenantId)}/{quotationId}/comments/attachments",
            new { name, mimeType, sizeBytes },
            evidence);

    // Abre, "sube" al R2 en memoria (lo que hace el PUT del navegador) y completa: el archivo queda disponible.
    private static async Task<Guid> UploadAsync(
        Setup setup, HttpClient client, Guid quotationId, string name = "acta.pdf", string? evidence = null)
    {
        using var opened = await OpenAsync(
            client, setup.TenantId, quotationId, name, "application/pdf", PdfBytes.Length, evidence);
        var session = await JsonOfAsync(opened, HttpStatusCode.Created);
        var fileId = session.GetProperty("fileId").GetGuid();
        setup.Factory.ObjectStorage.Upload(await StagingKeyAsync(setup.Factory, fileId), PdfBytes);
        using var completed = await SendAsync(
            client, HttpMethod.Post, $"{QuotationsOf(setup.TenantId)}/{quotationId}/comments/attachments/{fileId}/complete");
        var status = await JsonOfAsync(completed, HttpStatusCode.OK);
        Assert.Equal("available", status.GetProperty("status").GetString());
        return fileId;
    }

    private static Task<HttpResponseMessage> CommentAsync(
        HttpClient client, Guid tenantId, Guid quotationId, string text, IReadOnlyList<Guid>? fileIds = null, string? evidence = null) =>
        SendAsync(
            client,
            HttpMethod.Post,
            $"{QuotationsOf(tenantId)}/{quotationId}/comments",
            new { text, fileIds = fileIds ?? [] },
            evidence);

    [Fact]
    public async Task AReaderUploadsAndCommentsWithAFile()
    {
        var setup = await SetUpAsync();
        using var manager = setup.Manager;
        using var reader = setup.Reader;
        var quotation = await NewQuotationAsync(setup);

        using var opened = await OpenAsync(
            setup.Reader, setup.TenantId, quotation.Id, "acta.pdf", "application/pdf", PdfBytes.Length,
            "projects_quotation_comment_attachment_opened.json");
        var session = await JsonOfAsync(opened, HttpStatusCode.Created);
        var fileId = session.GetProperty("fileId").GetGuid();
        // La URL firmada viaja absoluta y las cabeceras se mandan tal cual en el PUT; el dueño lo deriva el servidor, no hay clave.
        Assert.StartsWith("https://r2.test/", session.GetProperty("uploadUrl").GetString(), StringComparison.Ordinal);
        Assert.Equal("application/pdf", session.GetProperty("headers").GetProperty("Content-Type").GetString());
        Assert.False(session.TryGetProperty("uploadKey", out _));
        setup.Factory.ObjectStorage.Upload(await StagingKeyAsync(setup.Factory, fileId), PdfBytes);
        using var completed = await SendAsync(
            setup.Reader, HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{quotation.Id}/comments/attachments/{fileId}/complete");
        Assert.Equal("available", (await JsonOfAsync(completed, HttpStatusCode.OK)).GetProperty("status").GetString());

        using var added = await CommentAsync(
            setup.Reader, setup.TenantId, quotation.Id, "  Subí el acta de la reunión.  ", [fileId],
            "projects_quotation_comment_added.json");

        var comment = await JsonOfAsync(added, HttpStatusCode.Created);
        Assert.Equal("Subí el acta de la reunión.", comment.GetProperty("text").GetString());
        Assert.Equal(setup.ReaderMemberId, comment.GetProperty("authorMemberId").GetGuid());
        Assert.Equal("Otto Otro", comment.GetProperty("authorName").GetString());
        var file = Assert.Single(comment.GetProperty("files").EnumerateArray());
        Assert.Equal(
            (fileId, "acta.pdf", "application/pdf", (long)PdfBytes.Length),
            (file.GetProperty("fileId").GetGuid(), file.GetProperty("name").GetString(), file.GetProperty("mimeType").GetString(),
                file.GetProperty("sizeBytes").GetInt64()));

        // Un segundo comentario sin archivos: la lista los trae del más nuevo al más viejo, con el archivo del primero.
        using var second = await CommentAsync(setup.Reader, setup.TenantId, quotation.Id, "Y esto sin archivos.");
        var secondId = (await JsonOfAsync(second, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        using var listed = await SendAsync(
            setup.Reader, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{quotation.Id}/comments",
            evidence: "projects_quotation_comments_list.json");
        var items = (await JsonOfAsync(listed, HttpStatusCode.OK)).EnumerateArray().ToList();
        Assert.Equal(
            [secondId, comment.GetProperty("id").GetGuid()], items.Select(item => item.GetProperty("id").GetGuid()));
        Assert.Empty(items[0].GetProperty("files").EnumerateArray());
        Assert.Equal(fileId, items[1].GetProperty("files")[0].GetProperty("fileId").GetGuid());

        // Comentar no es editar: la cotización sigue en su versión, y cada comentario deja su auditoría.
        using var detail = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{quotation.Id}");
        Assert.Equal(quotation.Version, (await JsonOfAsync(detail, HttpStatusCode.OK)).GetProperty("version").GetInt64());
        Assert.Equal(2, (await AuditActionsOfAsync(setup.Factory, quotation.Id)).Count(action => action == "quotation.project.comment_added"));
        Assert.Equal(2L, await CommentCountAsync(setup.Factory, quotation.Id));
    }

    // CA-5: un archivo subido y completado en la cotización B no se puede adjuntar, completar ni descargar desde la cotización A.
    [Fact]
    public async Task AFileOfAnotherQuotationCannotBeAttachedOrDownloaded()
    {
        var setup = await SetUpAsync();
        using var manager = setup.Manager;
        using var reader = setup.Reader;
        var quotationA = await NewQuotationAsync(setup, "Portal A");
        var quotationB = await NewQuotationAsync(setup, "Portal B");
        var fileB = await UploadAsync(setup, setup.Reader, quotationB.Id);
        using var inB = await CommentAsync(setup.Reader, setup.TenantId, quotationB.Id, "El acta de B.", [fileB]);
        Assert.Equal(HttpStatusCode.Created, inB.StatusCode);

        // Adjuntar: el mismo 422 que un archivo inexistente, en el campo del archivo.
        using var attach = await CommentAsync(
            setup.Reader, setup.TenantId, quotationA.Id, "Con el archivo de B.", [fileB],
            "projects_quotation_comment_foreign_file_invalid.json");
        var problem = await ProblemAsync(attach, HttpStatusCode.UnprocessableEntity, "quotation.project.comment_file_invalid");
        Assert.True(problem.GetProperty("errors").TryGetProperty("fileIds[0]", out _), problem.GetRawText());
        Assert.Equal(0L, await CommentCountAsync(setup.Factory, quotationA.Id));

        // Completar: lo mismo.
        using var complete = await SendAsync(
            setup.Reader, HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{quotationA.Id}/comments/attachments/{fileB}/complete");
        await ProblemAsync(complete, HttpStatusCode.UnprocessableEntity, "quotation.project.comment_file_invalid");

        // Descargar: ningún comentario de A nombra el archivo, y el de B sí se baja desde B.
        using var download = await SendAsync(
            setup.Reader, HttpMethod.Get,
            $"{QuotationsOf(setup.TenantId)}/{quotationA.Id}/comments/attachments/{fileB}/download",
            evidence: "projects_quotation_comment_foreign_file_download_not_found.json");
        await ProblemAsync(download, HttpStatusCode.NotFound, "quotation.project.comment_file_not_found");
        using var own = await SendAsync(
            setup.Reader, HttpMethod.Get,
            $"{QuotationsOf(setup.TenantId)}/{quotationB.Id}/comments/attachments/{fileB}/download");
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
    }

    // Un archivo subido que nunca se adjuntó tampoco se baja: la descarga la autoriza un comentario, no la subida.
    [Fact]
    public async Task TheDownloadOfOwnFileGivesTheStorageUrlAndNeedsAComment()
    {
        var setup = await SetUpAsync();
        using var manager = setup.Manager;
        using var reader = setup.Reader;
        var quotation = await NewQuotationAsync(setup);
        var attached = await UploadAsync(setup, setup.Reader, quotation.Id, "adjunto.pdf");
        var loose = await UploadAsync(setup, setup.Reader, quotation.Id, "suelto.pdf");
        using var added = await CommentAsync(setup.Reader, setup.TenantId, quotation.Id, "Con un archivo.", [attached]);
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var url = $"{QuotationsOf(setup.TenantId)}/{quotation.Id}/comments/attachments";

        using var download = await SendAsync(setup.Reader, HttpMethod.Get, $"{url}/{attached}/download");
        var body = await JsonOfAsync(download, HttpStatusCode.OK);
        var link = body.GetProperty("url").GetString()!;
        // La URL firmada se toma de AbsoluteUri y apunta al objeto del archivo, no a la subida.
        Assert.StartsWith("https://r2.test/", link, StringComparison.Ordinal);
        Assert.DoesNotContain("staging/", link, StringComparison.Ordinal);
        using var notAttached = await SendAsync(setup.Reader, HttpMethod.Get, $"{url}/{loose}/download");
        await ProblemAsync(notAttached, HttpStatusCode.NotFound, "quotation.project.comment_file_not_found");
        using var unknown = await SendAsync(setup.Reader, HttpMethod.Get, $"{url}/{Guid.CreateVersion7()}/download");
        await ProblemAsync(unknown, HttpStatusCode.NotFound, "quotation.project.comment_file_not_found");
    }

    [Fact]
    public async Task TheSameFileCannotBeInTwoComments()
    {
        var setup = await SetUpAsync();
        using var manager = setup.Manager;
        using var reader = setup.Reader;
        var quotation = await NewQuotationAsync(setup);
        var file = await UploadAsync(setup, setup.Reader, quotation.Id);
        using var first = await CommentAsync(setup.Reader, setup.TenantId, quotation.Id, "El acta.", [file]);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        using var again = await CommentAsync(setup.Reader, setup.TenantId, quotation.Id, "El acta otra vez.", [file]);

        // La traducción de IX_project_quotation_comment_files_file: el mismo código que un archivo ajeno, en FileIds.
        var problem = await ProblemAsync(again, HttpStatusCode.UnprocessableEntity, "quotation.project.comment_file_invalid");
        Assert.True(problem.GetProperty("errors").TryGetProperty("fileIds", out _), problem.GetRawText());
        Assert.Equal(1L, await CommentCountAsync(setup.Factory, quotation.Id));
    }

    [Fact]
    public async Task ARejectedOrPendingFileCannotBeAttached()
    {
        var setup = await SetUpAsync();
        using var manager = setup.Manager;
        using var reader = setup.Reader;
        var quotation = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{quotation.Id}/comments/attachments";
        // Pendiente: se abrió pero el PUT nunca llegó. Completarlo es el 422 de siempre, sin un 428 nuevo.
        using var openedPending = await OpenAsync(setup.Reader, setup.TenantId, quotation.Id, "acta.pdf", "application/pdf", 20);
        var pending = (await JsonOfAsync(openedPending, HttpStatusCode.Created)).GetProperty("fileId").GetGuid();
        using var completePending = await SendAsync(setup.Reader, HttpMethod.Post, $"{url}/{pending}/complete");
        await ProblemAsync(completePending, HttpStatusCode.UnprocessableEntity, "quotation.project.comment_file_invalid");
        // Rechazado: dice ser PDF y no lo es.
        using var openedRejected = await OpenAsync(setup.Reader, setup.TenantId, quotation.Id, "falso.pdf", "application/pdf", 4);
        var rejected = (await JsonOfAsync(openedRejected, HttpStatusCode.Created)).GetProperty("fileId").GetGuid();
        setup.Factory.ObjectStorage.Upload(await StagingKeyAsync(setup.Factory, rejected), "MZ\0\0"u8.ToArray());
        using var completeRejected = await SendAsync(setup.Reader, HttpMethod.Post, $"{url}/{rejected}/complete");
        Assert.Equal("rejected", (await JsonOfAsync(completeRejected, HttpStatusCode.OK)).GetProperty("status").GetString());

        foreach (var fileId in new[] { pending, rejected })
        {
            using var attach = await CommentAsync(setup.Reader, setup.TenantId, quotation.Id, "Con un archivo malo.", [fileId]);
            await ProblemAsync(attach, HttpStatusCode.UnprocessableEntity, "quotation.project.comment_file_invalid");
        }

        Assert.Equal(0L, await CommentCountAsync(setup.Factory, quotation.Id));
    }

    [Fact]
    public async Task ABadCommentOrDeclarationIsAValidationErrorOnItsField()
    {
        var setup = await SetUpAsync();
        using var manager = setup.Manager;
        using var reader = setup.Reader;
        var quotation = await NewQuotationAsync(setup);

        using var empty = await CommentAsync(setup.Reader, setup.TenantId, quotation.Id, "   ");
        var emptyProblem = await ProblemAsync(empty, HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.True(emptyProblem.GetProperty("errors").TryGetProperty("text", out _), emptyProblem.GetRawText());
        using var sixFiles = await CommentAsync(
            setup.Reader, setup.TenantId, quotation.Id, "Seis.", [.. Enumerable.Range(0, 6).Select(_ => Guid.CreateVersion7())]);
        var sixProblem = await ProblemAsync(sixFiles, HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.True(sixProblem.GetProperty("errors").TryGetProperty("fileIds", out _), sixProblem.GetRawText());
        using var exe = await OpenAsync(setup.Reader, setup.TenantId, quotation.Id, "virus.exe", "application/octet-stream", 100);
        var exeProblem = await ProblemAsync(exe, HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.True(exeProblem.GetProperty("errors").TryGetProperty("name", out _), exeProblem.GetRawText());
        Assert.Equal(0L, await CommentCountAsync(setup.Factory, quotation.Id));
    }

    // El hilo se escribe en cualquier estado, la anulada incluida; y una cotización estándar o de otra empresa no tiene hilo.
    [Fact]
    public async Task CommentsAreOpenInAnyStateAndClosedToAnotherTenantOrAStandardQuotation()
    {
        var setup = await SetUpAsync();
        using var manager = setup.Manager;
        using var reader = setup.Reader;
        var quotation = await NewQuotationAsync(setup);
        using var voided = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{QuotationsOf(setup.TenantId)}/{quotation.Id}/void", ifMatch: "1");
        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);

        using var onVoided = await CommentAsync(setup.Reader, setup.TenantId, quotation.Id, "Sigue el hilo.");
        Assert.Equal(HttpStatusCode.Created, onVoided.StatusCode);

        // Otra empresa: 403 y nunca 404.
        var (otherTenantId, _, otherClient) = await RegisterTenantAsync(setup.Factory, ProjectManagerPermissions);
        using var other = otherClient;
        await EnableModuleAsync(setup.Factory, otherTenantId, TenantModuleKeys.Projects);
        using var fromAnotherTenant = await SendAsync(
            otherClient, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{quotation.Id}/comments");
        await ProblemAsync(fromAnotherTenant, HttpStatusCode.Forbidden, "authorization.denied");

        // Una cotización estándar no es de plan: 404 en cada ruta del hilo.
        var standard = (await CreateQuotationAsync(setup.Manager, setup.TenantId, setup.ClientId)).Id;
        using var onStandard = await CommentAsync(setup.Reader, setup.TenantId, standard, "No es de plan.");
        await ProblemAsync(onStandard, HttpStatusCode.NotFound, "quotation.quotation.not_found");
        using var listStandard = await SendAsync(
            setup.Reader, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{standard}/comments");
        await ProblemAsync(listStandard, HttpStatusCode.NotFound, "quotation.quotation.not_found");
    }
}

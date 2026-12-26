using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Infrastructure.Persistence;
using static Modules.Quotations.IntegrationTests.ProjectPricingSupport;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Los topes de crear y duplicar cotizaciones de proyecto (spec 814), contra Postgres real: 30 por miembro en una hora y
/// 120 peticiones por minuto por IP.
/// </summary>
public sealed class ProjectQuotationCreationLimitApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private const string LimitCode = "quotation.project.creation_limit_reached";

    // Cada cliente llega con su propia IP: sin ella caería en la cubeta «unknown», que el host comparte con otras pruebas.
    private static HttpClient FromItsOwnIp(QepApiFactory factory, HttpClient signedIn)
    {
        var client = PublicProjectApprovalApiTests.PublicClient(factory);
        foreach (var header in signedIn.DefaultRequestHeaders)
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation(header.Key, header.Value);
        }

        signedIn.Dispose();
        return client;
    }

    private async Task<Setup> NewTenantAsync()
    {
        var setup = await ProjectPricingSupport.SetUpAsync(await sharedHost.StartTestAsync());
        return setup with
        {
            Manager = FromItsOwnIp(setup.Factory, setup.Manager),
            Estimator = FromItsOwnIp(setup.Factory, setup.Estimator),
        };
    }

    private static object CreateRequest(Setup setup) => new
    {
        clientId = setup.ClientId,
        name = "Portal de pacientes",
        clientRequest = "Un portal para agendar citas.",
        leadMemberId = setup.LeadId,
        estimatorMemberId = setup.EstimatorId,
    };

    private static Task<HttpResponseMessage> PostCreateAsync(Setup setup, HttpClient? client = null) =>
        SendAsync(client ?? setup.Manager, HttpMethod.Post, QuotationsOf(setup.TenantId), CreateRequest(setup));

    private static Task<HttpResponseMessage> PostDuplicateAsync(Setup setup, Guid quotationId, Guid clientRequestId) =>
        SendAsync(
            setup.Manager, HttpMethod.Post, $"{QuotationsOf(setup.TenantId)}/{quotationId}/duplicate",
            new { clientRequestId });

    private static async Task<ProjectQuotationDto> CreatedAsync(Setup setup, HttpClient? client = null)
    {
        using var response = await PostCreateAsync(setup, client);
        return await ReadAsync(response, HttpStatusCode.Created);
    }

    private static int SequenceOf(ProjectQuotationDto quotation) =>
        int.Parse(quotation.QuotationNumber[(quotation.QuotationNumber.LastIndexOf('-') + 1)..], CultureInfo.InvariantCulture);

    private static async Task AssertLimitedByMemberAsync(HttpResponseMessage response)
    {
        var problem = await ProblemAsync(response, HttpStatusCode.TooManyRequests, LimitCode);
        Assert.InRange(problem.GetProperty("retryAfterSeconds").GetInt32(), 1, 3600);
        Assert.NotNull(response.Headers.RetryAfter);
    }

    [Fact]
    public async Task CreatingAndDuplicatingShareThirtyPerHourAndMember()
    {
        var setup = await NewTenantAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var created = new List<ProjectQuotationDto>();
        for (var index = 0; index < 15; index++)
        {
            created.Add(await CreatedAsync(setup));
        }

        var original = created[0];
        var key = Guid.Empty;
        ProjectQuotationDto lastCopy = original;
        for (var index = 0; index < 15; index++)
        {
            key = Guid.CreateVersion7();
            using var response = await PostDuplicateAsync(setup, original.Id, key);
            lastCopy = await ReadAsync(response, HttpStatusCode.Created);
        }

        using var oneMore = await PostCreateAsync(setup);
        await AssertLimitedByMemberAsync(oneMore);
        using var oneMoreCopy = await PostDuplicateAsync(setup, original.Id, Guid.CreateVersion7());
        await AssertLimitedByMemberAsync(oneMoreCopy);

        using var retry = await PostDuplicateAsync(setup, original.Id, key);
        Assert.Equal(lastCopy.Id, (await ReadAsync(retry, HttpStatusCode.Created)).Id);

        var (_, otherUserId) = await SeedProjectMemberAsync(setup.Factory, setup.TenantId, "Gabriela Gestora");
        using var other = FromItsOwnIp(
            setup.Factory,
            CreateClient(setup.Factory, otherUserId.ToString(), setup.TenantId.ToString(), ProjectManagerPermissions));
        var theirs = await CreatedAsync(setup, other);
        Assert.Equal(SequenceOf(lastCopy) + 1, SequenceOf(theirs));

        await using (var scope = setup.Factory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
            await dbContext.Database.ExecuteSqlAsync(
                $"UPDATE quotations.quotations SET created_at = created_at - interval '1 hour' WHERE tenant_id = {setup.TenantId}",
                Ct);
        }

        await CreatedAsync(setup);
    }

    [Fact]
    public async Task OnlyProjectPlansCountAndVoidingDoesNotGiveTheSlotBack()
    {
        var setup = await NewTenantAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        for (var index = 0; index < 29; index++)
        {
            await CreatedAsync(setup);
        }

        await CreateQuotationAsync(setup.Manager, setup.TenantId, setup.ClientId);
        var thirtieth = await CreatedAsync(setup);

        using var voided = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{QuotationsOf(setup.TenantId)}/{thirtieth.Id}/void",
            ifMatch: thirtieth.Version.ToString(CultureInfo.InvariantCulture));
        await ReadAsync(voided, HttpStatusCode.OK);
        using var oneMore = await PostCreateAsync(setup);
        await AssertLimitedByMemberAsync(oneMore);
    }

    [Fact]
    public async Task TheIpLimiterAnswers429AndBothRoutesShareIt()
    {
        var factory = await sharedHost.StartTestAsync();
        using var visitor = PublicProjectApprovalApiTests.PublicClient(factory);
        using var other = PublicProjectApprovalApiTests.PublicClient(factory);
        var createUrl = QuotationsOf(Guid.CreateVersion7());
        var duplicateUrl = $"{createUrl}/{Guid.CreateVersion7()}/duplicate";

        // Sin sesión: el limitador corre antes de autenticar, así que un 401 es una petición que pasó.
        for (var attempt = 0; attempt < 120; attempt++)
        {
            using var allowed = await SendAsync(
                visitor, HttpMethod.Post, attempt % 2 == 0 ? createUrl : duplicateUrl, new { });
            Assert.Equal(HttpStatusCode.Unauthorized, allowed.StatusCode);
        }

        foreach (var url in new[] { createUrl, duplicateUrl })
        {
            using var limited = await SendAsync(visitor, HttpMethod.Post, url, new { });
            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
            Assert.Empty(await limited.Content.ReadAsStringAsync(Ct));
            Assert.Null(limited.Headers.RetryAfter);
        }

        using var otherIp = await SendAsync(other, HttpMethod.Post, createUrl, new { });
        Assert.Equal(HttpStatusCode.Unauthorized, otherIp.StatusCode);
    }

    [Fact]
    public async Task TwoAtOnceOnTheLastSlotLeaveOne()
    {
        var setup = await NewTenantAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        for (var index = 0; index < 29; index++)
        {
            await CreatedAsync(setup);
        }

        var responses = await Task.WhenAll(PostCreateAsync(setup), PostCreateAsync(setup));

        using var first = responses[0];
        using var second = responses[1];
        Assert.Equal(
            [HttpStatusCode.Created, HttpStatusCode.TooManyRequests],
            responses.Select(response => response.StatusCode).Order());
    }
}

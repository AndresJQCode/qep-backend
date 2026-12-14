using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Storage.Application;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// Spec 2026-12-14 (incapacidades y licencias): Storage pregunta a <see cref="ILeaveAttachmentReferences"/> qué Soportes siguen nombrados
/// antes de purgarlos. Resuelve el adaptador del host real y lo corre contra el esquema migrado. Si no respondiera, el barrido purgaría el
/// soporte de una Solicitud viva: no hay forma de recuperarlo.
/// </summary>
public sealed class PayrollLeaveAttachmentReferencesTests : IClassFixture<PayrollApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public PayrollLeaveAttachmentReferencesTests(PayrollApiFixture fixture) => _fixture = fixture;

    [Fact]
    public void TheHostResolvesTheBootstrapperAdapter()
    {
        using var scope = _fixture.Factory.Services.CreateScope();

        var references = scope.ServiceProvider.GetRequiredService<ILeaveAttachmentReferences>();

        Assert.Equal("Bootstrapper.LeaveAttachmentReferences", references.GetType().FullName);
    }

    [Fact]
    public async Task ANamedAttachmentIsReferencedAndAForeignOrLooseOneIsNot()
    {
        using var scene = await NewLeaveSceneAsync(_fixture);
        var fileId = _fixture.Attachments.Seed(Guid.Parse(scene.Tenant.IdText), scene.EmployeeId, ThirteenthOfDecember);
        var reported = await scene.Employee.PostAsJsonAsync(
            scene.Url, new { type = "GeneralIllness", startDate = "2026-12-14", endDate = "2026-12-16", fileId }, Ct);
        Assert.True(reported.StatusCode == HttpStatusCode.Created, await BodyAsync(reported));
        var loose = Guid.CreateVersion7();

        using var scope = _fixture.Factory.Services.CreateScope();
        var references = scope.ServiceProvider.GetRequiredService<ILeaveAttachmentReferences>();

        var found = await references.FindReferencedAsync(Guid.Parse(scene.Tenant.IdText), [fileId, loose], Ct);
        var foreign = await references.FindReferencedAsync(Guid.NewGuid(), [fileId], Ct);

        Assert.Equal([fileId], found);
        Assert.Empty(foreign);
    }
}

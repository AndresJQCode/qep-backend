using Modules.Projects.Application;
using Modules.Quotations.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-22, tarjeta 638: Proyectos reconoce el anticipo por el nombre del disparador del hito (<c>Approval</c>), porque no
/// referencia a Quotations y el disparador le llega como texto. Si el enum de Quotations renombra ese valor, el anticipo dejaría de
/// reconocerse en silencio y ninguna historia se bloquearía.
/// </summary>
public sealed class ProjectAdvanceTriggerParityTests
{
    [Fact]
    public void TheAdvanceTriggerIsTheApprovalOneOfTheQuotation()
    {
        Assert.Equal("Approval", ProjectMilestoneTrigger.Approval.ToString());
        Assert.Equal(ProjectsBillingPlan.ApprovalTrigger, ProjectMilestoneTrigger.Approval.ToString());
    }
}

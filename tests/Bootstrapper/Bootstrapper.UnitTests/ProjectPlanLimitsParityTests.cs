using Modules.Projects.Domain;
using Modules.Quotations.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-15 §2: la pantalla copia una plantilla de alcance (Projects) a la cotización (Quotations), que no se ven entre sí.
/// Los topes que comparten nombre repiten el valor; si uno cambia solo, una plantilla válida dejaría de caber en la cotización.
/// </summary>
public sealed class ProjectPlanLimitsParityTests
{
    [Fact]
    public void TheSharedLimitsMatchTheScopeTemplateOnes()
    {
        Assert.Equal(ScopeTemplateLimits.Phases, ProjectPlanLimits.Phases);
        Assert.Equal(ScopeTemplateLimits.Items, ProjectPlanLimits.Items);
        Assert.Equal(ScopeTemplateLimits.PhaseNameMaxLength, ProjectPlanLimits.PhaseNameMaxLength);
        Assert.Equal(ScopeTemplateLimits.ItemTextMaxLength, ProjectPlanLimits.ItemTextMaxLength);
        Assert.Equal(ScopeTemplateLimits.ItemDetailMaxLength, ProjectPlanLimits.ItemDetailMaxLength);
        Assert.Equal(ScopeTemplateLimits.NotesMaxLength, ProjectPlanLimits.NotesMaxLength);
        Assert.Equal(ScopeTemplateLimits.MaxHours, ProjectPlanLimits.MaxHours);
        Assert.Equal(ScopeTemplateLimits.MinPhaseBusinessDays, ProjectPlanLimits.MinPhaseBusinessDays);
        Assert.Equal(ScopeTemplateLimits.MaxPhaseBusinessDays, ProjectPlanLimits.MaxPhaseBusinessDays);
    }
}

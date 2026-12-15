using Modules.Projects.Application;
using Modules.Quotations.Application;
using Modules.Reporting.Application;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-15 §2: Quotations no referencia Projects, así que repite los literales de <c>projects.read</c> y
/// <c>projects.manage</c> en <see cref="QuotationsPermissions"/>. La constante, la definición y la política son las de
/// <see cref="ProjectsPermissions"/>: si Projects renombra uno, la política de la ruta deja de existir y el síntoma es 500, no 403.
/// Este proyecto ve los dos.
/// </summary>
public sealed class ProjectsPermissionsParityTests
{
    [Fact]
    public void QuotationsRepeatsTheProjectsLiterals()
    {
        Assert.Equal(ProjectsPermissions.Read, QuotationsPermissions.ProjectRead);
        Assert.Equal(ProjectsPermissions.Manage, QuotationsPermissions.ProjectManage);
    }

    [Fact]
    public void ReportingRepeatsTheProjectsManageLiteral() =>
        Assert.Equal(ProjectsPermissions.Manage, ReportingPermissions.ProjectManage);
}

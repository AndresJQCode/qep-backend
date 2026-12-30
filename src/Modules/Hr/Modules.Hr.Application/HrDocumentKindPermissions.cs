namespace Modules.Hr.Application;

/// <summary>
/// Los permisos que exige descargar un PDF de cada <see cref="HrDocumentKind"/>. El examen médico pide lo mismo que
/// <c>MedicalExamWrites.AuthorizeReadAsync</c>. Un tipo nuevo sin caso falla (nunca devuelve un conjunto vacío): un acceso abierto por
/// omisión sería peor que un error.
/// </summary>
internal static class HrDocumentKindPermissions
{
    public static string[] For(HrDocumentKind kind) => kind switch
    {
        HrDocumentKind.Contract => [HrPermissions.ContractRead],
        HrDocumentKind.MedicalExam => [HrPermissions.EmployeeRead, HrPermissions.MedicalRead],
        HrDocumentKind.Resume => [HrPermissions.EmployeeRead],
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "The document kind has no permissions declared."),
    };
}

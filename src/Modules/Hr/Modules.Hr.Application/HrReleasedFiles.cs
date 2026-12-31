using Modules.Hr.Domain;

namespace Modules.Hr.Application;

/// <summary>
/// Spec 2026-11-28: qué PDF suelta cada camino de Hr. Sólo calcula los ids; no borra nada. Quien llama los avisa con
/// <see cref="HrDocumentReleasesExtensions.PublishIfAny"/> en el mismo <c>SaveChanges</c> del cambio, y Storage decide si el archivo se
/// purga (<c>IHrDocumentReferences</c>): uno que otro registro todavía nombra no se toca.
/// </summary>
public static class HrReleasedFiles
{
    /// <summary>El PDF anterior de un registro que se reemplaza o se quita. Nada si no había uno o si el nuevo es el mismo.</summary>
    public static IReadOnlyList<Guid> Replaced(Guid? before, Guid? after) =>
        before is { } previous && previous != after ? [previous] : [];

    /// <summary>El certificado de un examen que se borra, si lo tenía.</summary>
    public static IReadOnlyList<Guid> OfExam(MedicalExam exam) =>
        exam.DocumentFileId is { } fileId ? [fileId] : [];

    /// <summary>
    /// Todos los PDF de un empleado que se elimina: su hoja de vida, el de su contrato, los de sus registros y los de sus exámenes (que
    /// caen en cascada).
    /// </summary>
    public static IReadOnlyList<Guid> OfEmployee(Employee employee, IEnumerable<MedicalExam> exams)
    {
        var contracts = employee.Contracts;
        return
        [
            .. contracts.Select(contract => contract.DocumentFileId)
                .Concat(contracts.SelectMany(contract => contract.Salaries).Select(salary => salary.DocumentFileId))
                .Concat(contracts.SelectMany(contract => contract.Assignments).Select(assignment => assignment.DocumentFileId))
                .Concat(contracts.SelectMany(contract => contract.Renewals).Select(renewal => renewal.DocumentFileId))
                .Concat(exams.Select(exam => exam.DocumentFileId))
                .Append(employee.ResumeFileId)
                .OfType<Guid>()
                .Distinct(),
        ];
    }
}

public static class HrDocumentReleasesExtensions
{
    /// <summary>Publica el aviso sólo si hay algo que soltar: un camino que no suelta nada no escribe en el outbox.</summary>
    public static void PublishIfAny(
        this IHrDocumentReleases releases, Guid tenantId, IReadOnlyCollection<Guid> fileIds, DateTimeOffset occurredAt)
    {
        if (fileIds.Count > 0)
        {
            releases.Publish(tenantId, fileIds, occurredAt);
        }
    }
}

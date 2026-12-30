namespace Modules.Hr.Application;

/// <summary>
/// De qué tipo es un PDF de Hr según el registro que lo nombra, y por tanto qué permisos exige descargarlo. <c>Contract</c>: contrato,
/// registro de salario, de cargo y lugar y prórroga (los cuatro se muestran con <c>hr.contract.read</c>). <c>MedicalExam</c>: el
/// certificado de un examen médico (datos de salud). <c>Resume</c>: la hoja de vida de la ficha del empleado.
/// </summary>
public enum HrDocumentKind
{
    Contract,
    MedicalExam,
    Resume,
}

/// <summary>
/// Spec 2026-11-26 («PDF del registro eliminado», «Referencias»): qué PDF nombra todavía Hr. La respuesta es el subconjunto de
/// <paramref name="fileIds"/> que un registro de <paramref name="tenantId"/> nombra: el <c>document_file_id</c> de contratos, registros de
/// salario, registros de cargo y lugar, prórrogas y exámenes médicos, y el <c>resume_file_id</c> de empleados; un id que use otro tenant no cuenta. Lo usa el adaptador de Bootstrapper que le
/// responde a Storage antes de purgar: una tabla que faltara acá dejaría purgar un documento laboral vivo, sin forma de recuperarlo.
/// </summary>
public interface IHrDocumentUsage
{
    Task<IReadOnlySet<Guid>> FindUsedAsync(Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken);

    /// <summary>
    /// De qué tipo son los registros de <paramref name="tenantId"/> que nombran <paramref name="fileId"/> (las mismas seis tablas de
    /// <see cref="FindUsedAsync"/>): vacío si ninguno lo nombra. Decide qué permisos exige firmar su descarga; una tabla nueva con
    /// un PDF declara su tipo acá.
    /// </summary>
    Task<IReadOnlySet<HrDocumentKind>> FindKindsAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken);
}

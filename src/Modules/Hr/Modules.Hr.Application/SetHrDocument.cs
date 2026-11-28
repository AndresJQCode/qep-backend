using BuildingBlocks.Application;
using Modules.Hr.Domain;

namespace Modules.Hr.Application;

/// <summary>A qué se adjunta el PDF: el contrato o uno de sus tres registros.</summary>
public enum HrDocumentTarget
{
    Contract,
    Salary,
    Assignment,
    Renewal,
}

/// <param name="RecordId">El salario, el cargo y lugar o la prórroga; nulo cuando el destino es el contrato.</param>
/// <param name="FileId">El PDF ya subido; <c>null</c> lo quita.</param>
public sealed record SetHrDocumentCommand(
    Guid TenantId, Guid EmployeeId, Guid ContractId, HrDocumentTarget Target, Guid? RecordId, Guid? FileId)
    : ICommand<EmployeeDetailDto>;

/// <summary>
/// Adjunta (o quita) el PDF de un contrato o de un registro. Se puede en cualquier estado del contrato: el PDF firmado puede llegar
/// después. Un archivo inexistente, ajeno o rechazado es 422 y no escribe nada.
/// </summary>
public sealed class SetHrDocumentHandler(ContractWrites writes, IHrDocumentStore documents, IHrDocumentReleases documentReleases)
    : ICommandHandler<SetHrDocumentCommand, EmployeeDetailDto>
{
    public async Task<EmployeeDetailDto> HandleAsync(SetHrDocumentCommand command, CancellationToken cancellationToken)
    {
        await writes.AuthorizeAsync(command.TenantId, cancellationToken);

        var employee = await writes.LoadEmployeeAsync(command.TenantId, command.EmployeeId, cancellationToken);
        var contract = ContractRules.FindContract(employee, command.ContractId);
        var (target, before, beforeFileId) = command.Target switch
        {
            HrDocumentTarget.Contract => ("contract", contract.DocumentFileName, contract.DocumentFileId),
            HrDocumentTarget.Salary => SalaryOf(ContractRules.FindSalary(contract, RecordOf(command))),
            HrDocumentTarget.Assignment => AssignmentOf(ContractRules.FindAssignment(contract, RecordOf(command))),
            _ => RenewalOf(ContractRules.FindRenewal(contract, RecordOf(command))),
        };

        var document = await HrDocumentAttachment.ResolveAsync(documents, command.TenantId, command.FileId, cancellationToken);
        var calendar = await writes.CalendarAsync(command.TenantId, cancellationToken);
        ContractRules.Run(() =>
        {
            switch (command.Target)
            {
                case HrDocumentTarget.Contract:
                    employee.SetContractDocument(contract.Id, document, calendar.UtcNow);
                    break;
                case HrDocumentTarget.Salary:
                    employee.SetSalaryDocument(contract.Id, new SalaryRecordId(command.RecordId!.Value), document, calendar.UtcNow);
                    break;
                case HrDocumentTarget.Assignment:
                    employee.SetAssignmentDocument(contract.Id, new AssignmentRecordId(command.RecordId!.Value), document, calendar.UtcNow);
                    break;
                default:
                    employee.SetRenewalDocument(contract.Id, new ContractRenewalId(command.RecordId!.Value), document, calendar.UtcNow);
                    break;
            }
        });

        // El PDF anterior se avisa a Storage en el mismo SaveChanges: él decide si algún otro registro todavía lo nombra.
        documentReleases.PublishIfAny(command.TenantId, HrReleasedFiles.Replaced(beforeFileId, document?.FileId), calendar.UtcNow);

        return await writes.CommitAsync(
            command.TenantId,
            employee,
            HrActivityAction.DocumentAttached,
            HrActivityCategory.Contract,
            contract.Id.Value,
            ActivityChanges.DocumentAttached(target, before, document?.FileName),
            HrAuditActions.ContractDocumentUpdated,
            HrAuditActions.Resources.Contract,
            contract.Id.Value,
            calendar,
            cancellationToken);
    }

    private static (string, string?, Guid?) SalaryOf(SalaryRecord record) => ("salary", record.DocumentFileName, record.DocumentFileId);

    private static (string, string?, Guid?) AssignmentOf(AssignmentRecord record) =>
        ("assignment", record.DocumentFileName, record.DocumentFileId);

    private static (string, string?, Guid?) RenewalOf(ContractRenewal record) => ("renewal", record.DocumentFileName, record.DocumentFileId);

    private static Guid RecordOf(SetHrDocumentCommand command) =>
        command.RecordId ?? throw new InvalidOperationException($"A {command.Target} document needs the record id.");
}

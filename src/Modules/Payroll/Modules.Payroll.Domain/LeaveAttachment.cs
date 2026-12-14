namespace Modules.Payroll.Domain;

/// <summary>El Soporte de la incapacidad guardado: el id de Storage y el nombre que Storage verificó (no el declarado).</summary>
public sealed record LeaveAttachment
{
    public LeaveAttachment(Guid fileId, string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > LeaveRequest.MaxAttachmentFileNameLength)
        {
            throw new ArgumentException(
                $"The attachment name is required and goes up to {LeaveRequest.MaxAttachmentFileNameLength} characters.",
                nameof(fileName));
        }

        FileId = fileId;
        FileName = fileName;
    }

    public Guid FileId { get; }

    public string FileName { get; }
}

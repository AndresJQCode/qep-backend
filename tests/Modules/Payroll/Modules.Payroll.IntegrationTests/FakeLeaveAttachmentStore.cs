using System.Collections.Concurrent;
using Modules.Payroll.Application;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// El puerto del Soporte de la incapacidad en memoria (calco de <c>FakeHrDocumentStore</c>): las pruebas de Payroll no dependen de Storage
/// ni de R2. Un id no sembrado, o sembrado para otro tenant o empleado, completa como <see cref="LeaveAttachmentState.NotFound"/>; la URL de
/// descarga es <c>https://files.test/{fileId}</c>.
/// </summary>
internal sealed class FakeLeaveAttachmentStore : ILeaveAttachmentStore
{
    private sealed record Seeded(Guid TenantId, Guid EmployeeId, LeaveAttachmentState State, string FileName, DateTimeOffset UploadedAt);

    private readonly ConcurrentDictionary<Guid, Seeded> _files = new();

    /// <summary>Cada sesión que se abrió: lo que el caso de uso rechaza sin llamar al puerto no queda acá.</summary>
    public ConcurrentQueue<(Guid TenantId, Guid EmployeeId, string FileName, string MimeType, long SizeBytes)> Opens { get; } = new();

    /// <summary>Deja un archivo del empleado en el estado que tendría al completar la subida.</summary>
    public Guid Seed(
        Guid tenantId, Guid employeeId, DateTimeOffset uploadedAt, string fileName = "incapacidad-eps.pdf",
        LeaveAttachmentState state = LeaveAttachmentState.Available)
    {
        var fileId = Guid.CreateVersion7();
        _files[fileId] = new Seeded(tenantId, employeeId, state, fileName, uploadedAt);
        return fileId;
    }

    /// <summary>Lo deja de tener disponible, como un archivo purgado.</summary>
    public void Forget(Guid fileId) => _files.TryRemove(fileId, out _);

    public Task<LeaveAttachmentUploadSession> OpenUploadAsync(
        Guid tenantId, Guid employeeId, string fileName, string mimeType, long sizeBytes, CancellationToken cancellationToken)
    {
        Opens.Enqueue((tenantId, employeeId, fileName, mimeType, sizeBytes));
        var fileId = Guid.CreateVersion7();
        return Task.FromResult(new LeaveAttachmentUploadSession(
            fileId,
            new Uri($"https://r2.test/staging/{fileId:N}"),
            new Dictionary<string, string>(StringComparer.Ordinal) { ["Content-Type"] = mimeType, ["If-None-Match"] = "*" }));
    }

    public Task<LeaveAttachmentFile> CompleteAsync(Guid tenantId, Guid employeeId, Guid fileId, CancellationToken cancellationToken)
    {
        var file = Find(tenantId, employeeId, fileId);
        return Task.FromResult(file is null
            ? new LeaveAttachmentFile(LeaveAttachmentState.NotFound, null, null)
            : file.State is LeaveAttachmentState.Available
                ? new LeaveAttachmentFile(file.State, file.FileName, file.UploadedAt)
                : new LeaveAttachmentFile(file.State, null, null));
    }

    public Task<Uri?> CreateDownloadUrlAsync(Guid tenantId, Guid employeeId, Guid fileId, CancellationToken cancellationToken) =>
        Task.FromResult<Uri?>(Find(tenantId, employeeId, fileId) is { State: LeaveAttachmentState.Available }
            ? new Uri($"https://files.test/{fileId}")
            : null);

    private Seeded? Find(Guid tenantId, Guid employeeId, Guid fileId) =>
        _files.TryGetValue(fileId, out var file) && file.TenantId == tenantId && file.EmployeeId == employeeId ? file : null;
}

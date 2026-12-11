using AulaVirtual.Modules.Exams.Domain.Assignments;
using AulaVirtual.SharedKernel.Application.Storage;

namespace AulaVirtual.Modules.Exams.Application.Assignments;

// A student's file for an assignment (SCRUM-65), in private storage. The browser uploads straight to storage with a
// short-lived grant, so the file never passes through the API; downloads are signed links that expire, handed out only
// after the caller has been authorized. The student is part of the object key: a file id from another student's grant
// simply does not exist under this student's key.
//
// Signing is a local computation (no network call), so signing every file of a delivery stays cheap.
public sealed class AssignmentFiles(IFileStorage? storage)
{
    public static readonly TimeSpan UploadWindow = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan DownloadWindow = TimeSpan.FromMinutes(15);

    public bool Available => storage is not null;

    public static string Key(Guid assignmentId, Guid studentUserId, Guid fileId) =>
        FileObjectKeys.AssignmentSubmission(assignmentId, studentUserId, fileId);

    public async Task<UploadGrantView> GrantUploadAsync(Guid assignmentId, Guid studentUserId, string contentType, long size,
        CancellationToken cancellationToken)
    {
        var fileId = Guid.NewGuid();
        var grant = await Require().CreateDirectUploadAsync(new DirectUploadRequest(Key(assignmentId, studentUserId, fileId),
            FileVisibility.Private, contentType.Trim(), size, UploadWindow), cancellationToken);
        return new UploadGrantView(fileId, grant.Url.AbsoluteUri, grant.Method, grant.Headers, grant.ExpiresAt, AssignmentRules.MaxFileBytes);
    }

    /// <summary>What storage holds for an uploaded file, or null when nothing was uploaded under that id.</summary>
    public Task<FileObjectInfo?> FindAsync(Guid assignmentId, Guid studentUserId, Guid fileId, CancellationToken cancellationToken) =>
        Require().GetInfoAsync(Key(assignmentId, studentUserId, fileId), FileVisibility.Private, cancellationToken);

    /// <summary>Best effort: a file left behind costs storage, never correctness.</summary>
    public async Task DeleteAsync(Guid assignmentId, Guid studentUserId, Guid fileId, CancellationToken cancellationToken)
    {
        if (storage is null) return;
        try
        {
            await storage.DeleteAsync(Key(assignmentId, studentUserId, fileId), FileVisibility.Private, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Nothing to do: the object is orphaned, not wrong.
        }
    }

    /// <summary>A signed download link for a delivered file (null when storage is unavailable).</summary>
    public async Task<string?> SignAsync(Guid assignmentId, Guid studentUserId, Guid fileId, CancellationToken cancellationToken) =>
        storage is null
            ? null
            : (await storage.GetPrivateDownloadUrlAsync(Key(assignmentId, studentUserId, fileId), DownloadWindow, cancellationToken)).AbsoluteUri;

    private IFileStorage Require() =>
        storage ?? throw new InvalidOperationException("File storage is not configured.");
}

using VyshBuild.Contracts;

namespace VyshBuild.StoringService;

public sealed record Submission(SubmissionMetadataDto Metadata, string StoragePath, string? IdempotencyKey);

public sealed record NewSubmission(string StudentName, string AssignmentId, string FileName, string ContentType,
    string? IdempotencyKey);

public interface ISubmissionRepository
{
    Task<Submission?> FindAsync(Guid id, CancellationToken ct);
    Task<Submission?> FindByKeyAsync(string key, CancellationToken ct);
    Task<Submission> SaveAsync(Submission submission, CancellationToken ct);
}

public interface IArtifactStorage
{
    Task<(string Path, string Hash, long Size)> SaveAsync(Guid id, Stream source, CancellationToken ct);
    Stream Open(string path);
    void Delete(string path);
}

internal sealed class SubmissionCommitException(Exception inner) : Exception("The metadata commit was not confirmed.", inner);

public sealed class SubmissionService(ISubmissionRepository submissions, IArtifactStorage artifacts, TimeProvider clock)
{
    public async Task<SubmissionMetadataDto> SaveAsync(NewSubmission request, Stream file, CancellationToken ct)
    {
        if (request.IdempotencyKey is string key && await submissions.FindByKeyAsync(key, ct) is { } existing)
        {
            return existing.Metadata;
        }

        Guid id = Guid.NewGuid();
        var (path, hash, size) = await artifacts.SaveAsync(id, file, ct);
        var metadata = new SubmissionMetadataDto(id, request.StudentName, request.AssignmentId, 0,
            request.FileName, request.ContentType, size, hash, clock.GetUtcNow());

        bool keepArtifact = false;
        try
        {
            Submission saved = await submissions.SaveAsync(new Submission(metadata, path, request.IdempotencyKey), ct);
            keepArtifact = saved.Metadata.Id == id;
            return saved.Metadata;
        }
        catch (SubmissionCommitException)
        {
            // A lost commit reply does not prove that the row was rolled back.
            keepArtifact = true;
            throw;
        }
        finally
        {
            if (!keepArtifact)
            {
                artifacts.Delete(path);
            }
        }
    }

    public async Task<SubmissionMetadataDto?> FindAsync(Guid id, CancellationToken ct) =>
        (await submissions.FindAsync(id, ct))?.Metadata;

    public async Task<Stream?> OpenAsync(Guid id, CancellationToken ct) =>
        await submissions.FindAsync(id, ct) is { } submission ? artifacts.Open(submission.StoragePath) : null;
}

using Moq;
using VyshBuild.Contracts;
using VyshBuild.StoringService;

namespace VyshBuild.UnitTests;

public sealed class SubmissionServiceTests
{
    private readonly Mock<ISubmissionRepository> _submissions = new(MockBehavior.Strict);
    private readonly Mock<IArtifactStorage> _artifacts = new(MockBehavior.Strict);
    private readonly NewSubmission _request = new("Ada", "hw3", "main.py", "application/octet-stream", "same-key");

    [Fact]
    public async Task ReplayReturnsSameSubmissionWithoutWritingAnotherFile()
    {
        SubmissionMetadataDto existing = TestData.Submission();
        _submissions.Setup(x => x.FindByKeyAsync("same-key", CancellationToken.None))
            .ReturnsAsync(new Submission(existing, $"{existing.Id}.bin", "same-key"));

        SubmissionMetadataDto result = await CreateService().SaveAsync(_request, Stream.Null, CancellationToken.None);

        Assert.Same(existing, result);
        _artifacts.VerifyNoOtherCalls();
        _submissions.Verify(x => x.SaveAsync(It.IsAny<Submission>(), CancellationToken.None), Times.Never);
    }

    [Fact]
    public async Task EmptyArtifactIsSavedWithStoredHashAndAttempt()
    {
        const string hash = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
        PrepareWrite(hash, 0);
        _submissions.Setup(x => x.SaveAsync(It.IsAny<Submission>(), CancellationToken.None))
            .ReturnsAsync((Submission item, CancellationToken _) => item with { Metadata = item.Metadata with { AttemptNumber = 2 } });

        SubmissionMetadataDto result = await CreateService().SaveAsync(_request, Stream.Null, CancellationToken.None);

        Assert.Equal(0, result.FileSizeBytes);
        Assert.Equal(hash, result.Sha256Hash);
        Assert.Equal(2, result.AttemptNumber);
        _artifacts.Verify(x => x.Delete(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task DuplicateWonByAnotherRequestDropsTheUnusedArtifact()
    {
        SubmissionMetadataDto existing = TestData.Submission();
        string? unusedPath = null;
        PrepareWrite(existing.Sha256Hash, existing.FileSizeBytes);
        _submissions.Setup(x => x.SaveAsync(It.IsAny<Submission>(), CancellationToken.None))
            .ReturnsAsync((Submission item, CancellationToken _) =>
            {
                unusedPath = item.StoragePath;
                return new Submission(existing, $"{existing.Id}.bin", "same-key");
            });
        _artifacts.Setup(x => x.Delete(It.IsAny<string>()));

        SubmissionMetadataDto result = await CreateService().SaveAsync(_request, Stream.Null, CancellationToken.None);

        Assert.Same(existing, result);
        Assert.NotEqual($"{existing.Id}.bin", unusedPath);
        _artifacts.Verify(x => x.Delete(unusedPath!), Times.Once);
    }

    [Fact]
    public async Task FailedMetadataSaveDeletesTheNewArtifact()
    {
        PrepareWrite(new string('a', 64), 5);
        _submissions.Setup(x => x.SaveAsync(It.IsAny<Submission>(), CancellationToken.None)).ThrowsAsync(new IOException());
        _artifacts.Setup(x => x.Delete(It.IsAny<string>()));

        await Assert.ThrowsAsync<IOException>(() => CreateService().SaveAsync(_request, Stream.Null, CancellationToken.None));

        _artifacts.Verify(x => x.Delete(It.IsAny<string>()), Times.Once);
    }

    private void PrepareWrite(string hash, long size)
    {
        _submissions.Setup(x => x.FindByKeyAsync("same-key", CancellationToken.None)).ReturnsAsync((Submission?)null);
        _artifacts.Setup(x => x.SaveAsync(It.IsAny<Guid>(), Stream.Null, CancellationToken.None))
            .ReturnsAsync((Guid id, Stream _, CancellationToken _) => ($"{id}.bin", hash, size));
    }

    private SubmissionService CreateService() => new(_submissions.Object, _artifacts.Object, TimeProvider.System);
}

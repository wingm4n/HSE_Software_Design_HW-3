using Microsoft.AspNetCore.Http;
using Moq;
using VyshBuild.Contracts;
using VyshBuild.Gateway;
using VyshBuild.Shared;

namespace VyshBuild.UnitTests;

public sealed class GatewayServiceTests
{
    private readonly Mock<IStoringServiceClient> _store = new(MockBehavior.Strict);
    private readonly Mock<IAnalysisServiceClient> _analysis = new(MockBehavior.Strict);
    private readonly SubmissionUpload _upload = new("Ada", "hw3", Mock.Of<IFormFile>(), "demo-key");

    [Fact]
    public async Task StoreConnectionFailureReturns503WithoutCallingAnalysis()
    {
        _store.Setup(x => x.SaveAsync(_upload, CancellationToken.None)).ThrowsAsync(new HttpRequestException());

        ApiException error = await Assert.ThrowsAsync<ApiException>(() => CreateService().SubmitAsync(_upload, CancellationToken.None));

        Assert.Equal(503, error.Status);
        Assert.Equal("File Storing Service Unavailable", error.Title);
        Assert.Null(error.SubmissionId);
        _analysis.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AnalysisTimeoutReturns503WithSavedSubmissionId()
    {
        SubmissionMetadataDto submission = TestData.Submission();
        _store.Setup(x => x.SaveAsync(_upload, CancellationToken.None)).ReturnsAsync(submission);
        _analysis.Setup(x => x.AnalyzeAsync(TestData.AnalyzeRequest(submission), CancellationToken.None))
            .ThrowsAsync(new TaskCanceledException());

        ApiException error = await Assert.ThrowsAsync<ApiException>(() => CreateService().SubmitAsync(_upload, CancellationToken.None));

        Assert.Equal(503, error.Status);
        Assert.Equal("File Analysis Service Unavailable", error.Title);
        Assert.Equal(submission.Id, error.SubmissionId);
    }

    [Fact]
    public async Task StoreFailureDuringAnalysisPreservesSpecificExplanationAndSubmissionId()
    {
        SubmissionMetadataDto submission = TestData.Submission();
        const string detail = "Artifact download failed: File Storing Service became unreachable during analysis";
        _store.Setup(x => x.SaveAsync(_upload, CancellationToken.None)).ReturnsAsync(submission);
        _analysis.Setup(x => x.AnalyzeAsync(TestData.AnalyzeRequest(submission), CancellationToken.None))
            .ThrowsAsync(new ApiException(503, "File Storing Service Unavailable", detail));

        ApiException error = await Assert.ThrowsAsync<ApiException>(() => CreateService().SubmitAsync(_upload, CancellationToken.None));

        Assert.Equal(503, error.Status);
        Assert.Equal(detail, error.Message);
        Assert.Equal(submission.Id, error.SubmissionId);
    }

    [Fact]
    public async Task ReanalysisReturnsCardWithoutUploadingAgain()
    {
        SubmissionMetadataDto submission = TestData.Submission();
        BuildReportDto report = TestData.Report(submission, false);
        _store.Setup(x => x.FindAsync(submission.Id, CancellationToken.None)).ReturnsAsync(submission);
        _analysis.Setup(x => x.AnalyzeAsync(TestData.AnalyzeRequest(submission), CancellationToken.None)).ReturnsAsync(report);

        SubmissionResultDto result = await CreateService().ReanalyzeAsync(submission.Id, CancellationToken.None);

        Assert.Equal(submission, result.Submission);
        Assert.Equal(report, result.BuildReport);
        Assert.Equal($"/ui/reports/{report.Id}", result.CardUrl);
        _store.Verify(x => x.SaveAsync(It.IsAny<SubmissionUpload>(), CancellationToken.None), Times.Never);
    }

    [Fact]
    public async Task StoredSubmissionWithoutReportIsStillVisible()
    {
        SubmissionMetadataDto submission = TestData.Submission();
        _store.Setup(x => x.FindAsync(submission.Id, CancellationToken.None)).ReturnsAsync(submission);
        _analysis.Setup(x => x.FindBySubmissionAsync(submission.Id, CancellationToken.None)).ReturnsAsync((BuildReportDto?)null);

        SubmissionResultDto result = await CreateService().FindSubmissionAsync(submission.Id, CancellationToken.None);

        Assert.Equal(submission, result.Submission);
        Assert.Null(result.BuildReport);
        Assert.Null(result.CardUrl);
    }

    private GatewayService CreateService() => new(_store.Object, _analysis.Object);
}

using Moq;
using VyshBuild.AnalysisService;
using VyshBuild.Contracts;

namespace VyshBuild.UnitTests;

public sealed class ReportServiceTests
{
    private readonly Mock<IBuildReportRepository> _reports = new(MockBehavior.Strict);
    private readonly Mock<ISubmissionFileClient> _files = new(MockBehavior.Strict);

    [Fact]
    public async Task ExistingReportDoesNotDownloadOrSaveAgain()
    {
        SubmissionMetadataDto submission = TestData.Submission();
        BuildReportDto existing = TestData.Report(submission, true);
        _reports.Setup(x => x.FindBySubmissionAsync(submission.Id, CancellationToken.None)).ReturnsAsync(existing);

        var (report, created) = await CreateService().AnalyzeAsync(TestData.AnalyzeRequest(submission), CancellationToken.None);

        Assert.False(created);
        Assert.Same(existing, report);
        _files.VerifyNoOtherCalls();
        _reports.Verify(x => x.SaveAsync(It.IsAny<BuildReportDto>(), CancellationToken.None), Times.Never);
    }

    [Fact]
    public async Task NewReportIsSavedAfterDownloadAndChecking()
    {
        SubmissionMetadataDto submission = TestData.Submission(attempt: 3);
        AnalyzeSubmissionRequestDto request = TestData.AnalyzeRequest(submission);
        _reports.Setup(x => x.FindBySubmissionAsync(submission.Id, CancellationToken.None)).ReturnsAsync((BuildReportDto?)null);
        _files.Setup(x => x.DownloadAsync(submission.Id, CancellationToken.None)).ReturnsAsync("print(1)"u8.ToArray());
        _reports.Setup(x => x.SaveAsync(It.IsAny<BuildReportDto>(), CancellationToken.None))
            .ReturnsAsync((BuildReportDto report, CancellationToken _) => (report, true));

        var (report, created) = await CreateService().AnalyzeAsync(request, CancellationToken.None);

        Assert.True(created);
        Assert.Equal("Passed", report.Status);
        Assert.Equal("Python", report.DetectedLanguage);
        Assert.Equal(3, report.AttemptNumber);
        _reports.Verify(x => x.SaveAsync(It.Is<BuildReportDto>(item => item.SubmissionId == submission.Id && item.IsSuccess),
            CancellationToken.None), Times.Once);
    }

    [Theory]
    [InlineData("all", 5, 2, 40)]
    [InlineData("latest", 2, 0, 0)]
    [InlineData("best", 2, 1, 50)]
    public async Task AnalyticsSelectsAttemptsAndCountsTheSelectedReports(string mode, int total, int green, int passRate)
    {
        BuildReportDto[] reports =
        [
            TestData.Report(TestData.Submission("Ada", 1), true),
            TestData.Report(TestData.Submission("Ada", 2), true),
            TestData.Report(TestData.Submission("Ada", 3), false),
            TestData.Report(TestData.Submission("Linus", 1), false),
            TestData.Report(TestData.Submission("Linus", 2), false)
        ];
        _reports.Setup(x => x.ListAsync("hw3", CancellationToken.None)).ReturnsAsync(reports);

        AssignmentAnalyticsDto result = await CreateService().GetAnalyticsAsync("hw3", mode, CancellationToken.None);

        Assert.Equal(total, result.TotalSubmissions);
        Assert.Equal(green, result.GreenCount);
        Assert.Equal(total - green, result.RedCount);
        Assert.Equal(passRate, result.PassRatePercent);
        if (mode != "all")
        {
            Assert.Equal(mode == "latest" ? reports[2].Id : reports[1].Id, result.Reports[0].Id);
            Assert.Equal(reports[4].Id, result.Reports[1].Id);
        }
    }

    private ReportService CreateService() => new(_reports.Object, _files.Object, TestData.CreateChecker(), TimeProvider.System);
}

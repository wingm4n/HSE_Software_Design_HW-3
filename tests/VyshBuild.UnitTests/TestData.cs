using VyshBuild.AnalysisService;
using VyshBuild.Contracts;

namespace VyshBuild.UnitTests;

internal static class TestData
{
    public static BuildChecker CreateChecker(bool strict = false) => new([
        new NonEmptyArtifactRule(),
        new ArchiveFormatRule(),
        new NotReadmeOnlyRule(),
        new ProjectManifestAndEntrypointRule(),
        new CleanSourceTreeRule(strict)
    ]);

    public static SubmissionMetadataDto Submission(string name = "Ada", int attempt = 1) =>
        new(Guid.NewGuid(), name, "hw3", attempt, "main.py", "application/octet-stream", 8,
            new string('a', 64), DateTimeOffset.UnixEpoch);

    public static BuildReportDto Report(SubmissionMetadataDto submission, bool passed) =>
        new(Guid.NewGuid(), submission.Id, submission.AssignmentId, submission.StudentName, submission.AttemptNumber,
            submission.OriginalFileName, passed, passed ? "Passed" : "Failed", "Python", "Test verdict", [],
            "Test log", DateTimeOffset.UnixEpoch);

    public static AnalyzeSubmissionRequestDto AnalyzeRequest(SubmissionMetadataDto submission) => new(submission.Id,
        submission.StudentName, submission.AssignmentId, submission.AttemptNumber, submission.OriginalFileName);
}

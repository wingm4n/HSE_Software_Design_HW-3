namespace VyshBuild.Contracts;

public sealed record SubmissionMetadataDto(
    Guid Id,
    string StudentName,
    string AssignmentId,
    int AttemptNumber,
    string OriginalFileName,
    string ContentType,
    long FileSizeBytes,
    string Sha256Hash,
    DateTimeOffset SubmittedAt);

public sealed record AnalyzeSubmissionRequestDto(
    Guid SubmissionId,
    string StudentName,
    string AssignmentId,
    int AttemptNumber,
    string OriginalFileName);

public sealed record RuleCheckDto(string RuleName, bool Passed, string Message);

public sealed record BuildReportDto(
    Guid Id,
    Guid SubmissionId,
    string AssignmentId,
    string StudentName,
    int AttemptNumber,
    string OriginalFileName,
    bool IsSuccess,
    string Status,
    string DetectedLanguage,
    string Summary,
    IReadOnlyList<RuleCheckDto> Checks,
    string BuildLog,
    DateTimeOffset AnalyzedAt);

public sealed record SubmissionResultDto(SubmissionMetadataDto Submission, BuildReportDto? BuildReport, string? CardUrl);

public sealed record AssignmentAnalyticsDto(
    string AssignmentId,
    string Mode,
    int TotalSubmissions,
    int GreenCount,
    int RedCount,
    decimal PassRatePercent,
    IReadOnlyList<BuildReportDto> Reports);

public sealed record HealthDto(string Status);

public sealed record GatewayHealthDto(string Status, IReadOnlyDictionary<string, string> Services);

public sealed record ServiceProblemDto(int Status, string Title, string? Detail, string? Service, string? TraceId);

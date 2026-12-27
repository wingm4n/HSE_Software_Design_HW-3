using System.Text;
using VyshBuild.Contracts;

namespace VyshBuild.AnalysisService;

public interface ISubmissionFileClient
{
    Task<byte[]> DownloadAsync(Guid submissionId, CancellationToken ct);
}

public interface IBuildReportRepository
{
    Task<BuildReportDto?> FindAsync(Guid id, CancellationToken ct);
    Task<BuildReportDto?> FindBySubmissionAsync(Guid submissionId, CancellationToken ct);
    Task<(BuildReportDto Report, bool Created)> SaveAsync(BuildReportDto report, CancellationToken ct);
    Task<IReadOnlyList<BuildReportDto>> ListAsync(string assignmentId, CancellationToken ct);
}

public sealed record BuildVerdict(bool IsSuccess, string Language, string Summary, IReadOnlyList<RuleCheckDto> Checks, string Log);

public sealed class BuildChecker(IEnumerable<IBuildRule> rules)
{
    private readonly IBuildRule[] _rules = rules.ToArray();

    public BuildVerdict Check(string fileName, byte[] bytes, CancellationToken ct = default)
    {
        using var artifact = new ArtifactContext(fileName, bytes, ct);
        var checks = new List<RuleCheckDto>();
        var log = new StringBuilder();
        string? firstFailure = null;
        for (int i = 0; i < _rules.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            IBuildRule rule = _rules[i];
            RuleEvaluation result = rule.Evaluate(artifact);
            if (!result.Passed && result.Critical)
            {
                firstFailure ??= result.Message;
            }
            string name = rule.GetType().Name;
            string state = result.Passed ? "OK" : result.Critical ? "FAIL" : "WARN";
            checks.Add(new RuleCheckDto(name, result.Passed, state == "WARN" ? $"Warning: {result.Message}" : result.Message));
            log.AppendLine($"[STEP {i + 1}/{_rules.Length}] {name} ... {state} ({result.Message})");
            if (result.Stop)
            {
                break;
            }
        }
        string summary = firstFailure is null
            ? $"Green build: {artifact.Language} project passed all critical checks"
            : $"Red build: {firstFailure}";
        log.AppendLine(summary);
        return new BuildVerdict(firstFailure is null, artifact.Language, summary, checks, log.ToString());
    }
}

public sealed class ReportService(IBuildReportRepository reports, ISubmissionFileClient files, BuildChecker checker,
    TimeProvider clock)
{
    public async Task<(BuildReportDto Report, bool Created)> AnalyzeAsync(AnalyzeSubmissionRequestDto request, CancellationToken ct)
    {
        if (await reports.FindBySubmissionAsync(request.SubmissionId, ct) is { } existing)
        {
            return (existing, false);
        }

        byte[] artifact = await files.DownloadAsync(request.SubmissionId, ct);
        BuildVerdict verdict = checker.Check(request.OriginalFileName, artifact, ct);
        var report = new BuildReportDto(Guid.NewGuid(), request.SubmissionId, request.AssignmentId, request.StudentName,
            request.AttemptNumber, request.OriginalFileName, verdict.IsSuccess, verdict.IsSuccess ? "Passed" : "Failed",
            verdict.Language, verdict.Summary, verdict.Checks, verdict.Log, clock.GetUtcNow());
        return await reports.SaveAsync(report, ct);
    }

    public async Task<AssignmentAnalyticsDto> GetAnalyticsAsync(string assignmentId, string mode, CancellationToken ct)
    {
        IReadOnlyList<BuildReportDto> all = await reports.ListAsync(assignmentId, ct);
        IEnumerable<BuildReportDto> selected = mode switch
        {
            "latest" => all.GroupBy(report => report.StudentName, StringComparer.Ordinal)
                .Select(group => group.MaxBy(report => report.AttemptNumber)!),
            "best" => all.GroupBy(report => report.StudentName, StringComparer.Ordinal)
                .Select(group => group.MaxBy(report => (report.IsSuccess, report.AttemptNumber))!),
            _ => all
        };
        BuildReportDto[] items = selected.OrderBy(report => report.StudentName, StringComparer.Ordinal)
            .ThenByDescending(report => report.AttemptNumber).ThenBy(report => report.Id).ToArray();
        int greenCount = items.Count(report => report.IsSuccess);
        return new AssignmentAnalyticsDto(assignmentId, mode, items.Length, greenCount, items.Length - greenCount,
            items.Length == 0 ? 0 : Math.Round(100m * greenCount / items.Length, 2), items);
    }
}

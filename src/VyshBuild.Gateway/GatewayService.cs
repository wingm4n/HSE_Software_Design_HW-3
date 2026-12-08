using VyshBuild.Contracts;
using VyshBuild.Shared;

namespace VyshBuild.Gateway;

public sealed class GatewayService(IStoringServiceClient store, IAnalysisServiceClient analysis)
{
    public async Task<SubmissionResultDto> SubmitAsync(SubmissionUpload upload, CancellationToken ct)
    {
        SubmissionMetadataDto saved = await UseStoreAsync(() => store.SaveAsync(upload, ct), ct,
            "Cannot save submission artifact right now because File Storing Service is unreachable or unhealthy. Please retry later.");
        return await AnalyzeAsync(saved, ct);
    }

    public async Task<SubmissionResultDto> ReanalyzeAsync(Guid submissionId, CancellationToken ct) =>
        await AnalyzeAsync(await UseStoreAsync(() => store.FindAsync(submissionId, ct), ct), ct);

    public async Task<SubmissionResultDto> FindSubmissionAsync(Guid submissionId, CancellationToken ct)
    {
        SubmissionMetadataDto saved = await UseStoreAsync(() => store.FindAsync(submissionId, ct), ct);
        BuildReportDto? report = await UseAnalysisAsync(() => analysis.FindBySubmissionAsync(submissionId, ct), ct);
        return MakeResult(saved, report);
    }

    public Task<HttpResponseMessage> OpenFileAsync(Guid submissionId, CancellationToken ct) =>
        UseStoreAsync(() => store.OpenFileAsync(submissionId, ct), ct);

    public Task<BuildReportDto> FindReportAsync(Guid reportId, CancellationToken ct) =>
        UseAnalysisAsync(() => analysis.FindAsync(reportId, ct), ct);

    public Task<AssignmentAnalyticsDto> GetAnalyticsAsync(string assignmentId, string? mode, CancellationToken ct)
    {
        string selected = AnalyticsMode.Parse(mode);
        return UseAnalysisAsync(() => analysis.GetAnalyticsAsync(assignmentId, selected, ct), ct);
    }

    public async Task<GatewayHealthDto> GetHealthAsync(CancellationToken ct)
    {
        Task<string> storeStatus = CheckAsync(() => store.IsHealthyAsync(ct), ct);
        Task<string> analysisStatus = CheckAsync(() => analysis.IsHealthyAsync(ct), ct);
        await Task.WhenAll(storeStatus, analysisStatus);
        var services = new Dictionary<string, string>
        {
            ["gateway"] = "Healthy",
            ["store"] = await storeStatus,
            ["analysis"] = await analysisStatus
        };
        if (services.Values.Any(status => status != "Healthy"))
        {
            throw new ApiException(503, "Gateway dependencies are unhealthy", "One or more downstream services are unavailable.",
                services: services);
        }
        return new GatewayHealthDto("Healthy", services);
    }

    private async Task<SubmissionResultDto> AnalyzeAsync(SubmissionMetadataDto saved, CancellationToken ct)
    {
        var request = new AnalyzeSubmissionRequestDto(saved.Id, saved.StudentName, saved.AssignmentId, saved.AttemptNumber,
            saved.OriginalFileName);
        BuildReportDto report = await UseAnalysisAsync(() => analysis.AnalyzeAsync(request, ct), ct, saved.Id);
        return MakeResult(saved, report);
    }

    private static SubmissionResultDto MakeResult(SubmissionMetadataDto saved, BuildReportDto? report) =>
        new(saved, report, report is null ? null : $"/ui/reports/{report.Id}");

    private static async Task<T> UseStoreAsync<T>(Func<Task<T>> action, CancellationToken ct, string? detail = null)
    {
        try
        {
            return await action();
        }
        catch (Exception error) when (!ct.IsCancellationRequested && IsUnavailable(error))
        {
            throw StoreUnavailable(detail);
        }
    }

    internal static ApiException StoreUnavailable(string? detail = null) => new(503, "File Storing Service Unavailable",
        detail ?? "File Storing Service is unreachable or unhealthy. Please retry later.");

    private static async Task<T> UseAnalysisAsync<T>(Func<Task<T>> action, CancellationToken ct, Guid? submissionId = null)
    {
        try
        {
            return await action();
        }
        catch (ApiException error) when (error is { Status: 503, Title: "File Storing Service Unavailable" })
        {
            throw new ApiException(503, error.Title, error.Message, submissionId);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && IsUnavailable(error))
        {
            string detail = submissionId is null
                ? "File Analysis Service is unreachable or unhealthy. Please retry later."
                : "Artifact was safely stored, but synchronous build analysis could not be completed because File Analysis Service is unavailable.";
            throw new ApiException(503, "File Analysis Service Unavailable", detail, submissionId);
        }
    }

    private static async Task<string> CheckAsync(Func<Task<bool>> check, CancellationToken ct)
    {
        try
        {
            return await check() ? "Healthy" : "Unhealthy";
        }
        catch (Exception error) when (!ct.IsCancellationRequested && IsUnavailable(error))
        {
            return "Unavailable";
        }
    }

    private static bool IsUnavailable(Exception error) =>
        error is HttpRequestException or OperationCanceledException or ApiException { Status: >= 500 };
}

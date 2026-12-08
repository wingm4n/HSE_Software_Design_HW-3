using System.Net;
using System.Net.Http.Headers;
using VyshBuild.Contracts;
using VyshBuild.Shared;

namespace VyshBuild.Gateway;

public sealed record SubmissionUpload(string StudentName, string AssignmentId, IFormFile File, string? IdempotencyKey);

public interface IStoringServiceClient
{
    Task<SubmissionMetadataDto> SaveAsync(SubmissionUpload upload, CancellationToken ct);
    Task<SubmissionMetadataDto> FindAsync(Guid id, CancellationToken ct);
    Task<HttpResponseMessage> OpenFileAsync(Guid id, CancellationToken ct);
    Task<bool> IsHealthyAsync(CancellationToken ct);
}

public interface IAnalysisServiceClient
{
    Task<BuildReportDto> AnalyzeAsync(AnalyzeSubmissionRequestDto request, CancellationToken ct);
    Task<BuildReportDto> FindAsync(Guid reportId, CancellationToken ct);
    Task<BuildReportDto?> FindBySubmissionAsync(Guid submissionId, CancellationToken ct);
    Task<AssignmentAnalyticsDto> GetAnalyticsAsync(string assignmentId, string mode, CancellationToken ct);
    Task<bool> IsHealthyAsync(CancellationToken ct);
}

internal sealed class StoringServiceClient(HttpClient http) : IStoringServiceClient
{
    private const string BasePath = "/api/v1/submissions";

    public async Task<SubmissionMetadataDto> SaveAsync(SubmissionUpload upload, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(upload.StudentName), "studentName");
        form.Add(new StringContent(upload.AssignmentId), "assignmentId");
        var artifact = new StreamContent(upload.File.OpenReadStream());
        artifact.Headers.ContentType = MediaTypeHeaderValue.TryParse(upload.File.ContentType, out var type)
            ? type : new MediaTypeHeaderValue("application/octet-stream");
        form.Add(artifact, "file", upload.File.FileName);
        using var request = new HttpRequestMessage(HttpMethod.Post, BasePath) { Content = form };
        if (upload.IdempotencyKey is string key)
        {
            request.Headers.Add("Idempotency-Key", key);
        }
        using HttpResponseMessage response = await http.SendAsync(request, ct);
        return await ServiceResponse.ReadAsync<SubmissionMetadataDto>(response, ct);
    }

    public async Task<SubmissionMetadataDto> FindAsync(Guid id, CancellationToken ct)
    {
        using HttpResponseMessage response = await http.GetAsync($"{BasePath}/{id}", ct);
        return await ServiceResponse.ReadAsync<SubmissionMetadataDto>(response, ct);
    }

    public async Task<HttpResponseMessage> OpenFileAsync(Guid id, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(http.Timeout);
        HttpResponseMessage response = await http.GetAsync($"{BasePath}/{id}/file", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        try
        {
            await ServiceResponse.EnsureSuccessAsync(response, timeout.Token);
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    public async Task<bool> IsHealthyAsync(CancellationToken ct)
    {
        using HttpResponseMessage response = await http.GetAsync("/health", ct);
        return response.IsSuccessStatusCode;
    }
}

internal sealed class AnalysisServiceClient(HttpClient http) : IAnalysisServiceClient
{
    private const string BasePath = "/api/v1/reports";

    public async Task<BuildReportDto> AnalyzeAsync(AnalyzeSubmissionRequestDto request, CancellationToken ct)
    {
        using HttpResponseMessage response = await http.PostAsJsonAsync($"{BasePath}/analyze", request, ct);
        return await ServiceResponse.ReadAsync<BuildReportDto>(response, ct);
    }

    public async Task<BuildReportDto> FindAsync(Guid reportId, CancellationToken ct)
    {
        using HttpResponseMessage response = await http.GetAsync($"{BasePath}/{reportId}", ct);
        return await ServiceResponse.ReadAsync<BuildReportDto>(response, ct);
    }

    public async Task<BuildReportDto?> FindBySubmissionAsync(Guid submissionId, CancellationToken ct)
    {
        using HttpResponseMessage response = await http.GetAsync($"{BasePath}/by-submission/{submissionId}", ct);
        return response.StatusCode == HttpStatusCode.NotFound
            ? null : await ServiceResponse.ReadAsync<BuildReportDto>(response, ct);
    }

    public async Task<AssignmentAnalyticsDto> GetAnalyticsAsync(string assignmentId, string mode, CancellationToken ct)
    {
        using HttpResponseMessage response = await http.GetAsync($"/api/v1/assignments/{Uri.EscapeDataString(assignmentId)}/reports?mode={mode}", ct);
        return await ServiceResponse.ReadAsync<AssignmentAnalyticsDto>(response, ct);
    }

    public async Task<bool> IsHealthyAsync(CancellationToken ct)
    {
        using HttpResponseMessage response = await http.GetAsync("/health", ct);
        return response.IsSuccessStatusCode;
    }
}

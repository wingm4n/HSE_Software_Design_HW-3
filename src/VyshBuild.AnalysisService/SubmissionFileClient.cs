using VyshBuild.Shared;

namespace VyshBuild.AnalysisService;

internal sealed class SubmissionFileClient(HttpClient http) : ISubmissionFileClient
{
    internal const string DownloadFailure = "Artifact download failed: File Storing Service became unreachable during analysis";

    public async Task<byte[]> DownloadAsync(Guid submissionId, CancellationToken ct)
    {
        try
        {
            using HttpResponseMessage response = await http.GetAsync($"/api/v1/submissions/{submissionId}/file", ct);
            await ServiceResponse.EnsureSuccessAsync(response, ct);
            return await response.Content.ReadAsByteArrayAsync(ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested &&
            (error is HttpRequestException or OperationCanceledException || error is ApiException { Status: >= 500 }))
        {
            throw new ApiException(503, "File Storing Service Unavailable", DownloadFailure);
        }
    }
}

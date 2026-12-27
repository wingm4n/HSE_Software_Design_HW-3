using System.Text.Json;
using VyshBuild.Contracts;

namespace VyshBuild.Shared;

internal static class ServiceResponse
{
    public static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        ServiceProblemDto? problem = null;
        if (response.Content.Headers.ContentType?.MediaType == "application/problem+json")
        {
            try
            {
                problem = await response.Content.ReadFromJsonAsync<ServiceProblemDto>(ct);
            }
            catch (JsonException)
            {
                // The HTTP status is still useful when the error body cannot be read.
            }
        }

        throw new ApiException((int)response.StatusCode, problem?.Title ?? "Downstream request failed",
            problem?.Detail ?? "A downstream service rejected the request.");
    }

    public static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        await EnsureSuccessAsync(response, ct);
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(ct)
                ?? throw new HttpRequestException("The downstream response was empty.");
        }
        catch (JsonException error)
        {
            throw new HttpRequestException("The downstream response was not valid JSON.", error);
        }
    }
}

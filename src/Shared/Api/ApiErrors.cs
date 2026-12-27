namespace VyshBuild.Shared;

internal sealed class ApiException(int status, string title, string detail, Guid? submissionId = null,
    IReadOnlyDictionary<string, string>? services = null)
    : Exception(detail)
{
    public int Status { get; } = status;
    public string Title { get; } = title;
    public Guid? SubmissionId { get; } = submissionId;
    public IReadOnlyDictionary<string, string>? Services { get; } = services;
}

internal static class ApiErrors
{
    public static WebApplication UseServiceApi(this WebApplication app, string service)
    {
        app.Use(async (context, next) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            try
            {
                await next(context);
            }
            catch (ApiException error) when (!context.Response.HasStarted)
            {
                await WriteAsync(context, service, error.Status, error.Title, error.Message, error.SubmissionId, error.Services);
            }
            catch (BadHttpRequestException error) when (!context.Response.HasStarted)
            {
                await WriteAsync(context, service, error.StatusCode, null, "The request could not be read.");
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                context.Abort();
            }
            catch (Exception error)
            {
                app.Logger.LogError(error, "Request {TraceId} failed", context.TraceIdentifier);
                if (context.Response.HasStarted)
                {
                    context.Abort();
                    return;
                }
                await WriteAsync(context, service, 500, null, "The service could not complete the request.");
            }
        });
        app.UseStatusCodePages(context => WriteAsync(context.HttpContext, service,
            context.HttpContext.Response.StatusCode, null, "Check the request path, method and input."));
        app.UseSwagger();
        app.UseSwaggerUI();
        return app;
    }

    private static Task WriteAsync(HttpContext context, string service, int status, string? title,
        string detail, Guid? submissionId = null, IReadOnlyDictionary<string, string>? services = null)
    {
        var extensions = new Dictionary<string, object?>
        {
            ["service"] = service,
            ["traceId"] = context.TraceIdentifier
        };
        if (submissionId is Guid id)
        {
            extensions["submissionId"] = id;
        }
        if (services is not null)
        {
            extensions["services"] = services;
        }
        return Results.Problem(statusCode: status, title: title, detail: detail, extensions: extensions)
            .ExecuteAsync(context);
    }
}

internal static class ApiSetup
{
    public const int MaxRequestBytes = 64 * 1024 * 1024;

    public static void AddServiceApi(this WebApplicationBuilder builder)
    {
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = MaxRequestBytes);
        builder.Services.Configure<Microsoft.AspNetCore.Routing.RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen(options => options.CustomSchemaIds(type => type.Name));
    }

    public static void ConfigureClient(this HttpClient client, IConfiguration config, string name, int port)
    {
        client.BaseAddress = new Uri(config[$"Services:{name}Url"] ?? $"http://localhost:{port}");
        client.Timeout = TimeSpan.FromSeconds(5);
    }
}

internal static class UploadValidation
{
    public static (string StudentName, string AssignmentId, string? Key) Validate(
        string? studentName, string? assignmentId, IFormFile? file, string? key)
    {
        studentName = studentName?.Trim();
        assignmentId = assignmentId?.Trim();
        key = key?.Trim();
        if (string.IsNullOrWhiteSpace(studentName) || studentName.Length > 200 ||
            string.IsNullOrWhiteSpace(assignmentId) || assignmentId.Length > 100 || file is null)
        {
            throw new ApiException(400, "Invalid submission", "Provide studentName (1–200 characters), assignmentId (1–100 characters) and file.");
        }
        if (assignmentId is "." or ".." || assignmentId.Contains('/') || assignmentId.Contains('\\') || assignmentId.Any(char.IsControl))
        {
            throw new ApiException(400, "Invalid assignment ID", "Use one URL path segment without slashes or control characters.");
        }
        if (string.IsNullOrWhiteSpace(file.FileName) || file.FileName.Length > 255 ||
            file.ContentType?.Length > 100 || key?.Length > 100 ||
            studentName.Contains('\0') || file.FileName.Any(char.IsControl) || key?.Any(c => c is < ' ' or > '~') == true)
        {
            throw new ApiException(400, "Invalid submission", "Check the filename, content type and Idempotency-Key lengths and characters.");
        }
        return (studentName, assignmentId, string.IsNullOrEmpty(key) ? null : key);
    }
}

using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Mvc;
using VyshBuild.Contracts;
using VyshBuild.Gateway;
using VyshBuild.Shared;

[assembly: InternalsVisibleTo("VyshBuild.UnitTests")]

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceApi();
builder.Services.AddTransient<GatewayService>();
builder.Services.AddHttpClient<IStoringServiceClient, StoringServiceClient>(client =>
    client.ConfigureClient(builder.Configuration, "StoringService", 8081));
builder.Services.AddHttpClient<IAnalysisServiceClient, AnalysisServiceClient>(client =>
    client.ConfigureClient(builder.Configuration, "AnalysisService", 8082));

var app = builder.Build();
app.UseServiceApi("API Gateway");
var submissions = app.MapGroup("/api/v1/submissions").WithTags("Submissions");
submissions.MapPost("", async ([FromForm] string? studentName, [FromForm] string? assignmentId, IFormFile? file,
    [FromHeader(Name = "Idempotency-Key")] string? key, GatewayService service, CancellationToken ct) =>
{
    SubmissionResultDto result = await SubmitAsync(studentName, assignmentId, file, key, service, ct);
    return TypedResults.Created($"/api/v1/submissions/{result.Submission.Id}", result);
}).DisableAntiforgery().ProducesProblem(400).ProducesProblem(413).ProducesProblem(503);

submissions.MapGet("/{submissionId:guid}", async (Guid submissionId, GatewayService service, CancellationToken ct) =>
    TypedResults.Ok(await service.FindSubmissionAsync(submissionId, ct)))
    .ProducesProblem(404).ProducesProblem(503);

submissions.MapGet("/{submissionId:guid}/file", StreamFileAsync)
    .Produces(200, contentType: "application/octet-stream").ProducesProblem(404).ProducesProblem(503);

submissions.MapPost("/{submissionId:guid}/reanalyze", async (Guid submissionId, GatewayService service, CancellationToken ct) =>
    TypedResults.Ok(await service.ReanalyzeAsync(submissionId, ct)))
    .ProducesProblem(404).ProducesProblem(503);

app.MapGet("/api/v1/reports/{reportId:guid}", async (Guid reportId, GatewayService service, CancellationToken ct) =>
    TypedResults.Ok(await service.FindReportAsync(reportId, ct)))
    .WithTags("Reports").ProducesProblem(404).ProducesProblem(503);

app.MapGet("/api/v1/assignments/{assignmentId}/reports", async (string assignmentId, string? mode, GatewayService service, CancellationToken ct) =>
    TypedResults.Ok(await service.GetAnalyticsAsync(assignmentId, mode, ct)))
    .WithTags("Assignments").ProducesProblem(400).ProducesProblem(503);

app.MapGet("/health", async (GatewayService service, CancellationToken ct) =>
    TypedResults.Ok(await service.GetHealthAsync(ct))).WithTags("Health").ProducesProblem(503);

var ui = app.MapGroup("/ui").ExcludeFromDescription();
app.MapGet("/", () => Results.Redirect("/ui/assignments/hw3")).ExcludeFromDescription();
ui.MapGet("/assignments/{assignmentId}", (string assignmentId, string? mode, GatewayService service, CancellationToken ct) =>
    RenderAsync(async () => Pages.Dashboard(await service.GetAnalyticsAsync(assignmentId, mode, ct))));
ui.MapGet("/reports/{reportId:guid}", (Guid reportId, GatewayService service, CancellationToken ct) =>
    RenderAsync(async () => Pages.Report(await service.FindReportAsync(reportId, ct))));
ui.MapPost("/submissions", ([FromForm] string? studentName, [FromForm] string? assignmentId, IFormFile? file,
    GatewayService service, CancellationToken ct) => RenderAsync(async () =>
    Results.Redirect((await SubmitAsync(studentName, assignmentId, file, null, service, ct)).CardUrl!)))
    .DisableAntiforgery();
ui.MapPost("/submissions/{submissionId:guid}/reanalyze", (Guid submissionId, GatewayService service, CancellationToken ct) =>
    RenderAsync(async () => Results.Redirect((await service.ReanalyzeAsync(submissionId, ct)).CardUrl!)));

await app.RunAsync();

static Task<SubmissionResultDto> SubmitAsync(string? studentName, string? assignmentId, IFormFile? file,
    string? key, GatewayService service, CancellationToken ct)
{
    var fields = UploadValidation.Validate(studentName, assignmentId, file, key);
    return service.SubmitAsync(new SubmissionUpload(fields.StudentName, fields.AssignmentId, file!, fields.Key), ct);
}

static async Task<IResult> RenderAsync(Func<Task<IResult>> render)
{
    try
    {
        return await render();
    }
    catch (ApiException error)
    {
        return Pages.Error(error);
    }
}

static async Task StreamFileAsync(Guid submissionId, GatewayService service, HttpContext context, CancellationToken ct)
{
    long started = Stopwatch.GetTimestamp();
    using HttpResponseMessage downstream = await service.OpenFileAsync(submissionId, ct);
    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
    TimeSpan remaining = TimeSpan.FromSeconds(5) - Stopwatch.GetElapsedTime(started);
    deadline.CancelAfter(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
    try
    {
        context.Response.ContentType = "application/octet-stream";
        context.Response.ContentLength = downstream.Content.Headers.ContentLength;
        context.Response.Headers.ContentDisposition = $"attachment; filename=\"{submissionId}.bin\"";
        await downstream.Content.CopyToAsync(context.Response.Body, deadline.Token);
    }
    catch (Exception error) when (!ct.IsCancellationRequested && error is OperationCanceledException or HttpRequestException or IOException)
    {
        if (context.Response.HasStarted)
        {
            context.Abort();
            return;
        }
        context.Response.ContentLength = null;
        context.Response.Headers.Remove("Content-Disposition");
        throw GatewayService.StoreUnavailable();
    }
}

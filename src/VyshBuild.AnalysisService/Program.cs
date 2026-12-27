using Npgsql;
using VyshBuild.AnalysisService;
using VyshBuild.Contracts;
using VyshBuild.Shared;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceApi();
builder.Services.AddSingleton(sp => DatabaseInitializer.CreateDataSource(sp.GetRequiredService<IConfiguration>()));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IBuildReportRepository, BuildReportRepository>();
builder.Services.AddSingleton<IBuildRule, NonEmptyArtifactRule>();
builder.Services.AddSingleton<IBuildRule, ArchiveFormatRule>();
builder.Services.AddSingleton<IBuildRule, NotReadmeOnlyRule>();
builder.Services.AddSingleton<IBuildRule, ProjectManifestAndEntrypointRule>();
builder.Services.AddSingleton<IBuildRule>(_ => new CleanSourceTreeRule(builder.Configuration.GetValue<bool>("Analysis:StrictSourceTree")));
builder.Services.AddSingleton<BuildChecker>();
builder.Services.AddTransient<ReportService>();
builder.Services.AddHttpClient<ISubmissionFileClient, SubmissionFileClient>(client =>
{
    client.ConfigureClient(builder.Configuration, "StoringService", 8081);
    client.MaxResponseContentBufferSize = ApiSetup.MaxRequestBytes;
});

var app = builder.Build();
app.UseServiceApi("File Analysis Service");
var reports = app.MapGroup("/api/v1/reports").WithTags("Reports");
reports.MapPost("/analyze", async (AnalyzeSubmissionRequestDto request, ReportService service, CancellationToken ct) =>
{
    if (request.SubmissionId == Guid.Empty || request.AttemptNumber < 1 ||
        !Valid(request.StudentName, 200) || !Valid(request.AssignmentId, 100) || !Valid(request.OriginalFileName, 255))
    {
        throw new ApiException(400, "Invalid analysis request", "Provide valid submission metadata and a positive attempt number.");
    }
    var (report, created) = await service.AnalyzeAsync(request, ct);
    return created
        ? Results.Created($"/api/v1/reports/{report.Id}", report)
        : Results.Ok(report);
}).Produces<BuildReportDto>(201).Produces<BuildReportDto>().ProducesProblem(400).ProducesProblem(404).ProducesProblem(503);

reports.MapGet("/{reportId:guid}", async (Guid reportId, IBuildReportRepository repository, CancellationToken ct) =>
    TypedResults.Ok(await repository.FindAsync(reportId, ct) ?? throw MissingReport())).ProducesProblem(404);

reports.MapGet("/by-submission/{submissionId:guid}", async (Guid submissionId, IBuildReportRepository repository, CancellationToken ct) =>
    TypedResults.Ok(await repository.FindBySubmissionAsync(submissionId, ct) ?? throw MissingReport())).ProducesProblem(404);

app.MapGet("/api/v1/assignments/{assignmentId}/reports", async (string assignmentId, string? mode, ReportService service, CancellationToken ct) =>
    TypedResults.Ok(await service.GetAnalyticsAsync(assignmentId, AnalyticsMode.Parse(mode), ct)))
    .WithTags("Assignments").ProducesProblem(400);

app.MapGet("/health", async (NpgsqlDataSource db, ILogger<ReportService> logger, CancellationToken ct) =>
{
    try
    {
        await DatabaseInitializer.CheckAsync(db, ct);
        return TypedResults.Ok(new HealthDto("Healthy"));
    }
    catch (NpgsqlException error)
    {
        logger.LogWarning(error, "Analysis health check failed");
        throw new ApiException(503, "Analysis is unhealthy", "The report database is not available.");
    }
}).WithTags("Health").ProducesProblem(503);

await DatabaseInitializer.InitializeAsync(app.Services.GetRequiredService<NpgsqlDataSource>(), BuildReportRepository.Schema,
    app.Logger, app.Lifetime.ApplicationStopping);
await app.RunAsync();

static bool Valid(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max && !value.Contains('\0');
static ApiException MissingReport() => new(404, "Build report not found", "No build report matches that ID.");

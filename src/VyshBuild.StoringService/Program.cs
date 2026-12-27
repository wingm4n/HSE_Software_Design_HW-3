using Microsoft.AspNetCore.Mvc;
using Npgsql;
using VyshBuild.Contracts;
using VyshBuild.Shared;
using VyshBuild.StoringService;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceApi();
builder.Services.AddSingleton(sp => DatabaseInitializer.CreateDataSource(sp.GetRequiredService<IConfiguration>()));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<LocalArtifactStorage>();
builder.Services.AddSingleton<IArtifactStorage>(sp => sp.GetRequiredService<LocalArtifactStorage>());
builder.Services.AddSingleton<ISubmissionRepository, SubmissionRepository>();
builder.Services.AddTransient<SubmissionService>();

var app = builder.Build();
app.UseServiceApi("File Storing Service");
var submissions = app.MapGroup("/api/v1/submissions").WithTags("Submissions");
submissions.MapPost("", async ([FromForm] string? studentName, [FromForm] string? assignmentId, IFormFile? file,
    [FromHeader(Name = "Idempotency-Key")] string? key, SubmissionService service, CancellationToken ct) =>
{
    var fields = UploadValidation.Validate(studentName, assignmentId, file, key);
    await using Stream stream = file!.OpenReadStream();
    var request = new NewSubmission(fields.StudentName, fields.AssignmentId, file.FileName,
        string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType, fields.Key);
    SubmissionMetadataDto saved = await service.SaveAsync(request, stream, ct);
    return TypedResults.Created($"/api/v1/submissions/{saved.Id}", saved);
}).DisableAntiforgery().ProducesProblem(400).ProducesProblem(413).ProducesProblem(500);

submissions.MapGet("/{submissionId:guid}", async (Guid submissionId, SubmissionService service, CancellationToken ct) =>
    TypedResults.Ok(await service.FindAsync(submissionId, ct) ?? throw MissingSubmission()))
    .ProducesProblem(404);

submissions.MapGet("/{submissionId:guid}/file", async (Guid submissionId, SubmissionService service, CancellationToken ct) =>
{
    Stream stream;
    try
    {
        stream = await service.OpenAsync(submissionId, ct) ?? throw MissingSubmission();
    }
    catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
    {
        throw new ApiException(404, "Artifact not found", "The saved artifact is missing from storage.");
    }
    return TypedResults.File(stream, "application/octet-stream", $"{submissionId}.bin");
}).Produces(200, contentType: "application/octet-stream").ProducesProblem(404);

app.MapGet("/health", async (NpgsqlDataSource db, LocalArtifactStorage storage, ILogger<LocalArtifactStorage> logger, CancellationToken ct) =>
{
    try
    {
        await DatabaseInitializer.CheckAsync(db, ct);
        await storage.CheckAsync(ct);
        return TypedResults.Ok(new HealthDto("Healthy"));
    }
    catch (Exception error) when (error is NpgsqlException or IOException or UnauthorizedAccessException)
    {
        logger.LogWarning(error, "Store health check failed");
        throw new ApiException(503, "Store is unhealthy", "The database or artifact directory is not available.");
    }
}).ProducesProblem(503).WithTags("Health");

await DatabaseInitializer.InitializeAsync(app.Services.GetRequiredService<NpgsqlDataSource>(), SubmissionRepository.Schema,
    app.Logger, app.Lifetime.ApplicationStopping);
await app.RunAsync();

static ApiException MissingSubmission() => new(404, "Submission not found", "No submission exists with that ID.");

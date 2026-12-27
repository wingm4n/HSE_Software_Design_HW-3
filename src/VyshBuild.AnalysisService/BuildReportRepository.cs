using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using VyshBuild.Contracts;

namespace VyshBuild.AnalysisService;

internal sealed class BuildReportRepository(NpgsqlDataSource source) : IBuildReportRepository
{
    public const string Schema = """
        CREATE TABLE IF NOT EXISTS build_reports (
            id UUID PRIMARY KEY,
            submission_id UUID NOT NULL UNIQUE,
            assignment_id VARCHAR(100) NOT NULL,
            student_name VARCHAR(200) NOT NULL,
            attempt_number INT NOT NULL,
            original_file_name VARCHAR(255) NOT NULL,
            is_success BOOLEAN NOT NULL,
            status VARCHAR(32) NOT NULL,
            detected_language VARCHAR(50) NOT NULL,
            summary TEXT NOT NULL,
            checks_json JSONB NOT NULL,
            build_log TEXT NOT NULL,
            analyzed_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
        );
        CREATE INDEX IF NOT EXISTS idx_reports_assignment ON build_reports (assignment_id);
        CREATE INDEX IF NOT EXISTS idx_reports_student_assignment ON build_reports (student_name, assignment_id);
        """;

    private const string Columns = """
        id, submission_id, assignment_id, student_name, attempt_number, original_file_name, is_success,
        status, detected_language, summary, checks_json, build_log, analyzed_at
        """;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public Task<BuildReportDto?> FindAsync(Guid id, CancellationToken ct) =>
        FindAsync($"SELECT {Columns} FROM build_reports WHERE id = @id", id, ct);

    public Task<BuildReportDto?> FindBySubmissionAsync(Guid submissionId, CancellationToken ct) =>
        FindAsync($"SELECT {Columns} FROM build_reports WHERE submission_id = @id", submissionId, ct);

    public async Task<(BuildReportDto Report, bool Created)> SaveAsync(BuildReportDto report, CancellationToken ct)
    {
        await using NpgsqlCommand command = source.CreateCommand($"""
            INSERT INTO build_reports ({Columns})
            VALUES (@id, @submission, @assignment, @student, @attempt, @name, @success,
                @status, @language, @summary, @checks, @log, @analyzed)
            ON CONFLICT (submission_id) DO NOTHING
            """);
        command.Parameters.AddWithValue("id", report.Id);
        command.Parameters.AddWithValue("submission", report.SubmissionId);
        command.Parameters.AddWithValue("assignment", report.AssignmentId);
        command.Parameters.AddWithValue("student", report.StudentName);
        command.Parameters.AddWithValue("attempt", report.AttemptNumber);
        command.Parameters.AddWithValue("name", report.OriginalFileName);
        command.Parameters.AddWithValue("success", report.IsSuccess);
        command.Parameters.AddWithValue("status", report.Status);
        command.Parameters.AddWithValue("language", report.DetectedLanguage);
        command.Parameters.AddWithValue("summary", report.Summary);
        command.Parameters.AddWithValue("checks", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(report.Checks, JsonOptions));
        command.Parameters.AddWithValue("log", report.BuildLog);
        command.Parameters.AddWithValue("analyzed", report.AnalyzedAt);
        if (await command.ExecuteNonQueryAsync(ct) == 1)
        {
            return (report, true);
        }

        BuildReportDto existing = await FindBySubmissionAsync(report.SubmissionId, ct)
            ?? throw new InvalidOperationException("The existing report could not be read.");
        return (existing, false);
    }

    public async Task<IReadOnlyList<BuildReportDto>> ListAsync(string assignmentId, CancellationToken ct)
    {
        await using NpgsqlCommand command = source.CreateCommand($"SELECT {Columns} FROM build_reports WHERE assignment_id = @assignment");
        command.Parameters.AddWithValue("assignment", assignmentId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct);
        var reports = new List<BuildReportDto>();
        while (await reader.ReadAsync(ct))
        {
            reports.Add(Read(reader));
        }
        return reports;
    }

    private async Task<BuildReportDto?> FindAsync(string sql, Guid id, CancellationToken ct)
    {
        await using NpgsqlCommand command = source.CreateCommand(sql);
        command.Parameters.AddWithValue("id", id);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader) : null;
    }

    private static BuildReportDto Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetInt32(4), reader.GetString(5),
        reader.GetBoolean(6), reader.GetString(7), reader.GetString(8), reader.GetString(9),
        JsonSerializer.Deserialize<RuleCheckDto[]>(reader.GetString(10), JsonOptions) ?? [], reader.GetString(11),
        reader.GetFieldValue<DateTimeOffset>(12));
}

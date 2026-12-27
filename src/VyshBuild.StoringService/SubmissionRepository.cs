using Npgsql;
using NpgsqlTypes;
using VyshBuild.Contracts;

namespace VyshBuild.StoringService;

internal sealed class SubmissionRepository(NpgsqlDataSource source) : ISubmissionRepository
{
    public const string Schema = """
        CREATE TABLE IF NOT EXISTS submissions (
            id UUID PRIMARY KEY,
            student_name VARCHAR(200) NOT NULL,
            assignment_id VARCHAR(100) NOT NULL,
            attempt_number INT NOT NULL,
            original_file_name VARCHAR(255) NOT NULL,
            content_type VARCHAR(100) NOT NULL,
            file_size_bytes BIGINT NOT NULL,
            sha256_hash CHAR(64) NOT NULL,
            storage_path TEXT NOT NULL,
            idempotency_key VARCHAR(100) UNIQUE,
            submitted_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
        );
        CREATE INDEX IF NOT EXISTS idx_submissions_assignment ON submissions (assignment_id);
        CREATE INDEX IF NOT EXISTS idx_submissions_student_assignment ON submissions (student_name, assignment_id);
        """;

    private const string Columns = """
        id, student_name, assignment_id, attempt_number, original_file_name, content_type,
        file_size_bytes, sha256_hash, submitted_at, storage_path, idempotency_key
        """;

    public async Task<Submission?> FindAsync(Guid id, CancellationToken ct)
    {
        await using NpgsqlCommand command = source.CreateCommand($"SELECT {Columns} FROM submissions WHERE id = @id");
        command.Parameters.AddWithValue("id", id);
        return await ReadOneAsync(command, ct);
    }

    public async Task<Submission?> FindByKeyAsync(string key, CancellationToken ct)
    {
        await using NpgsqlCommand command = source.CreateCommand($"SELECT {Columns} FROM submissions WHERE idempotency_key = @key");
        command.Parameters.AddWithValue("key", key);
        return await ReadOneAsync(command, ct);
    }

    public async Task<Submission> SaveAsync(Submission submission, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await source.OpenConnectionAsync(ct);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct);
        if (submission.IdempotencyKey is string key)
        {
            // Take key and attempt locks in this order; their namespaces never overlap.
            await using var check = new NpgsqlCommand($"""
                SELECT pg_advisory_xact_lock(1, hashtext(@key));
                SELECT {Columns} FROM submissions WHERE idempotency_key = @key;
                """, connection, transaction);
            check.Parameters.AddWithValue("key", key);
            await using NpgsqlDataReader reader = await check.ExecuteReaderAsync(ct);
            await reader.NextResultAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                return Read(reader);
            }
        }

        SubmissionMetadataDto item = submission.Metadata;
        await using var lockAttempt = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(2, hashtext(@student || chr(31) || @assignment))", connection, transaction);
        lockAttempt.Parameters.AddWithValue("student", item.StudentName);
        lockAttempt.Parameters.AddWithValue("assignment", item.AssignmentId);
        await lockAttempt.ExecuteNonQueryAsync(ct);

        await using var insert = new NpgsqlCommand($"""
            INSERT INTO submissions ({Columns})
            SELECT @id, @student::varchar, @assignment::varchar, COALESCE(MAX(attempt_number), 0) + 1, @name, @contentType,
                @size, @sha, @submitted, @path, @key
            FROM submissions WHERE student_name = @student AND assignment_id = @assignment
            RETURNING {Columns}
            """, connection, transaction);
        insert.Parameters.AddWithValue("id", item.Id);
        insert.Parameters.AddWithValue("student", item.StudentName);
        insert.Parameters.AddWithValue("assignment", item.AssignmentId);
        insert.Parameters.AddWithValue("name", item.OriginalFileName);
        insert.Parameters.AddWithValue("contentType", item.ContentType);
        insert.Parameters.AddWithValue("size", item.FileSizeBytes);
        insert.Parameters.AddWithValue("sha", item.Sha256Hash);
        insert.Parameters.AddWithValue("submitted", item.SubmittedAt);
        insert.Parameters.AddWithValue("path", submission.StoragePath);
        insert.Parameters.AddWithValue("key", NpgsqlDbType.Varchar, (object?)submission.IdempotencyKey ?? DBNull.Value);
        Submission saved = await ReadOneAsync(insert, ct) ?? throw new InvalidOperationException("Insert returned no submission.");
        try
        {
            await transaction.CommitAsync(ct);
        }
        catch (Exception error) when (error is NpgsqlException or OperationCanceledException)
        {
            throw new SubmissionCommitException(error);
        }
        return saved;
    }

    private static async Task<Submission?> ReadOneAsync(NpgsqlCommand command, CancellationToken ct)
    {
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader) : null;
    }

    private static Submission Read(NpgsqlDataReader reader) => new(
        new SubmissionMetadataDto(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3),
            reader.GetString(4), reader.GetString(5), reader.GetInt64(6), reader.GetString(7), reader.GetFieldValue<DateTimeOffset>(8)),
        reader.GetString(9), reader.IsDBNull(10) ? null : reader.GetString(10));
}

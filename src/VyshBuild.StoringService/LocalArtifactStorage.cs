using System.Security.Cryptography;

namespace VyshBuild.StoringService;

internal sealed class LocalArtifactStorage(IConfiguration config, ILogger<LocalArtifactStorage> logger) : IArtifactStorage
{
    private readonly string _root = Path.GetFullPath(config["Storage:RootPath"] ?? config["STORAGE_ROOT"] ?? "artifacts");

    public async Task<(string Path, string Hash, long Size)> SaveAsync(Guid id, Stream source, CancellationToken ct)
    {
        string name = $"{id}.bin";
        Directory.CreateDirectory(_root);
        var target = new FileStream(Path.Combine(_root, name), FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 81920, FileOptions.Asynchronous);
        try
        {
            await using (target)
            {
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                int read;
                while ((read = await source.ReadAsync(buffer, ct)) != 0)
                {
                    sha.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), ct);
                }
                return (name, Convert.ToHexStringLower(sha.GetHashAndReset()), target.Length);
            }
        }
        catch
        {
            Delete(name);
            throw;
        }
    }

    public Stream Open(string path) => new FileStream(Path.Combine(_root, path), FileMode.Open, FileAccess.Read,
        FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);

    public void Delete(string path)
    {
        try
        {
            File.Delete(Path.Combine(_root, path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "Could not remove unused artifact {Path}", path);
        }
    }

    public async Task CheckAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(_root);
        await using var probe = new FileStream(Path.Combine(_root, $".health-{Guid.NewGuid():N}"), FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        await probe.WriteAsync(new byte[] { 1 }, ct);
        await probe.FlushAsync(ct);
    }
}

using System.IO.Compression;
using System.IO.Hashing;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using VyshBuild.Contracts;

namespace VyshBuild.AnalysisService;

public interface IBuildRule
{
    RuleEvaluation Evaluate(ArtifactContext artifact);
}

public sealed record RuleEvaluation(bool Passed, string Message, bool Critical = true, bool Stop = false);

public sealed class ArtifactContext(string fileName, byte[] bytes, CancellationToken cancellationToken) : IDisposable
{
    private ZipArchive? _archive;

    public string FileName { get; } = fileName;
    public long Size => bytes.LongLength;
    public string Language { get; set; } = "Unknown";
    public CancellationToken CancellationToken { get; } = cancellationToken;
    public IReadOnlyList<SourceFile> Files { get; private set; } = [];

    internal void ReadSingleFile() => Files = [new SourceFile(FileName, () => new MemoryStream(bytes, writable: false))];

    internal bool ReadArchive()
    {
        const int maxEntries = 10_000;
        const long maxExpandedBytes = 64L * 1024 * 1024;
        _archive = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
        if (_archive.Entries.Count > maxEntries)
        {
            throw new InvalidDataException("The ZIP has too many entries.");
        }

        var files = new List<SourceFile>();
        var buffer = new byte[81920];
        long expandedBytes = 0;
        foreach (ZipArchiveEntry entry in _archive.Entries)
        {
            CancellationToken.ThrowIfCancellationRequested();
            string name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/'))
            {
                continue;
            }

            // Verify the entry payload, not just the ZIP directory. Nothing is extracted.
            using Stream stream = entry.Open();
            var crc = new Crc32();
            long length = 0;
            int read;
            while ((read = stream.Read(buffer)) > 0)
            {
                CancellationToken.ThrowIfCancellationRequested();
                expandedBytes += read;
                length += read;
                if (expandedBytes > maxExpandedBytes || length > entry.Length)
                {
                    throw new InvalidDataException("The ZIP exceeds the expanded size limit or has an invalid entry length.");
                }
                crc.Append(buffer.AsSpan(0, read));
            }
            if (length != entry.Length || crc.GetCurrentHashAsUInt32() != entry.Crc32)
            {
                throw new InvalidDataException("An entry has an invalid length or checksum.");
            }

            if (!SourceFile.HasSegment(name, "__MACOSX", ".git", ".DS_Store"))
            {
                files.Add(new SourceFile(name, entry.Open));
            }
        }
        Files = files;
        return Files.Count > 0;
    }

    public void Dispose() => _archive?.Dispose();
}

public sealed record SourceFile(string Path, Func<Stream> Open)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Extension => System.IO.Path.GetExtension(Name).ToLowerInvariant();
    public bool IsGenerated => HasSegment(Path, "bin", "obj", "node_modules");
    public bool IsSource => Extension is ".cs" or ".py" or ".cpp" or ".c";

    public bool HasText(CancellationToken ct)
    {
        using var reader = new StreamReader(Open());
        var buffer = new char[4096];
        int read;
        while ((read = reader.Read(buffer)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            for (int i = 0; i < read; i++)
            {
                if (!char.IsWhiteSpace(buffer[i]))
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal static bool HasSegment(string path, params string[] names) =>
        path.Split('/').Any(segment => names.Contains(segment, StringComparer.OrdinalIgnoreCase));
}

public sealed class NonEmptyArtifactRule : IBuildRule
{
    public RuleEvaluation Evaluate(ArtifactContext artifact) => artifact.Size switch
    {
        0 => new(false, "Empty file (0 KB)", Stop: true),
        > 50L * 1024 * 1024 => new(false, "Artifact exceeds 50 MB", Stop: true),
        _ => new(true, FormattableString.Invariant($"Artifact size: {artifact.Size / 1024.0:0.0} KB ({artifact.Size} bytes)"))
    };
}

public sealed class ArchiveFormatRule : IBuildRule
{
    public RuleEvaluation Evaluate(ArtifactContext artifact)
    {
        switch (Path.GetExtension(artifact.FileName).ToLowerInvariant())
        {
            case ".cs" or ".py" or ".cpp":
                artifact.ReadSingleFile();
                return new(true, "Recognized single-file source submission");
            case ".zip":
                try
                {
                    return artifact.ReadArchive()
                        ? new(true, "Readable ZIP archive")
                        : new(false, "Empty ZIP archive (no usable files)", Stop: true);
                }
                catch (Exception error) when (error is InvalidDataException or IOException or NotSupportedException)
                {
                    return new(false, "Corrupted, unsupported or oversized ZIP archive", Stop: true);
                }
            default:
                return new(false, "Expected a ZIP or a single .cs, .py or .cpp source file", Stop: true);
        }
    }
}

public sealed class NotReadmeOnlyRule : IBuildRule
{
    public RuleEvaluation Evaluate(ArtifactContext artifact) => artifact.Files.All(IsDocumentation)
        ? new(false, "Archive contains only documentation/README without source code")
        : new(true, "Artifact contains files beyond documentation");

    private static bool IsDocumentation(SourceFile file) =>
        file.Extension is ".md" or ".markdown" or ".txt" or ".rst" or ".adoc" or ".pdf" or ".doc" or ".docx" ||
        file.Name.Equals("README", StringComparison.OrdinalIgnoreCase) ||
        file.Name.Equals("LICENSE", StringComparison.OrdinalIgnoreCase) ||
        file.Name.Equals("CHANGELOG", StringComparison.OrdinalIgnoreCase);
}

public sealed class ProjectManifestAndEntrypointRule : IBuildRule
{
    public RuleEvaluation Evaluate(ArtifactContext artifact)
    {
        SourceFile[] files = artifact.Files.Where(file => !file.IsGenerated).ToArray();
        CancellationToken ct = artifact.CancellationToken;
        bool HasFile(string name) => files.Any(file => file.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        // Prefer explicit project manifests to incidental Python scripts in a mixed archive.
        if (files.Any(file => file.Extension == ".csproj"))
        {
            artifact.Language = "CSharp";
            return files.Any(file => file.Extension == ".csproj" && HasTargetFramework(file)) &&
                   files.Any(file => file.Extension == ".cs" && file.HasText(ct))
                ? new(true, "Valid C# project (.csproj with TargetFramework and non-empty .cs source)")
                : new(false, "C# requires a valid .csproj with TargetFramework and non-empty .cs source");
        }
        if (HasFile("CMakeLists.txt") || HasFile("Makefile"))
        {
            artifact.Language = "Cpp";
            return files.Any(file => file.Extension is ".c" or ".cpp" && HasMain(file, ct))
                ? new(true, "C/C++ manifest and main entrypoint found")
                : new(false, "C/C++ requires a .c or .cpp source file containing main(");
        }
        if (files.Any(file => file.Extension == ".py"))
        {
            artifact.Language = "Python";
            bool dependenciesOk = files.Where(file => file.Name.Equals("requirements.txt", StringComparison.OrdinalIgnoreCase) ||
                file.Name.Equals("pyproject.toml", StringComparison.OrdinalIgnoreCase)).All(file => file.HasText(ct));
            return dependenciesOk && files.Any(file => file.Extension == ".py" && file.HasText(ct))
                ? new(true, "Non-empty Python source found; any dependency manifests are non-empty")
                : new(false, "Python requires non-empty .py source and non-empty dependency manifests when present");
        }
        if (files.Any(file => file.Extension == ".cs"))
        {
            artifact.Language = "CSharp";
            return new(false, "C# requires a .csproj with TargetFramework");
        }
        if (files.Any(file => file.Extension is ".c" or ".cpp"))
        {
            artifact.Language = "Cpp";
            return new(false, "C/C++ requires CMakeLists.txt or Makefile");
        }
        return new(false, "No recognizable build manifest or entrypoint (.csproj, Makefile/CMakeLists.txt, or .py entrypoint) found");
    }

    private static bool HasTargetFramework(SourceFile file)
    {
        try
        {
            using Stream stream = file.Open();
            using XmlReader reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                MaxCharactersInDocument = 1024 * 1024
            });
            XDocument document = XDocument.Load(reader);
            return document.Root?.Name.LocalName == "Project" && document.Descendants().Any(element =>
                element.Name.LocalName == "TargetFramework" && !string.IsNullOrWhiteSpace(element.Value));
        }
        catch (XmlException)
        {
            return false;
        }
    }

    private static bool HasMain(SourceFile file, CancellationToken ct)
    {
        using var reader = new StreamReader(file.Open());
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            ct.ThrowIfCancellationRequested();
            if (Regex.IsMatch(line, @"\bmain\s*\("))
            {
                return true;
            }
        }
        return false;
    }
}

public sealed class CleanSourceTreeRule(bool strict = false) : IBuildRule
{
    public RuleEvaluation Evaluate(ArtifactContext artifact)
    {
        if (!artifact.Files.Any(file => file.IsGenerated))
        {
            return new(true, "No bin, obj or node_modules files found", Critical: false);
        }

        if (!artifact.Files.Any(file => !file.IsGenerated && file.IsSource && file.HasText(artifact.CancellationToken)))
        {
            return new(false, "Generated folders are present and no actual source exists outside them");
        }
        return new(false, "Generated files found in bin, obj or node_modules", Critical: strict);
    }
}

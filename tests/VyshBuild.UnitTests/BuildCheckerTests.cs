using System.IO.Compression;
using System.Text;
using VyshBuild.AnalysisService;

namespace VyshBuild.UnitTests;

public sealed class BuildCheckerTests
{
    [Fact]
    public void EmptyFileStopsAtSizeCheck()
    {
        BuildVerdict result = TestData.CreateChecker().Check("empty.zip", []);

        Assert.False(result.IsSuccess);
        Assert.Equal("Empty file (0 KB)", Assert.Single(result.Checks).Message);
        Assert.Contains("[STEP 1/5]", result.Log);
    }

    [Fact]
    public void CorruptedZipFailsFormatCheck()
    {
        BuildVerdict result = TestData.CreateChecker().Check("broken.zip", [1, 2, 3]);

        Assert.False(result.IsSuccess);
        Assert.Equal(nameof(ArchiveFormatRule), result.Checks.Last().RuleName);
        Assert.False(result.Checks.Last().Passed);
    }

    [Fact]
    public void EmptyZipFailsFormatCheck()
    {
        BuildVerdict result = TestData.CreateChecker().Check("empty.zip", Zip());

        Assert.False(result.IsSuccess);
        Assert.Contains("Empty ZIP", result.Summary);
    }

    [Fact]
    public void ZipWithCorruptedEntryPayloadFailsFormatCheck()
    {
        byte[] bytes = Zip(("main.py", "print('hello')"));
        int start = bytes.AsSpan().IndexOf("print('hello')"u8);
        Assert.True(start >= 0);
        bytes[start] = (byte)'x';

        BuildVerdict result = TestData.CreateChecker().Check("tampered.zip", bytes);

        Assert.False(result.IsSuccess);
        Assert.Equal(nameof(ArchiveFormatRule), result.Checks.Last().RuleName);
    }

    [Fact]
    public void ReadmeOnlyIgnoresArchiveNoise()
    {
        BuildVerdict result = TestData.CreateChecker().Check("docs.zip", Zip(("README.md", "# Instructions"),
            ("__MACOSX/ignored.py", "print(1)"), (".git/test.cs", "ignored"), (".DS_Store", "ignored")));

        Assert.False(result.IsSuccess);
        Assert.Contains("only documentation/README", result.Summary);
    }

    [Fact]
    public void CSharpProjectWithTargetFrameworkAndSourcePasses()
    {
        BuildVerdict result = TestData.CreateChecker().Check("project.zip", Zip(
            ("src/App.csproj", "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"),
            ("src/Program.cs", "Console.WriteLine(1);")));

        Assert.True(result.IsSuccess);
        Assert.Equal("CSharp", result.Language);
        Assert.All(result.Checks, check => Assert.True(check.Passed));
    }

    [Theory]
    [InlineData("<Project><TargetFramework>")]
    [InlineData("<Project />")]
    [InlineData("<!DOCTYPE Project SYSTEM 'external.dtd'><Project><TargetFramework>net10.0</TargetFramework></Project>")]
    public void InvalidCSharpManifestFails(string manifest)
    {
        BuildVerdict result = TestData.CreateChecker().Check("project.zip", Zip(("App.csproj", manifest), ("App.cs", "// source")));

        Assert.False(result.IsSuccess);
        Assert.Equal("CSharp", result.Language);
    }

    [Fact]
    public void PythonWorksBothInZipAndAsSingleFile()
    {
        BuildChecker checker = TestData.CreateChecker();
        BuildVerdict zip = checker.Check("project.zip", Zip(("main.py", "print(1)"), ("requirements.txt", "pytest")));
        BuildVerdict single = checker.Check("main.py", Encoding.UTF8.GetBytes("print(1)"));

        Assert.All(new[] { zip, single }, result =>
        {
            Assert.True(result.IsSuccess);
            Assert.Equal("Python", result.Language);
        });
    }

    [Theory]
    [InlineData("   ", "pytest")]
    [InlineData("print(1)", " \n ")]
    public void PythonRequiresNonWhitespaceSourceAndDependencies(string source, string dependencies)
    {
        BuildVerdict result = TestData.CreateChecker().Check("project.zip", Zip(("main.py", source), ("requirements.txt", dependencies)));

        Assert.False(result.IsSuccess);
        Assert.Equal("Python", result.Language);
    }

    [Theory]
    [InlineData("int main() { return 0; }", true)]
    [InlineData("void helper() { }", false)]
    public void CppNeedsManifestAndMain(string source, bool passes)
    {
        BuildVerdict result = TestData.CreateChecker().Check("project.zip", Zip(("Makefile", "all:"), ("main.cpp", source)));

        Assert.Equal(passes, result.IsSuccess);
        Assert.Equal("Cpp", result.Language);
    }

    [Theory]
    [InlineData(false, true, "WARN")]
    [InlineData(true, false, "FAIL")]
    public void GeneratedFilesCanBeWarningOrFailure(bool strict, bool passes, string logLevel)
    {
        BuildVerdict result = TestData.CreateChecker(strict).Check("project.zip", Zip(("main.py", "print(1)"), ("dist/obj/output.bin", "data")));

        Assert.Equal(passes, result.IsSuccess);
        Assert.False(result.Checks.Last().Passed);
        Assert.Contains($"... {logLevel}", result.Log);
    }

    [Fact]
    public void GeneratedSourceAloneNeverPasses()
    {
        BuildVerdict result = TestData.CreateChecker().Check("project.zip", Zip(("obj/main.py", "print(1)")));

        Assert.False(result.IsSuccess);
        Assert.Contains("no actual source exists outside", result.Checks.Last().Message);
    }

    private static byte[] Zip(params (string Name, string Text)[] files)
    {
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in files)
            {
                using Stream entry = archive.CreateEntry(file.Name, CompressionLevel.NoCompression).Open();
                entry.Write(Encoding.UTF8.GetBytes(file.Text));
            }
        }
        return bytes.ToArray();
    }
}

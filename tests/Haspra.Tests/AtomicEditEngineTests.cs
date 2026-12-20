using System.Text;
using Haspra.Core.Common;
using Haspra.Execution;
using Haspra.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Haspra.Tests;

public sealed class AtomicEditEngineTests : IDisposable
{
    private readonly TestWorkspaceFixture _fixture = new();

    private (ServiceProvider Provider, AtomicEditEngine Engine) CreateEngine()
    {
        var sp = _fixture.BuildServices();
        var engine = new AtomicEditEngine(
            sp.GetRequiredService<IWorkspacePathGuard>(),
            sp.GetRequiredService<ISpillCacheStore>(),
            sp.GetRequiredService<IOutputRedactor>(),
            NullLogger<AtomicEditEngine>.Instance);
        return (sp, engine);
    }

    [Fact]
    public async Task MultiFileAtomicEditCreateOverwriteDelete_SucceedsAndReturnsNewHashes()
    {
        var existingEditPath = Path.Combine(_fixture.WorkspaceDir, "src", "App.cs");
        var existingOverwritePath = Path.Combine(_fixture.WorkspaceDir, "src", "Config.txt");
        var existingDeletePath = Path.Combine(_fixture.WorkspaceDir, "src", "Obsolete.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(existingEditPath)!);

        await File.WriteAllTextAsync(existingEditPath, "line1\nvar version = 1;\nline3\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(existingOverwritePath, "old-config\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(existingDeletePath, "delete-me-line-1\ndelete-me-line-2\n", new UTF8Encoding(false));

        var (sp, engine) = CreateEngine();
        using var _ = sp;

        var ops = new List<EditFileOperationSpec>
        {
            new("src/App.cs", "edit", Hunks: [new EditHunkSpec("var version = 1;", "var version = 2;")]),
            new("src/NewDir/NewFile.cs", "create", Content: "namespace Demo;\npublic class Added {}\n"),
            new("src/Config.txt", "overwrite", Content: "new-config\n"),
            new("src/Obsolete.txt", "delete")
        };

        var prep = await engine.PrepareAsync(_fixture.WorkspaceDir, ops);
        Assert.True(prep.IsSuccess, prep.Error?.Message);
        Assert.Equal("DELETE", prep.Value!.ApprovalPayload.DominantOp);
        Assert.True(prep.Value.ApprovalPayload.AtomicPreCheckOk);
        Assert.Equal(4, prep.Value.Files.Count);
        Assert.NotNull(prep.Value.ApprovalPayload.Files[3].DeletePreviewLines);
        Assert.Contains("delete-me-line-1", prep.Value.ApprovalPayload.Files[3].DeletePreviewLines!);

        var commit = await engine.CommitAsync("demo", _fixture.WorkspaceDir, prep.Value);
        Assert.True(commit.IsSuccess, commit.Error?.Message);
        Assert.Equal(4, commit.Value!.Files.Count);

        Assert.Equal("line1\nvar version = 2;\nline3\n", await File.ReadAllTextAsync(existingEditPath));
        Assert.Equal("namespace Demo;\npublic class Added {}\n",
            await File.ReadAllTextAsync(Path.Combine(_fixture.WorkspaceDir, "src", "NewDir", "NewFile.cs")));
        Assert.Equal("new-config\n", await File.ReadAllTextAsync(existingOverwritePath));
        Assert.False(File.Exists(existingDeletePath));
        Assert.StartsWith("sha256:", commit.Value.Files[0].NewFileHash);
        Assert.Null(commit.Value.Files[3].NewFileHash);
    }

    [Fact]
    public async Task CrlfFileWithUtf8Bom_MatchesLfHunk_AndPreservesCrlfAndBom()
    {
        var path = Path.Combine(_fixture.WorkspaceDir, "WindowsBom.cs");
        var originalText = "using System;\r\npublic class Demo\r\n{\r\n    public int Value => 1;\r\n}\r\n";
        await File.WriteAllTextAsync(path, originalText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var (sp, engine) = CreateEngine();
        using var _ = sp;

        // Payload uses LF only (as LLMs typically emit)
        var ops = new List<EditFileOperationSpec>
        {
            new("WindowsBom.cs", "edit", Hunks:
            [
                new EditHunkSpec("{\n    public int Value => 1;\n}", "{\n    public int Value => 42;\n}")
            ])
        };

        var prep = await engine.PrepareAsync(_fixture.WorkspaceDir, ops);
        Assert.True(prep.IsSuccess, prep.Error?.Message);
        Assert.Equal("CRLF", prep.Value!.ApprovalPayload.Files[0].LineEnding);
        Assert.Equal("UTF-8 BOM", prep.Value.ApprovalPayload.Files[0].Encoding);

        var commit = await engine.CommitAsync("demo", _fixture.WorkspaceDir, prep.Value);
        Assert.True(commit.IsSuccess, commit.Error?.Message);

        var rawBytes = await File.ReadAllBytesAsync(path);
        // UTF-8 BOM preserved
        Assert.True(rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF);
        var decoded = new UTF8Encoding(false).GetString(rawBytes, 3, rawBytes.Length - 3);
        Assert.Equal("using System;\r\npublic class Demo\r\n{\r\n    public int Value => 42;\r\n}\r\n", decoded);
    }

    [Fact]
    public async Task MultiHunkBottomToTop_AppliesCleanly_AndRejectsOverlappingHunks()
    {
        var path = Path.Combine(_fixture.WorkspaceDir, "Multi.txt");
        await File.WriteAllTextAsync(path, "alpha\nbeta\ngamma\ndelta\nepsilon\n", new UTF8Encoding(false));

        var (sp, engine) = CreateEngine();
        using var _ = sp;

        // Overlapping hunks must be rejected with OVERLAPPING_HUNKS
        var overlapOps = new List<EditFileOperationSpec>
        {
            new("Multi.txt", "edit", Hunks:
            [
                new EditHunkSpec("alpha\nbeta", "A\nB"),
                new EditHunkSpec("beta\ngamma", "B2\nG2")
            ])
        };

        var overlapPrep = await engine.PrepareAsync(_fixture.WorkspaceDir, overlapOps);
        Assert.True(overlapPrep.IsFailure);
        Assert.Equal(HaspraErrorCodes.OverlappingHunks, overlapPrep.Error!.ErrorCode);

        // Non-overlapping multi-hunk in arbitrary order (bottom hunk listed first, top second)
        var validOps = new List<EditFileOperationSpec>
        {
            new("Multi.txt", "edit", Hunks:
            [
                new EditHunkSpec("delta", "DELTA_LONG_REPLACEMENT\nEXTRA_LINE"),
                new EditHunkSpec("alpha", "ALPHA_1")
            ])
        };

        var validPrep = await engine.PrepareAsync(_fixture.WorkspaceDir, validOps);
        Assert.True(validPrep.IsSuccess, validPrep.Error?.Message);

        var commit = await engine.CommitAsync("demo", _fixture.WorkspaceDir, validPrep.Value!);
        Assert.True(commit.IsSuccess, commit.Error?.Message);
        Assert.Equal("ALPHA_1\nbeta\ngamma\nDELTA_LONG_REPLACEMENT\nEXTRA_LINE\nepsilon\n",
            await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task AmbiguousTarget_TargetNotFound_LineBoundsDisambiguation_AndReplaceAll()
    {
        var path = Path.Combine(_fixture.WorkspaceDir, "Repeat.txt");
        await File.WriteAllTextAsync(path, "token = 1\nkeep = 0\ntoken = 1\nend = 9\n", new UTF8Encoding(false));

        var (sp, engine) = CreateEngine();
        using var _ = sp;

        // Ambiguous without bounds or replaceAll
        var amb = await engine.PrepareAsync(_fixture.WorkspaceDir,
            [new("Repeat.txt", "edit", Hunks: [new EditHunkSpec("token = 1", "token = 2")])]);
        Assert.True(amb.IsFailure);
        Assert.Equal(HaspraErrorCodes.AmbiguousHunkTarget, amb.Error!.ErrorCode);

        // Missing target
        var missing = await engine.PrepareAsync(_fixture.WorkspaceDir,
            [new("Repeat.txt", "edit", Hunks: [new EditHunkSpec("nonexistent", "x")])]);
        Assert.True(missing.IsFailure);
        Assert.Equal(HaspraErrorCodes.HunkTargetNotFound, missing.Error!.ErrorCode);

        // Disambiguated with 1-based line bounds (only line 3)
        var bounded = await engine.PrepareAsync(_fixture.WorkspaceDir,
            [new("Repeat.txt", "edit", Hunks: [new EditHunkSpec("token = 1", "token = 2", StartLine: 3, EndLine: 3)])]);
        Assert.True(bounded.IsSuccess, bounded.Error?.Message);
        var commitBounded = await engine.CommitAsync("demo", _fixture.WorkspaceDir, bounded.Value!);
        Assert.True(commitBounded.IsSuccess);
        Assert.Equal("token = 1\nkeep = 0\ntoken = 2\nend = 9\n", await File.ReadAllTextAsync(path));

        // ReplaceAll replaces every occurrence
        await File.WriteAllTextAsync(path, "foo\nbar\nfoo\n", new UTF8Encoding(false));
        var repAll = await engine.PrepareAsync(_fixture.WorkspaceDir,
            [new("Repeat.txt", "edit", Hunks: [new EditHunkSpec("foo", "baz", ReplaceAll: true)])]);
        Assert.True(repAll.IsSuccess, repAll.Error?.Message);
        var commitAll = await engine.CommitAsync("demo", _fixture.WorkspaceDir, repAll.Value!);
        Assert.True(commitAll.IsSuccess);
        Assert.Equal("baz\nbar\nbaz\n", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task Preconditions_FileAlreadyExists_FileNotFound_DirectoryDeleteForbidden_Duplicate_Binary()
    {
        var existingFile = Path.Combine(_fixture.WorkspaceDir, "exists.txt");
        var subDir = Path.Combine(_fixture.WorkspaceDir, "subdir");
        var binaryFile = Path.Combine(_fixture.WorkspaceDir, "blob.bin");
        await File.WriteAllTextAsync(existingFile, "hello\n");
        Directory.CreateDirectory(subDir);
        await File.WriteAllBytesAsync(binaryFile, [0x48, 0x65, 0x00, 0xFF, 0x10]);

        var (sp, engine) = CreateEngine();
        using var _ = sp;

        // create on existing -> FILE_ALREADY_EXISTS
        var rCreate = await engine.PrepareAsync(_fixture.WorkspaceDir,
            [new("exists.txt", "create", Content: "abc")]);
        Assert.Equal(HaspraErrorCodes.FileAlreadyExists, rCreate.Error!.ErrorCode);

        // edit on missing -> FILE_NOT_FOUND
        var rEditMissing = await engine.PrepareAsync(_fixture.WorkspaceDir,
            [new("nope.txt", "edit", Hunks: [new EditHunkSpec("a", "b")])]);
        Assert.Equal(HaspraErrorCodes.FileNotFound, rEditMissing.Error!.ErrorCode);

        // delete on missing -> FILE_NOT_FOUND
        var rDelMissing = await engine.PrepareAsync(_fixture.WorkspaceDir,
            [new("nope.txt", "delete")]);
        Assert.Equal(HaspraErrorCodes.FileNotFound, rDelMissing.Error!.ErrorCode);

        // delete on directory -> DIRECTORY_DELETE_FORBIDDEN
        var rDelDir = await engine.PrepareAsync(_fixture.WorkspaceDir,
            [new("subdir", "delete")]);
        Assert.Equal(HaspraErrorCodes.DirectoryDeleteForbidden, rDelDir.Error!.ErrorCode);

        // duplicate path in same batch -> VALIDATION_FAILED
        var rDup = await engine.PrepareAsync(_fixture.WorkspaceDir,
        [
            new("exists.txt", "overwrite", Content: "1"),
            new("./exists.txt", "overwrite", Content: "2")
        ]);
        Assert.Equal(HaspraErrorCodes.ValidationFailed, rDup.Error!.ErrorCode);

        // binary file -> BINARY_FILE_UNSUPPORTED
        var rBin = await engine.PrepareAsync(_fixture.WorkspaceDir,
            [new("blob.bin", "edit", Hunks: [new EditHunkSpec("He", "Hi")])]);
        Assert.Equal(HaspraErrorCodes.BinaryFileUnsupported, rBin.Error!.ErrorCode);

        // secret file -> SECRET_DENIED
        var rSecret = await engine.PrepareAsync(_fixture.WorkspaceDir,
            [new(".env", "create", Content: "KEY=1")]);
        Assert.Equal(HaspraErrorCodes.SecretDenied, rSecret.Error!.ErrorCode);
    }

    [Fact]
    public async Task ToctouConflict_ReturnsConflictModifiedOnDisk_WithoutOverwritingExternalChanges()
    {
        var path = Path.Combine(_fixture.WorkspaceDir, "Race.cs");
        await File.WriteAllTextAsync(path, "var x = 1;\n", new UTF8Encoding(false));

        var (sp, engine) = CreateEngine();
        using var _ = sp;

        var prep = await engine.PrepareAsync(_fixture.WorkspaceDir,
            [new("Race.cs", "edit", Hunks: [new EditHunkSpec("var x = 1;", "var x = 2;")])]);
        Assert.True(prep.IsSuccess);

        // Simulate user modifying the file on disk while waiting at Gate 4
        await File.WriteAllTextAsync(path, "var x = 999; // user edit\n", new UTF8Encoding(false));

        var commit = await engine.CommitAsync("demo", _fixture.WorkspaceDir, prep.Value!);
        Assert.True(commit.IsFailure);
        Assert.Equal(HaspraErrorCodes.ConflictModifiedOnDisk, commit.Error!.ErrorCode);
        Assert.True(commit.Error.Retryable);

        // Disk still has the user's change untouched
        Assert.Equal("var x = 999; // user edit\n", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task MidBatchIoFailure_RollsBackPriorCommittedFiles_AndLeavesNoTempArtifacts()
    {
        var file1 = Path.Combine(_fixture.WorkspaceDir, "f1.txt");
        var file2 = Path.Combine(_fixture.WorkspaceDir, "f2.txt");
        var file3 = Path.Combine(_fixture.WorkspaceDir, "f3.txt");
        await File.WriteAllTextAsync(file1, "orig-1\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(file2, "orig-2\n", new UTF8Encoding(false));

        var (sp, engine) = CreateEngine();
        using var _ = sp;

        var prep = await engine.PrepareAsync(_fixture.WorkspaceDir,
        [
            new("f1.txt", "edit", Hunks: [new EditHunkSpec("orig-1", "mutated-1")]),
            new("f3.txt", "create", Content: "brand-new-3\n"),
            new("f2.txt", "edit", Hunks: [new EditHunkSpec("orig-2", "mutated-2")])
        ]);
        Assert.True(prep.IsSuccess, prep.Error?.Message);

        // Simulate I/O crash right before committing the 3rd file (index 2)
        engine.BeforeCommitFileHook = (_, index) =>
        {
            if (index == 2) throw new IOException("Simulated disk lock on f2.txt");
            return Task.CompletedTask;
        };

        var commit = await engine.CommitAsync("demo", _fixture.WorkspaceDir, prep.Value!);
        Assert.True(commit.IsFailure);
        Assert.Equal(HaspraErrorCodes.AtomicCommitFailed, commit.Error!.ErrorCode);

        // File 1 must be rolled back to orig-1, newly created File 3 must be deleted, File 2 untouched
        Assert.Equal("orig-1\n", await File.ReadAllTextAsync(file1));
        Assert.Equal("orig-2\n", await File.ReadAllTextAsync(file2));
        Assert.False(File.Exists(file3));

        // Zero leftover .tmp or .bak files
        var leftovers = Directory.GetFiles(_fixture.WorkspaceDir, "*.haspra.*");
        Assert.Empty(leftovers);
    }

    [Fact]
    public async Task DryRunPrepare_ReturnsUnifiedDiffPreview_WithoutMutatingDisk()
    {
        var path = Path.Combine(_fixture.WorkspaceDir, "Preview.cs");
        await File.WriteAllTextAsync(path, "public class A { int x = 1; }\n", new UTF8Encoding(false));

        var (sp, engine) = CreateEngine();
        using var _ = sp;

        var prep = await engine.PrepareAsync(_fixture.WorkspaceDir,
            [new("Preview.cs", "edit", Hunks: [new EditHunkSpec("int x = 1;", "int x = 2;")])]);
        Assert.True(prep.IsSuccess);
        Assert.Contains("--- a/Preview.cs", prep.Value!.DiffPreview);
        Assert.Contains("+++ b/Preview.cs", prep.Value.DiffPreview);
        Assert.Contains("-public class A { int x = 1; }", prep.Value.DiffPreview);
        Assert.Contains("+public class A { int x = 2; }", prep.Value.DiffPreview);

        // PrepareAsync never modifies disk
        Assert.Equal("public class A { int x = 1; }\n", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task PrepareAsync_RedactsSecretsInDiffLinesAndDeletePreview_WhileWritingIntactContentToDisk()
    {
        var editPath = Path.Combine(_fixture.WorkspaceDir, "notes.txt");
        var delPath = Path.Combine(_fixture.WorkspaceDir, "old-notes.txt");
        await File.WriteAllTextAsync(editPath, "header=none\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(delPath, "token=haspra_code_DeleteSecret987654\nAuthorization: Bearer top-secret-jwt\n", new UTF8Encoding(false));

        var (sp, engine) = CreateEngine();
        using var _ = sp;

        var secretLine = "pat=haspra_live_Secret1234567890 auth=Authorization: Bearer abc_secret_val poll=haspra_poll_PollToken999";
        var prep = await engine.PrepareAsync(_fixture.WorkspaceDir,
        [
            new("notes.txt", "edit", Hunks: [new EditHunkSpec("header=none", secretLine)]),
            new("old-notes.txt", "delete")
        ]);

        Assert.True(prep.IsSuccess, prep.Error?.Message);

        // ApprovalPayload DiffLines & DeletePreviewLines & DiffPreview MUST be redacted
        var editDto = prep.Value!.ApprovalPayload.Files[0];
        var allDiffText = string.Join("\n", editDto.DiffLines!.Select(l => l.Text));
        Assert.DoesNotContain("haspra_live_Secret1234567890", allDiffText);
        Assert.DoesNotContain("abc_secret_val", allDiffText);
        Assert.DoesNotContain("haspra_poll_PollToken999", allDiffText);
        Assert.Contains("[REDACTED]", allDiffText);

        var delDto = prep.Value.ApprovalPayload.Files[1];
        var allDelPreview = string.Join("\n", delDto.DeletePreviewLines!);
        Assert.DoesNotContain("haspra_code_DeleteSecret987654", allDelPreview);
        Assert.DoesNotContain("top-secret-jwt", allDelPreview);
        Assert.Contains("[REDACTED]", allDelPreview);

        Assert.DoesNotContain("haspra_live_Secret1234567890", prep.Value.DiffPreview);
        Assert.DoesNotContain("haspra_code_DeleteSecret987654", prep.Value.DiffPreview);

        // Disk write MUST remain intact (unredacted)
        var commit = await engine.CommitAsync("demo", _fixture.WorkspaceDir, prep.Value);
        Assert.True(commit.IsSuccess, commit.Error?.Message);
        var diskText = await File.ReadAllTextAsync(editPath);
        Assert.Equal(secretLine + "\n", diskText);
    }

    [Fact]
    public async Task CommitAsync_CancellationMidBatch_RollsBackPriorCommittedFiles()
    {
        var file1 = Path.Combine(_fixture.WorkspaceDir, "cancel-1.txt");
        var file2 = Path.Combine(_fixture.WorkspaceDir, "cancel-2.txt");
        await File.WriteAllTextAsync(file1, "original-1\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(file2, "original-2\n", new UTF8Encoding(false));

        var (sp, engine) = CreateEngine();
        using var _ = sp;

        var prep = await engine.PrepareAsync(_fixture.WorkspaceDir,
        [
            new("cancel-1.txt", "edit", Hunks: [new EditHunkSpec("original-1", "changed-1")]),
            new("cancel-2.txt", "edit", Hunks: [new EditHunkSpec("original-2", "changed-2")])
        ]);
        Assert.True(prep.IsSuccess, prep.Error?.Message);

        using var cts = new CancellationTokenSource();
        engine.BeforeCommitFileHook = (_, index) =>
        {
            if (index == 1)
            {
                cts.Cancel();
                cts.Token.ThrowIfCancellationRequested();
            }

            return Task.CompletedTask;
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            engine.CommitAsync("demo", _fixture.WorkspaceDir, prep.Value!, cts.Token));

        // File 1 MUST be rolled back to original-1; File 2 untouched; zero temp/bak leftovers
        Assert.Equal("original-1\n", await File.ReadAllTextAsync(file1));
        Assert.Equal("original-2\n", await File.ReadAllTextAsync(file2));
        Assert.Empty(Directory.GetFiles(_fixture.WorkspaceDir, "*.haspra.*"));
    }

    [Fact]
    public async Task ToctouOversizedFileOnDisk_ReturnsConflictModifiedOnDisk_WithoutModifyingFile()
    {
        var path = Path.Combine(_fixture.WorkspaceDir, "GrowRace.txt");
        await File.WriteAllTextAsync(path, "hello = 1\n", new UTF8Encoding(false));

        var (sp, engine) = CreateEngine();
        using var _ = sp;

        var prep = await engine.PrepareAsync(_fixture.WorkspaceDir,
            [new("GrowRace.txt", "edit", Hunks: [new EditHunkSpec("hello = 1", "hello = 2")])]);
        Assert.True(prep.IsSuccess, prep.Error?.Message);

        // Simulate external process replacing the target file with an oversized payload > MaxEditFileBytes
        var oversizedBytes = new byte[AtomicEditEngine.MaxEditFileBytes + 1024];
        Array.Fill(oversizedBytes, (byte)'A');
        await File.WriteAllBytesAsync(path, oversizedBytes);

        var commit = await engine.CommitAsync("demo", _fixture.WorkspaceDir, prep.Value!);
        Assert.True(commit.IsFailure);
        Assert.Equal(HaspraErrorCodes.ConflictModifiedOnDisk, commit.Error!.ErrorCode);
        Assert.Equal(5, commit.Error.Gate);
        Assert.True(commit.Error.Retryable);

        // Oversized file on disk remains untouched and zero temp/bak files are created
        Assert.Equal(oversizedBytes.LongLength, new FileInfo(path).Length);
        Assert.Empty(Directory.GetFiles(_fixture.WorkspaceDir, "*.haspra.*"));
    }

    public void Dispose() => _fixture.Dispose();
}

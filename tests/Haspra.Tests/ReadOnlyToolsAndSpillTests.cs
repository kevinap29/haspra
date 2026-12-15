using System.Text;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Features.McpTools;
using Haspra.Core.Mediator;
using Haspra.Execution;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Haspra.Tests;

public sealed class ReadOnlyToolsAndSpillTests : IDisposable
{
    private readonly TestWorkspaceFixture _fixture = new();

    [Fact]
    public async Task SixReadOnlyTools_HappyPath_AndSpillPagination()
    {
        var srcDir = Path.Combine(_fixture.WorkspaceDir, "src");
        Directory.CreateDirectory(srcDir);
        await File.WriteAllTextAsync(Path.Combine(srcDir, "Sample.cs"), """
            namespace Demo;
            public sealed class Greeter
            {
                public string Hello(string name)
                {
                    return $"Hello {name}";
                }
            }
            """);

        var sb = new StringBuilder();
        for (var i = 1; i <= 400; i++)
            sb.AppendLine($"Line {i:000}: 🚀 Haspra UTF-8 boundary check — payload text 0123456789abcdef");
        await File.WriteAllTextAsync(Path.Combine(srcDir, "Large.txt"), sb.ToString(), Encoding.UTF8);

        var rulesDir = Path.Combine(_fixture.SdlcDir, "plugins", "antigravity-sdlc", "rules");
        Directory.CreateDirectory(rulesDir);
        await File.WriteAllTextAsync(Path.Combine(rulesDir, "ENGINEERING_RULES.md"), "# Engineering Rules\nAlways test.");

        using var sp = _fixture.BuildServices();
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        var wsRes = await mediator.SendAsync(new ListWorkspacesQuery());
        Assert.True(wsRes.IsSuccess);
        Assert.Equal("demo", Assert.Single(wsRes.Value!.Workspaces).Alias);

        var searchRes = await mediator.SendAsync(new BatchSearchQuery("demo", [new BatchSearchQueryItem("text", "Greeter")]));
        Assert.True(searchRes.IsSuccess);
        Assert.True(searchRes.Value!.Results[0].MatchCount >= 1);

        var outlineRes = await mediator.SendAsync(new QuickOutlineQuery("demo", ["src/Sample.cs"]));
        Assert.True(outlineRes.IsSuccess);
        var fileOutline = Assert.Single(outlineRes.Value!.Files);
        Assert.Equal("csharp", fileOutline.Language);
        Assert.Contains(fileOutline.Symbols, s => s.Name == "Greeter" && s.Kind == "class");
        Assert.Contains(fileOutline.Symbols, s => s.Name == "Hello" && s.Kind == "method");

        var bigReadRes = await mediator.SendAsync(new ReadSlicesQuery(
            Workspace: "demo", Slices: [new FileSliceRequest("src/Large.txt", 1, 400)]));
        Assert.True(bigReadRes.IsSuccess);
        Assert.True(bigReadRes.Value!.Truncated);
        Assert.False(string.IsNullOrWhiteSpace(bigReadRes.Value.SpillId));
        Assert.True(Encoding.UTF8.GetByteCount(bigReadRes.Value.Chunks[0].Content) <= 8800);

        var spillPageRes = await mediator.SendAsync(new ReadSlicesQuery(SpillId: bigReadRes.Value.SpillId, StartLine: 1, EndLine: 5));
        Assert.True(spillPageRes.IsSuccess);
        Assert.Contains("Line 001", spillPageRes.Value!.Chunks[0].Content);

        var gitRes = await mediator.SendAsync(new GitStatusDiffQuery("demo", "status"));
        Assert.True(gitRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.NotAGitRepository, gitRes.Error!.ErrorCode);

        var sdlcRes = await mediator.SendAsync(new LoadSdlcContextQuery("rule", "ENGINEERING_RULES"));
        Assert.True(sdlcRes.IsSuccess);
        Assert.Equal("loaded", sdlcRes.Value!.Status);
        Assert.Contains("Always test.", sdlcRes.Value.Content);
    }

    [Fact]
    public async Task ReadSlices_RejectsBinaryFile_AndInvalidSpillIdTraversal()
    {
        await File.WriteAllBytesAsync(Path.Combine(_fixture.WorkspaceDir, "blob.bin"), [0x48, 0x65, 0x00, 0xFF, 0x10]);

        using var sp = _fixture.BuildServices();
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        var binRes = await mediator.SendAsync(new ReadSlicesQuery("demo", [new FileSliceRequest("blob.bin", 1, 10)]));
        Assert.True(binRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.BinaryFileUnsupported, binRes.Error!.ErrorCode);

        var badSpill = await mediator.SendAsync(new ReadSlicesQuery(SpillId: "../secrets.dat", StartLine: 1, EndLine: 5));
        Assert.True(badSpill.IsFailure);
        Assert.Equal(HaspraErrorCodes.ValidationFailed, badSpill.Error!.ErrorCode);

        var badSdlcName = await mediator.SendAsync(new LoadSdlcContextQuery("rule", "../secret"));
        Assert.True(badSdlcName.IsFailure);
        Assert.Equal(HaspraErrorCodes.ValidationFailed, badSdlcName.Error!.ErrorCode);
    }

    [Fact]
    public async Task LoadSdlcContext_SilentSkip_WhenBundlePathEmpty()
    {
        using var sp = _fixture.BuildServices(o => o.SdlcBundlePath = null);
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        var res = await mediator.SendAsync(new LoadSdlcContextQuery("agent", "dotnet-backend"));
        Assert.True(res.IsSuccess);
        Assert.Equal("silent_skip", res.Value!.Status);
    }

    [Fact]
    public void TruncateUtf8Safe_NeverSplitsMultiByteEmoji()
    {
        var text = string.Concat(Enumerable.Repeat("🚀", 100));
        var truncated = SpillCacheStore.TruncateUtf8Safe(text, 10);
        Assert.Equal("🚀🚀", truncated);
        Assert.Equal(8, Encoding.UTF8.GetByteCount(truncated));
    }

    public void Dispose() => _fixture.Dispose();
}

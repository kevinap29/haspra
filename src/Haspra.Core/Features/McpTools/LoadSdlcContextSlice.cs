using System.Text.RegularExpressions;
using FluentValidation;
using Haspra.Core.Common;
using Haspra.Core.Mediator;
using Microsoft.Extensions.Options;

namespace Haspra.Core.Features.McpTools;

public sealed record LoadSdlcContextQuery(
    string Category,
    string Name)
    : IRequest<Result<LoadSdlcContextOutput>>, IMcpToolRequest
{
    public string ToolName => "load_sdlc_context";
    public string WorkspaceAlias => string.Empty;
    public IReadOnlyList<string> TargetRelativePaths => [];
}

public sealed record LoadSdlcContextOutput(
    string Status,
    string? ResolvedRelativePath = null,
    string? Content = null,
    bool? Truncated = null,
    string? SpillId = null,
    int? TotalLines = null,
    int? TotalBytes = null,
    string? Hint = null);

public sealed partial class LoadSdlcContextQueryValidator : AbstractValidator<LoadSdlcContextQuery>
{
    private static readonly HashSet<string> ValidCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "agent", "rule", "skill"
    };

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.Compiled)]
    public static partial Regex NameRegex();

    public LoadSdlcContextQueryValidator()
    {
        RuleFor(x => x.Category)
            .Must(c => !string.IsNullOrWhiteSpace(c) && ValidCategories.Contains(c))
            .WithMessage("Category must be 'agent', 'rule', or 'skill'.");

        RuleFor(x => x.Name)
            .NotEmpty()
            .Must(n => !string.IsNullOrWhiteSpace(n) && NameRegex().IsMatch(n) && !n.Contains("..", StringComparison.Ordinal))
            .WithMessage("Name must match ^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$ and cannot contain '..'.");
    }
}

public sealed class LoadSdlcContextHandler(
    IOptions<HaspraOptions> options,
    IWorkspacePathGuard pathGuard,
    ISpillCacheStore spillCacheStore,
    IOutputRedactor outputRedactor)
    : IRequestHandler<LoadSdlcContextQuery, Result<LoadSdlcContextOutput>>
{
    public async Task<Result<LoadSdlcContextOutput>> HandleAsync(LoadSdlcContextQuery request, CancellationToken ct = default)
    {
        var bundlePath = options.Value.SdlcBundlePath;
        if (string.IsNullOrWhiteSpace(bundlePath) || !Directory.Exists(bundlePath))
        {
            return Result<LoadSdlcContextOutput>.Success(new LoadSdlcContextOutput(Status: "silent_skip"));
        }

        var category = request.Category.ToLowerInvariant();
        var cleanName = request.Name.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
            ? request.Name[..^3]
            : request.Name;

        var candidates = category switch
        {
            "agent" => new[]
            {
                $"agents/{cleanName}.md",
                $"plugins/antigravity-sdlc/agents/{cleanName}.md"
            },
            "rule" => new[]
            {
                $"rules/{cleanName}.md",
                $"plugins/antigravity-sdlc/rules/{cleanName}.md"
            },
            "skill" => new[]
            {
                $"skills/{cleanName}/SKILL.md",
                $"plugins/antigravity-sdlc/skills/{cleanName}/SKILL.md"
            },
            _ => Array.Empty<string>()
        };

        string? resolvedFull = null;
        string? resolvedRel = null;

        foreach (var candidate in candidates)
        {
            var guard = pathGuard.ResolveAndValidatePath(bundlePath, candidate, allowNonExistentTarget: false);
            if (!guard.IsAllowed)
            {
                return Result<LoadSdlcContextOutput>.Failure(guard.Error!);
            }

            if (File.Exists(guard.ResolvedFullPath!))
            {
                resolvedFull = guard.ResolvedFullPath!;
                resolvedRel = guard.NormalizedRelativePath!;
                break;
            }
        }

        if (resolvedFull is null)
        {
            return Result<LoadSdlcContextOutput>.Failure(
                HaspraErrorCodes.FileNotFound,
                gate: 5,
                message: $"SDLC {category} '{request.Name}' was not found in SdlcBundlePath.");
        }

        var content = await File.ReadAllTextAsync(resolvedFull, ct).ConfigureAwait(false);
        var redacted = outputRedactor.Redact(content);
        var budget = await spillCacheStore.ApplyBudgetAsync(redacted, ct).ConfigureAwait(false);

        return Result<LoadSdlcContextOutput>.Success(new LoadSdlcContextOutput(
            Status: "loaded",
            ResolvedRelativePath: resolvedRel,
            Content: budget.InlineText,
            Truncated: budget.Truncated,
            SpillId: budget.Truncated ? budget.SpillId : null,
            TotalLines: budget.Truncated ? budget.TotalLines : null,
            TotalBytes: budget.Truncated ? budget.TotalBytes : null,
            Hint: budget.Truncated ? "Use read_slices with spillId + startLine/endLine" : null));
    }
}

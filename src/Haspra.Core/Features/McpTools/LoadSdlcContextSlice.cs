using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentValidation;
using Haspra.Core.Common;
using Haspra.Core.Mediator;
using Microsoft.Extensions.Options;

namespace Haspra.Core.Features.McpTools;

public sealed record LoadSdlcContextQuery(
    string Category,
    string? Name = null)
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
    string? Hint = null,
    IReadOnlyList<string>? Agents = null,
    IReadOnlyList<string>? Rules = null,
    IReadOnlyList<string>? Skills = null,
    bool? HasVerifyGate = null);

public sealed partial class LoadSdlcContextQueryValidator : AbstractValidator<LoadSdlcContextQuery>
{
    private static readonly HashSet<string> ValidCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "agent", "rule", "skill", "catalog"
    };

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.Compiled)]
    public static partial Regex NameRegex();

    public static bool IsValidArtifactName(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        NameRegex().IsMatch(name) &&
        !name.Contains("..", StringComparison.Ordinal);

    public LoadSdlcContextQueryValidator()
    {
        RuleFor(x => x.Category)
            .Must(c => !string.IsNullOrWhiteSpace(c) && ValidCategories.Contains(c))
            .WithMessage("Category must be 'agent', 'rule', 'skill', or 'catalog'.");

        When(x => string.Equals(x.Category, "catalog", StringComparison.OrdinalIgnoreCase), () =>
        {
            RuleFor(x => x.Name)
                .Must(n => string.IsNullOrWhiteSpace(n) || IsValidArtifactName(n))
                .WithMessage("Name must be omitted or match ^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$ without '..'.");
        }).Otherwise(() =>
        {
            RuleFor(x => x.Name)
                .NotEmpty()
                .Must(IsValidArtifactName)
                .WithMessage("Name must match ^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$ and cannot contain '..'.");
        });
    }
}

public sealed class LoadSdlcContextHandler(
    IOptions<HaspraOptions> options,
    IWorkspacePathGuard pathGuard,
    ISpillCacheStore spillCacheStore,
    IOutputRedactor outputRedactor,
    ISdlcBundleConfigStore? bundleConfigStore = null)
    : IRequestHandler<LoadSdlcContextQuery, Result<LoadSdlcContextOutput>>
{
    private const string SpillHint = "Use read_slices with spillId + startLine/endLine";
    private static readonly JsonSerializerOptions CompactJsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly JsonSerializerOptions IndentedJsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public async Task<Result<LoadSdlcContextOutput>> HandleAsync(LoadSdlcContextQuery request, CancellationToken ct = default)
    {
        var configuredBundlePath = bundleConfigStore is not null
            ? bundleConfigStore.CurrentPath
            : options.Value.SdlcBundlePath;
        var resolvedBundleRoot = SdlcBundleLayoutResolver.NormalizeBundleRoot(configuredBundlePath);
        if (string.IsNullOrWhiteSpace(resolvedBundleRoot) || !Directory.Exists(resolvedBundleRoot))
        {
            return Result<LoadSdlcContextOutput>.Success(new LoadSdlcContextOutput(Status: "silent_skip"));
        }

        var category = request.Category.ToLowerInvariant();
        if (category == "catalog")
        {
            return await HandleCatalogAsync(resolvedBundleRoot, ct).ConfigureAwait(false);
        }

        var rawName = request.Name!;
        var cleanName = rawName.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
            ? rawName[..^3]
            : rawName;

        var candidates = SdlcBundleLayoutResolver.BuildContextCandidates(category, cleanName);

        string? resolvedFull = null;
        string? resolvedRel = null;

        foreach (var candidate in candidates)
        {
            var guard = pathGuard.ResolveAndValidatePath(resolvedBundleRoot, candidate, allowNonExistentTarget: false);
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
                message: $"SDLC {category} '{rawName}' was not found in SdlcBundlePath.");
        }

        var maxFileBytes = Math.Max(1024L, options.Value.SpillCache.MaxFileBytes);
        var (exceededLimit, content) = await ReadBoundedUtf8TextAsync(resolvedFull, maxFileBytes, ct).ConfigureAwait(false);
        if (exceededLimit || content is null)
        {
            return Result<LoadSdlcContextOutput>.Failure(
                HaspraErrorCodes.PayloadTooLarge,
                gate: 5,
                message: $"SDLC {category} '{rawName}' exceeds SpillCache.MaxFileBytes ({maxFileBytes} bytes).");
        }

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
            Hint: budget.Truncated ? SpillHint : null));
    }

    private async Task<Result<LoadSdlcContextOutput>> HandleCatalogAsync(string resolvedBundleRoot, CancellationToken ct)
    {
        var rootGuard = pathGuard.ValidateWorkspaceRootPath(resolvedBundleRoot);
        if (!rootGuard.IsAllowed)
        {
            return Result<LoadSdlcContextOutput>.Failure(rootGuard.Error!);
        }

        var catalog = SdlcBundleLayoutResolver.DiscoverContextCatalog(
            rootGuard.ResolvedFullPath ?? resolvedBundleRoot,
            LoadSdlcContextQueryValidator.IsValidArtifactName,
            pathGuard.IsSecretPath);

        if (!catalog.BundleExists)
        {
            return Result<LoadSdlcContextOutput>.Success(new LoadSdlcContextOutput(Status: "silent_skip"));
        }

        var agents = catalog.Agents.Select(outputRedactor.Redact).ToList();
        var rules = catalog.Rules.Select(outputRedactor.Redact).ToList();
        var skills = catalog.Skills.Select(outputRedactor.Redact).ToList();

        var fullEnvelope = new LoadSdlcContextOutput(
            Status: "catalog",
            Truncated: false,
            Agents: agents,
            Rules: rules,
            Skills: skills,
            HasVerifyGate: catalog.HasVerifyGate);

        var maxInlineBytes = options.Value.SpillCache.MaxInlineBytes;
        if (Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(fullEnvelope, CompactJsonOptions)) <= maxInlineBytes)
        {
            return Result<LoadSdlcContextOutput>.Success(fullEnvelope);
        }

        var spillPayload = JsonSerializer.Serialize(new
        {
            status = "catalog",
            agents,
            rules,
            skills,
            hasVerifyGate = catalog.HasVerifyGate
        }, IndentedJsonOptions);

        var budget = await spillCacheStore.ApplyBudgetAsync(spillPayload, ct).ConfigureAwait(false);

        var trimmedAgents = new List<string>();
        var trimmedRules = new List<string>();
        var trimmedSkills = new List<string>();

        LoadSdlcContextOutput BuildTrimmed() => new(
            Status: "catalog",
            Truncated: true,
            SpillId: budget.SpillId,
            TotalLines: budget.TotalLines,
            TotalBytes: budget.TotalBytes,
            Hint: SpillHint,
            Agents: trimmedAgents,
            Rules: trimmedRules,
            Skills: trimmedSkills,
            HasVerifyGate: catalog.HasVerifyGate);

        bool TryAddWithinBudget(List<string> target, string item)
        {
            target.Add(item);
            if (Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(BuildTrimmed(), CompactJsonOptions)) <= maxInlineBytes)
            {
                return true;
            }

            target.RemoveAt(target.Count - 1);
            return false;
        }

        foreach (var item in agents)
        {
            if (!TryAddWithinBudget(trimmedAgents, item)) break;
        }

        foreach (var item in rules)
        {
            if (!TryAddWithinBudget(trimmedRules, item)) break;
        }

        foreach (var item in skills)
        {
            if (!TryAddWithinBudget(trimmedSkills, item)) break;
        }

        return Result<LoadSdlcContextOutput>.Success(BuildTrimmed());
    }

    private static async Task<(bool ExceededLimit, string? Text)> ReadBoundedUtf8TextAsync(
        string fullPath,
        long maxBytes,
        CancellationToken ct)
    {
        await using var fs = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: 8192,
            useAsync: true);

        if (fs.CanSeek && fs.Length > maxBytes)
        {
            return (true, null);
        }

        var initialCapacity = fs.CanSeek
            ? (int)Math.Clamp(fs.Length, 0, Math.Min(maxBytes, int.MaxValue))
            : 8192;
        using var ms = new MemoryStream(initialCapacity);
        var buffer = new byte[8192];
        long totalRead = 0;

        while (true)
        {
            var read = await fs.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
            if (totalRead > maxBytes)
            {
                return (true, null);
            }

            ms.Write(buffer, 0, read);
        }

        ms.Position = 0;
        using var reader = new StreamReader(ms, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        return (false, text);
    }
}

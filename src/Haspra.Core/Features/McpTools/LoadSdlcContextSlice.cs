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
    bool? HasVerifyGate = null,
    string? Source = null,
    IReadOnlyDictionary<string, SdlcSkillTrigger>? SkillTriggers = null);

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
    ISdlcBundleConfigStore? bundleConfigStore = null,
    IEmbeddedSdlcPackProvider? embeddedSdlcPack = null,
    IHaspraRequestContext? requestContext = null)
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
        var category = request.Category.ToLowerInvariant();

        if (!string.IsNullOrWhiteSpace(resolvedBundleRoot) && Directory.Exists(resolvedBundleRoot))
        {
            return await HandleCustomBundleAsync(resolvedBundleRoot, category, request.Name, ct).ConfigureAwait(false);
        }

        // Resolution priority: custom SdlcBundlePath > built-in embedded pack (when explicitly enabled) > silent_skip.
        var useBuiltIn = (bundleConfigStore?.UseBuiltInSdlcPack ?? options.Value.UseBuiltInSdlcPack) == true;
        if (string.IsNullOrWhiteSpace(configuredBundlePath) && useBuiltIn && embeddedSdlcPack is not null)
        {
            return await HandleBuiltInPackAsync(category, request.Name, ct).ConfigureAwait(false);
        }

        return Result<LoadSdlcContextOutput>.Success(new LoadSdlcContextOutput(Status: "silent_skip"));
    }

    private async Task<Result<LoadSdlcContextOutput>> HandleBuiltInPackAsync(
        string category,
        string? rawName,
        CancellationToken ct)
    {
        if (category == "catalog")
        {
            var agents = embeddedSdlcPack!.GetAgents().Select(outputRedactor.Redact).ToList();
            var rules = embeddedSdlcPack.GetRules().Select(outputRedactor.Redact).ToList();
            var skills = embeddedSdlcPack.GetSkills().Select(outputRedactor.Redact).ToList();
            var triggers = embeddedSdlcPack.GetSkillTriggers();

            return await FormatCatalogWithBudgetAsync(
                agents,
                rules,
                skills,
                hasVerifyGate: true,
                source: "builtin",
                skillTriggers: triggers,
                ct).ConfigureAwait(false);
        }

        var cleanName = rawName!.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
            ? rawName[..^3]
            : rawName;

        if (!embeddedSdlcPack!.TryGetArtifact(category, cleanName, out var resolvedRel, out var content))
        {
            return Result<LoadSdlcContextOutput>.Failure(
                HaspraErrorCodes.FileNotFound,
                gate: 5,
                message: $"Built-in SDLC {category} '{rawName}' was not found.");
        }

        var redacted = outputRedactor.Redact(content);
        var budget = await spillCacheStore.ApplyBudgetAsync(redacted, ct).ConfigureAwait(false);
        RecordBudgetTelemetry(budget);

        return Result<LoadSdlcContextOutput>.Success(new LoadSdlcContextOutput(
            Status: "loaded",
            ResolvedRelativePath: resolvedRel,
            Content: budget.InlineText,
            Truncated: budget.Truncated,
            SpillId: budget.Truncated ? budget.SpillId : null,
            TotalLines: budget.Truncated ? budget.TotalLines : null,
            TotalBytes: budget.Truncated ? budget.TotalBytes : null,
            Hint: budget.Truncated ? SpillHint : null,
            Source: "builtin"));
    }

    private async Task<Result<LoadSdlcContextOutput>> HandleCustomBundleAsync(
        string resolvedBundleRoot,
        string category,
        string? rawName,
        CancellationToken ct)
    {
        if (category == "catalog")
        {
            return await HandleCatalogAsync(resolvedBundleRoot, ct).ConfigureAwait(false);
        }

        var cleanName = rawName!.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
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
        RecordBudgetTelemetry(budget);

        return Result<LoadSdlcContextOutput>.Success(new LoadSdlcContextOutput(
            Status: "loaded",
            ResolvedRelativePath: resolvedRel,
            Content: budget.InlineText,
            Truncated: budget.Truncated,
            SpillId: budget.Truncated ? budget.SpillId : null,
            TotalLines: budget.Truncated ? budget.TotalLines : null,
            TotalBytes: budget.Truncated ? budget.TotalBytes : null,
            Hint: budget.Truncated ? SpillHint : null,
            Source: "custom"));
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

        return await FormatCatalogWithBudgetAsync(
            agents,
            rules,
            skills,
            catalog.HasVerifyGate,
            source: "custom",
            skillTriggers: null,
            ct).ConfigureAwait(false);
    }

    private async Task<Result<LoadSdlcContextOutput>> FormatCatalogWithBudgetAsync(
        List<string> agents,
        List<string> rules,
        List<string> skills,
        bool hasVerifyGate,
        string source,
        IReadOnlyDictionary<string, SdlcSkillTrigger>? skillTriggers,
        CancellationToken ct)
    {
        var fullEnvelope = new LoadSdlcContextOutput(
            Status: "catalog",
            Truncated: false,
            Agents: agents,
            Rules: rules,
            Skills: skills,
            HasVerifyGate: hasVerifyGate,
            Source: source,
            SkillTriggers: skillTriggers);

        var maxInlineBytes = options.Value.SpillCache.MaxInlineBytes;
        if (Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(fullEnvelope, CompactJsonOptions)) <= maxInlineBytes)
        {
            return Result<LoadSdlcContextOutput>.Success(fullEnvelope);
        }

        var spillPayload = JsonSerializer.Serialize(new
        {
            status = "catalog",
            source,
            agents,
            rules,
            skills,
            hasVerifyGate,
            skillTriggers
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
            HasVerifyGate: hasVerifyGate,
            Source: source,
            SkillTriggers: null);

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

    private void RecordBudgetTelemetry(SpillBudgetResult budget)
    {
        if (requestContext is null) return;
        requestContext.AuditRawBytes = budget.TotalBytes;
        requestContext.AuditOutputBytes = Encoding.UTF8.GetByteCount(budget.InlineText);
        requestContext.AuditOutputCapBytes = options.Value.SpillCache.MaxInlineBytes;
        requestContext.AuditSpillId = budget.Truncated ? budget.SpillId : null;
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

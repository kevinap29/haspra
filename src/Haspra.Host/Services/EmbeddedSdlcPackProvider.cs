using System.Reflection;
using System.Text;
using System.Text.Json;
using Haspra.Core.Common;

namespace Haspra.Host.Services;

public sealed class EmbeddedSdlcPackProvider : IEmbeddedSdlcPackProvider
{
    public const string ResourcePrefix = "Haspra.Host.Resources.SdlcPack.";
    private const string ManifestRelativePath = "pack.manifest.json";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly SdlcPackManifestDto _manifest;
    private readonly IReadOnlyDictionary<string, string> _resourcesByRelativePath;
    private readonly IReadOnlyDictionary<string, SdlcSkillTrigger> _skillTriggers;
    private readonly IReadOnlyList<string> _agents;
    private readonly IReadOnlyList<string> _rules;
    private readonly IReadOnlyList<string> _skills;

    public EmbeddedSdlcPackProvider() : this(typeof(EmbeddedSdlcPackProvider).Assembly)
    {
    }

    internal EmbeddedSdlcPackProvider(Assembly assembly)
    {
        var resourceMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawName in assembly.GetManifestResourceNames())
        {
            if (!rawName.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var relative = rawName[ResourcePrefix.Length..].Replace('\\', '/');
            resourceMap[relative] = LoadText(assembly, rawName);
        }

        if (!resourceMap.TryGetValue(ManifestRelativePath, out var manifestJson))
        {
            throw new InvalidOperationException(
                $"Embedded SDLC pack manifest '{ResourcePrefix}{ManifestRelativePath}' was not found in assembly '{assembly.GetName().Name}'.");
        }

        var parsed = JsonSerializer.Deserialize<SdlcPackManifestDto>(manifestJson, JsonOptions)
            ?? throw new InvalidOperationException("Embedded SDLC pack manifest deserialized to null.");

        _manifest = parsed;
        _resourcesByRelativePath = resourceMap;
        _agents = (parsed.Agents ?? []).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        _rules = (parsed.Rules ?? []).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        _skills = (parsed.Skills?.Keys ?? Enumerable.Empty<string>())
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();
        _skillTriggers = parsed.Skills is not null
            ? new Dictionary<string, SdlcSkillTrigger>(parsed.Skills, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, SdlcSkillTrigger>(StringComparer.OrdinalIgnoreCase);
    }

    public string PackVersion => _manifest.PackVersion;
    public IReadOnlyList<string> GetAgents() => _agents;
    public IReadOnlyList<string> GetRules() => _rules;
    public IReadOnlyList<string> GetSkills() => _skills;
    public IReadOnlyDictionary<string, SdlcSkillTrigger> GetSkillTriggers() => _skillTriggers;

    public bool TryGetArtifact(string category, string name, out string resolvedRelativePath, out string content)
    {
        resolvedRelativePath = string.Empty;
        content = string.Empty;

        if (string.IsNullOrWhiteSpace(category) || string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var cleanName = name.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
            ? name[..^3]
            : name;

        var candidate = category.ToLowerInvariant() switch
        {
            "agent" => $"agents/{cleanName}.md",
            "rule" => $"rules/{cleanName}.md",
            "skill" => $"skills/{cleanName}/SKILL.md",
            _ => null
        };

        if (candidate is null || !_resourcesByRelativePath.TryGetValue(candidate, out var text))
        {
            return false;
        }

        resolvedRelativePath = $"builtin://sdlc-pack/{candidate}";
        content = text;
        return true;
    }

    private static string LoadText(Assembly assembly, string resourceName)
    {
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException(
                $"Embedded SDLC resource '{resourceName}' could not be opened.");
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}

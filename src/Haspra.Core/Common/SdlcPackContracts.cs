namespace Haspra.Core.Common;

public sealed record SdlcSkillTrigger(
    IReadOnlyList<string> Keywords,
    IReadOnlyList<string> Globs);

public sealed record SdlcPackManifestDto(
    int SchemaVersion,
    string PackVersion,
    IReadOnlyList<string> Agents,
    IReadOnlyList<string> Rules,
    IReadOnlyDictionary<string, SdlcSkillTrigger> Skills);

public interface IEmbeddedSdlcPackProvider
{
    string PackVersion { get; }
    IReadOnlyList<string> GetAgents();
    IReadOnlyList<string> GetRules();
    IReadOnlyList<string> GetSkills();
    IReadOnlyDictionary<string, SdlcSkillTrigger> GetSkillTriggers();
    bool TryGetArtifact(string category, string name, out string resolvedRelativePath, out string content);
}

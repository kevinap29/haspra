using System.Text;

namespace Haspra.Host.Services;

public static class EmbeddedSkillTemplateProvider
{
    public const string SkillName = "haspra-workspace-lead";
    public const string TemplateFileName = "haspra-workspace-lead.md";
    public const string ResourceName = "Haspra.Host.Resources.haspra-workspace-lead.md";

    private static readonly Lazy<string> CachedTemplate = new(
        LoadGeminiWorkspaceSkillMarkdown,
        LazyThreadSafetyMode.ExecutionAndPublication);

    public static string GetGeminiWorkspaceSkillMarkdown() => CachedTemplate.Value;

    private static string LoadGeminiWorkspaceSkillMarkdown()
    {
        var assembly = typeof(EmbeddedSkillTemplateProvider).Assembly;
        using var stream = assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException(
                $"Embedded skill template resource '{ResourceName}' was not found in assembly '{assembly.GetName().Name}'.");
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var content = reader.ReadToEnd();
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new InvalidOperationException(
                $"Embedded skill template resource '{ResourceName}' is empty.");
        }

        return content;
    }
}

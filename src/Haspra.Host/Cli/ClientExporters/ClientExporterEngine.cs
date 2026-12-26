using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Haspra.Core.Common;

namespace Haspra.Host.Cli.ClientExporters;

public sealed record ParsedAgentDocument(
    string Name,
    string Description,
    string Model,
    bool MainAgent,
    bool Subagent,
    IReadOnlyList<string> Tools,
    string Body);

public sealed record ClientDetectionInfo(
    string Target,
    string Scope,
    string TargetDirectory,
    bool Detected,
    bool HasManagedManifest,
    int ManagedFileCount,
    string Description);

/// <summary>
/// Generates client-specific SDLC agent, rule, skill, and hook files from Haspra's embedded
/// <see cref="IEmbeddedSdlcPackProvider"/> for 7 supported AI coding ecosystems:
/// <c>antigravity</c>, <c>claude</c>, <c>codex</c>, <c>cursor</c>, <c>opencode</c>, <c>copilot</c>, and <c>standard</c>.
/// </summary>
public static partial class ClientExporterEngine
{
    public static readonly IReadOnlyList<string> AllTargets =
    [
        "antigravity",
        "claude",
        "codex",
        "cursor",
        "opencode",
        "copilot",
        "standard"
    ];

    private static readonly Dictionary<string, string> ClaudeToolMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["read_file"] = "Read",
        ["write_file"] = "Write",
        ["edit_file"] = "Edit",
        ["run_command"] = "Bash",
        ["invoke_subagent"] = "Agent"
    };

    private static readonly JsonSerializerOptions IndentedJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    [GeneratedRegex(@"^---\n([\s\S]*?)\n---\n?([\s\S]*)$", RegexOptions.Compiled, matchTimeoutMilliseconds: 250)]
    private static partial Regex FrontmatterRegex();

    [GeneratedRegex(@"^tools:\s*\n((?:\s+-\s+.+\n?)+)", RegexOptions.Compiled | RegexOptions.Multiline, matchTimeoutMilliseconds: 250)]
    private static partial Regex ToolsBlockRegex();

    [GeneratedRegex(@"^\s+-\s+(\S+)", RegexOptions.Compiled | RegexOptions.Multiline, matchTimeoutMilliseconds: 250)]
    private static partial Regex ToolItemRegex();

    public static bool IsValidTarget(string target) =>
        AllTargets.Contains(target, StringComparer.OrdinalIgnoreCase);

    public static string ResolveTargetRootDirectory(
        string target,
        string homeDirectory,
        string projectDirectory)
    {
        var normHome = Path.GetFullPath(homeDirectory);
        var normProject = Path.GetFullPath(projectDirectory);

        return target.ToLowerInvariant() switch
        {
            "antigravity" => Path.Combine(normHome, ".gemini"),
            "claude" => Path.Combine(normHome, ".claude"),
            "codex" => Path.Combine(normHome, ".codex"),
            "cursor" => Path.Combine(normProject, ".cursor", "rules"),
            "opencode" => Path.Combine(normHome, ".config", "opencode"),
            "copilot" => Path.Combine(normProject, ".github"),
            "standard" => Path.Combine(normProject, ".agents"),
            _ => throw new ArgumentOutOfRangeException(nameof(target), $"Unknown client target '{target}'.")
        };
    }

    public static IReadOnlyList<ClientDetectionInfo> DetectClients(
        string homeDirectory,
        string projectDirectory)
    {
        var results = new List<ClientDetectionInfo>(AllTargets.Count);
        foreach (var target in AllTargets)
        {
            var dir = ResolveTargetRootDirectory(target, homeDirectory, projectDirectory);
            var scope = target is "cursor" or "copilot" or "standard" ? "project" : "global";
            var manifest = ManagedSyncManifestStore.LoadManifest(dir);

            var detected = target switch
            {
                "antigravity" => Directory.Exists(dir),
                "claude" => Directory.Exists(dir),
                "codex" => Directory.Exists(dir),
                "cursor" => Directory.Exists(dir) || Directory.Exists(Path.Combine(projectDirectory, ".cursor")),
                "opencode" => Directory.Exists(dir),
                "copilot" => Directory.Exists(dir) || File.Exists(Path.Combine(dir, "copilot-instructions.md")),
                "standard" => Directory.Exists(dir),
                _ => false
            };

            var description = target switch
            {
                "antigravity" => "Antigravity IDE & Gemini CLI (~/.gemini + zero-Node guardrail hook)",
                "claude" => "Claude Code (~/.claude/agents, rules, skills)",
                "codex" => "OpenAI Codex CLI (~/.codex/AGENTS.md + skills)",
                "cursor" => "Cursor IDE (.cursor/rules/*.mdc)",
                "opencode" => "OpenCode (~/.config/opencode/agents, rules, skills)",
                "copilot" => "GitHub Copilot (.github/copilot-instructions.md + agents/*.agent.md)",
                "standard" => "Universal agentskills.io (.agents/skills + rules + AGENTS.md — Cline, Goose, Pi, Qwen, Kilo)",
                _ => target
            };

            results.Add(new ClientDetectionInfo(
                Target: target,
                Scope: scope,
                TargetDirectory: dir,
                Detected: detected,
                HasManagedManifest: manifest is not null,
                ManagedFileCount: manifest?.Files?.Count ?? 0,
                Description: description));
        }

        return results;
    }

    public static IReadOnlyList<PlannedFileWrite> BuildPlannedFiles(
        string target,
        IEmbeddedSdlcPackProvider pack,
        string haspraExecutablePath,
        bool includeHooks)
    {
        var agents = LoadParsedAgents(pack);
        var rules = LoadArtifacts(pack, "rule", pack.GetRules());
        var skills = LoadArtifacts(pack, "skill", pack.GetSkills());

        return target.ToLowerInvariant() switch
        {
            "antigravity" => BuildAntigravityFiles(pack, rules, skills, haspraExecutablePath, includeHooks),
            "claude" => BuildClaudeFiles(agents, rules, skills),
            "codex" => BuildCodexFiles(agents, rules, skills),
            "cursor" => BuildCursorFiles(agents, rules),
            "opencode" => BuildOpenCodeFiles(agents, rules, skills),
            "copilot" => BuildCopilotFiles(agents, rules),
            "standard" => BuildStandardFiles(agents, rules, skills),
            _ => throw new ArgumentOutOfRangeException(nameof(target), $"Unknown client target '{target}'.")
        };
    }

    public static ParsedAgentDocument ParseAgentMarkdown(string content, string fallbackName)
    {
        var normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal);
        var match = FrontmatterRegex().Match(normalized);
        if (!match.Success)
        {
            return new ParsedAgentDocument(
                Name: fallbackName,
                Description: string.Empty,
                Model: "inherit",
                MainAgent: false,
                Subagent: true,
                Tools: [],
                Body: normalized.Trim());
        }

        var fm = match.Groups[1].Value;
        var body = match.Groups[2].Value.Trim();

        string ReadField(string key)
        {
            var m = Regex.Match(fm, $@"^{Regex.Escape(key)}:\s*(.+?)\s*$", RegexOptions.Multiline, TimeSpan.FromMilliseconds(250));
            return m.Success ? m.Groups[1].Value.Trim() : string.Empty;
        }

        var tools = new List<string>();
        var toolsBlock = ToolsBlockRegex().Match(fm);
        if (toolsBlock.Success)
        {
            foreach (Match item in ToolItemRegex().Matches(toolsBlock.Groups[1].Value))
            {
                if (item.Success && !string.IsNullOrWhiteSpace(item.Groups[1].Value))
                {
                    tools.Add(item.Groups[1].Value.Trim());
                }
            }
        }

        var name = ReadField("name");
        var model = ReadField("model");

        return new ParsedAgentDocument(
            Name: string.IsNullOrWhiteSpace(name) ? fallbackName : name,
            Description: ReadField("description"),
            Model: string.IsNullOrWhiteSpace(model) ? "inherit" : model,
            MainAgent: string.Equals(ReadField("mainAgent"), "true", StringComparison.OrdinalIgnoreCase),
            Subagent: string.Equals(ReadField("subagent"), "true", StringComparison.OrdinalIgnoreCase),
            Tools: tools,
            Body: body);
    }

    private static List<PlannedFileWrite> BuildAntigravityFiles(
        IEmbeddedSdlcPackProvider pack,
        IReadOnlyDictionary<string, string> rules,
        IReadOnlyDictionary<string, string> skills,
        string haspraExecutablePath,
        bool includeHooks)
    {
        var files = new List<PlannedFileWrite>();

        foreach (var agentName in pack.GetAgents())
        {
            if (!pack.TryGetArtifact("agent", agentName, out _, out var raw)) continue;
            var normalized = NormalizeLf(raw);
            files.Add(new PlannedFileWrite($"config/agents/{agentName}.md", normalized));
            files.Add(new PlannedFileWrite($"antigravity/agents/{agentName}.md", normalized));
        }

        var pluginJson = JsonSerializer.Serialize(new
        {
            name = "haspra-sdlc",
            version = pack.PackVersion,
            description = "Haspra built-in SDLC bundle providing zero-Node deterministic command guardrails, engineering rules, and domain skills",
            skills = new[] { "./skills" }
        }, IndentedJsonOptions) + "\n";
        files.Add(new PlannedFileWrite("config/plugins/haspra-sdlc/plugin.json", pluginJson));

        foreach (var kvp in rules)
        {
            files.Add(new PlannedFileWrite($"config/plugins/haspra-sdlc/rules/{kvp.Key}.md", NormalizeLf(kvp.Value)));
        }

        foreach (var kvp in skills)
        {
            files.Add(new PlannedFileWrite($"config/plugins/haspra-sdlc/skills/{kvp.Key}/SKILL.md", NormalizeLf(kvp.Value)));
        }

        if (includeHooks)
        {
            var quotedExe = haspraExecutablePath.Contains(' ', StringComparison.Ordinal)
                ? $"\"{haspraExecutablePath}\""
                : haspraExecutablePath;
            var hooksJson = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["haspra-sdlc-guardrails"] = new
                {
                    enabled = true,
                    PreToolUse = new[]
                    {
                        new
                        {
                            matcher = "run_command",
                            hooks = new[]
                            {
                                new
                                {
                                    type = "command",
                                    command = $"{quotedExe} guardrail-check",
                                    timeout = 5
                                }
                            }
                        }
                    }
                }
            }, IndentedJsonOptions) + "\n";
            files.Add(new PlannedFileWrite("config/plugins/haspra-sdlc/hooks.json", hooksJson));
        }

        return files;
    }

    private static List<PlannedFileWrite> BuildClaudeFiles(
        IReadOnlyList<ParsedAgentDocument> agents,
        IReadOnlyDictionary<string, string> rules,
        IReadOnlyDictionary<string, string> skills)
    {
        var files = new List<PlannedFileWrite>();

        foreach (var agent in agents)
        {
            var claudeTools = new List<string>();
            foreach (var tool in agent.Tools)
            {
                if (ClaudeToolMap.TryGetValue(tool, out var mapped) && !claudeTools.Contains(mapped))
                {
                    claudeTools.Add(mapped);
                }
            }

            var sb = new StringBuilder();
            sb.AppendLine("---");
            sb.AppendLine($"name: {agent.Name}");
            sb.AppendLine($"description: {(string.IsNullOrWhiteSpace(agent.Description) ? $"Haspra SDLC {agent.Name} agent" : agent.Description)}");
            if (claudeTools.Count > 0)
            {
                sb.AppendLine($"tools: {string.Join(", ", claudeTools)}");
            }
            sb.AppendLine("---");
            sb.AppendLine();
            sb.AppendLine(agent.Body);

            files.Add(new PlannedFileWrite($"agents/{agent.Name}.md", NormalizeLf(sb.ToString())));
        }

        if (rules.TryGetValue("ENGINEERING_RULES", out var engRules))
        {
            files.Add(new PlannedFileWrite("rules/haspra-engineering-rules.md", NormalizeLf(engRules)));
        }

        if (rules.TryGetValue("UI_STANDARDS", out var uiRules))
        {
            files.Add(new PlannedFileWrite("rules/haspra-ui-standards.md", NormalizeLf(uiRules)));
        }

        foreach (var kvp in skills)
        {
            files.Add(new PlannedFileWrite($"skills/{kvp.Key}/SKILL.md", NormalizeLf(kvp.Value)));
        }

        return files;
    }

    private static List<PlannedFileWrite> BuildCodexFiles(
        IReadOnlyList<ParsedAgentDocument> agents,
        IReadOnlyDictionary<string, string> rules,
        IReadOnlyDictionary<string, string> skills)
    {
        var files = new List<PlannedFileWrite>
        {
            new("AGENTS.md", BuildUnifiedAgentsBundle(agents, rules, "Codex CLI"))
        };

        foreach (var kvp in skills)
        {
            files.Add(new PlannedFileWrite($"skills/{kvp.Key}/SKILL.md", NormalizeLf(kvp.Value)));
        }

        return files;
    }

    private static List<PlannedFileWrite> BuildCursorFiles(
        IReadOnlyList<ParsedAgentDocument> agents,
        IReadOnlyDictionary<string, string> rules)
    {
        var files = new List<PlannedFileWrite>();

        if (rules.TryGetValue("ENGINEERING_RULES", out var engRules))
        {
            var mdc = string.Join('\n',
                "---",
                "description: Haspra SDLC global engineering rules (DB-first, Git safety, DRY/SOLID, testing, atomic cleanup).",
                "alwaysApply: true",
                "---",
                "",
                NormalizeLf(engRules).Trim(),
                "");
            files.Add(new PlannedFileWrite("00-haspra-engineering-rules.mdc", mdc));
        }

        if (rules.TryGetValue("UI_STANDARDS", out var uiRules))
        {
            var mdc = string.Join('\n',
                "---",
                "description: Haspra SDLC UI/frontend standards (Pragmatic KISS dropdown policy, UX states, Dark Mode, DOM safety).",
                "alwaysApply: false",
                "---",
                "",
                NormalizeLf(uiRules).Trim(),
                "");
            files.Add(new PlannedFileWrite("01-haspra-ui-standards.mdc", mdc));
        }

        foreach (var agent in agents)
        {
            var desc = string.IsNullOrWhiteSpace(agent.Description)
                ? $"Haspra SDLC {agent.Name} role instructions"
                : agent.Description;
            var mdc = string.Join('\n',
                "---",
                $"description: {desc}",
                "alwaysApply: false",
                "---",
                "",
                $"# Agent: {agent.Name}",
                "",
                agent.Body,
                "");
            files.Add(new PlannedFileWrite($"agent-{agent.Name}.mdc", NormalizeLf(mdc)));
        }

        return files;
    }

    private static List<PlannedFileWrite> BuildOpenCodeFiles(
        IReadOnlyList<ParsedAgentDocument> agents,
        IReadOnlyDictionary<string, string> rules,
        IReadOnlyDictionary<string, string> skills)
    {
        var files = new List<PlannedFileWrite>();

        foreach (var agent in agents)
        {
            var mode = agent.MainAgent ? "primary" : "subagent";
            var desc = string.IsNullOrWhiteSpace(agent.Description)
                ? $"Haspra SDLC {agent.Name} agent"
                : agent.Description;
            var md = string.Join('\n',
                "---",
                $"description: {desc}",
                $"mode: {mode}",
                "---",
                "",
                agent.Body,
                "");
            files.Add(new PlannedFileWrite($"agents/{agent.Name}.md", NormalizeLf(md)));
        }

        var combinedRules = new StringBuilder();
        if (rules.TryGetValue("ENGINEERING_RULES", out var engRules))
        {
            combinedRules.AppendLine(NormalizeLf(engRules).Trim());
        }
        if (rules.TryGetValue("UI_STANDARDS", out var uiRules))
        {
            combinedRules.AppendLine().AppendLine("---").AppendLine().AppendLine(NormalizeLf(uiRules).Trim());
        }
        if (combinedRules.Length > 0)
        {
            files.Add(new PlannedFileWrite("rules/haspra-sdlc.md", NormalizeLf(combinedRules.ToString())));
        }

        foreach (var kvp in skills)
        {
            files.Add(new PlannedFileWrite($"skills/{kvp.Key}/SKILL.md", NormalizeLf(kvp.Value)));
        }

        return files;
    }

    private static List<PlannedFileWrite> BuildCopilotFiles(
        IReadOnlyList<ParsedAgentDocument> agents,
        IReadOnlyDictionary<string, string> rules)
    {
        var files = new List<PlannedFileWrite>();

        var instructions = new StringBuilder();
        instructions.AppendLine("# GitHub Copilot Instructions — Haspra SDLC Pack");
        instructions.AppendLine();
        instructions.AppendLine("> Generated by `haspra clients sync --targets copilot`.");
        instructions.AppendLine();
        if (rules.TryGetValue("ENGINEERING_RULES", out var engRules))
        {
            instructions.AppendLine(NormalizeLf(engRules).Trim());
            instructions.AppendLine();
        }
        if (rules.TryGetValue("UI_STANDARDS", out var uiRules))
        {
            instructions.AppendLine("---");
            instructions.AppendLine();
            instructions.AppendLine(NormalizeLf(uiRules).Trim());
            instructions.AppendLine();
        }

        files.Add(new PlannedFileWrite("copilot-instructions.md", NormalizeLf(instructions.ToString())));

        foreach (var agent in agents)
        {
            var desc = string.IsNullOrWhiteSpace(agent.Description)
                ? $"Haspra SDLC {agent.Name} specialist"
                : agent.Description;
            var md = string.Join('\n',
                "---",
                $"name: {agent.Name}",
                $"description: {desc}",
                "---",
                "",
                agent.Body,
                "");
            files.Add(new PlannedFileWrite($"agents/{agent.Name}.agent.md", NormalizeLf(md)));
        }

        return files;
    }

    private static List<PlannedFileWrite> BuildStandardFiles(
        IReadOnlyList<ParsedAgentDocument> agents,
        IReadOnlyDictionary<string, string> rules,
        IReadOnlyDictionary<string, string> skills)
    {
        var files = new List<PlannedFileWrite>
        {
            new("AGENTS.md", BuildUnifiedAgentsBundle(agents, rules, "agentskills.io (Cline, Goose, Pi, Qwen Code, Kilo Code)"))
        };

        foreach (var kvp in rules)
        {
            files.Add(new PlannedFileWrite($"rules/{kvp.Key}.md", NormalizeLf(kvp.Value)));
        }

        foreach (var kvp in skills)
        {
            files.Add(new PlannedFileWrite($"skills/{kvp.Key}/SKILL.md", NormalizeLf(kvp.Value)));
        }

        return files;
    }

    private static string BuildUnifiedAgentsBundle(
        IReadOnlyList<ParsedAgentDocument> agents,
        IReadOnlyDictionary<string, string> rules,
        string clientLabel)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# AGENTS.md — Haspra SDLC Unified Agent Bundle");
        sb.AppendLine();
        sb.AppendLine($"> Generated by `haspra clients sync`. Compatible with {clientLabel}.");
        sb.AppendLine();

        if (rules.TryGetValue("ENGINEERING_RULES", out var engRules))
        {
            sb.AppendLine(NormalizeLf(engRules).Trim());
            sb.AppendLine();
        }

        if (rules.TryGetValue("UI_STANDARDS", out var uiRules))
        {
            sb.AppendLine("---");
            sb.AppendLine();
            sb.AppendLine(NormalizeLf(uiRules).Trim());
            sb.AppendLine();
        }

        sb.AppendLine("---");
        sb.AppendLine();
        sb.AppendLine("## Agent Roles & Boundaries");
        sb.AppendLine();

        foreach (var agent in agents)
        {
            var roleKind = agent.MainAgent ? "Main Orchestrator" : "Subagent";
            sb.AppendLine($"### `{agent.Name}` ({roleKind})");
            if (!string.IsNullOrWhiteSpace(agent.Description))
            {
                sb.AppendLine($"- **Summary:** {agent.Description}");
            }
            if (agent.Tools.Count > 0)
            {
                sb.AppendLine($"- **Tools:** {string.Join(", ", agent.Tools.Select(t => $"`{t}`"))}");
            }
            sb.AppendLine();
            sb.AppendLine(agent.Body);
            sb.AppendLine();
        }

        return NormalizeLf(sb.ToString());
    }

    private static List<ParsedAgentDocument> LoadParsedAgents(IEmbeddedSdlcPackProvider pack)
    {
        var result = new List<ParsedAgentDocument>();
        foreach (var name in pack.GetAgents())
        {
            if (pack.TryGetArtifact("agent", name, out _, out var raw))
            {
                result.Add(ParseAgentMarkdown(raw, name));
            }
        }

        return result;
    }

    private static Dictionary<string, string> LoadArtifacts(
        IEmbeddedSdlcPackProvider pack,
        string category,
        IReadOnlyList<string> names)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            if (pack.TryGetArtifact(category, name, out _, out var raw))
            {
                map[name] = raw;
            }
        }

        return map;
    }

    private static string NormalizeLf(string text)
    {
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        return normalized.EndsWith('\n') ? normalized : normalized + "\n";
    }
}

using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Haspra.Host.Cli;

public static partial class ServiceManagerCommand
{
    public const string WindowsHeadlessHostCommand = @"%SystemRoot%\System32\conhost.exe";
    public const string WindowsDaemonTaskName = "HaspraDaemon";
    public const string WindowsTunnelTaskName = "HaspraCloudflared";
    public const string LinuxDaemonUnitName = "haspra.service";
    public const string LinuxTunnelUnitName = "haspra-cloudflared.service";
    public const string MacOsDaemonLabel = "com.haspra.daemon";
    public const string MacOsTunnelLabel = "com.haspra.cloudflared";

    private static readonly TimeSpan WindowsStopSettleDelay = TimeSpan.FromMilliseconds(1500);

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex TunnelIdentifierRegex();

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,64}\$?$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeUnixUserRegex();

    private sealed class Utf8StringWriter : StringWriter
    {
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        public override Encoding Encoding => Utf8NoBom;
    }

    private enum ServiceAction
    {
        Install,
        Uninstall,
        Restart,
        Status
    }

    private enum TargetOs
    {
        Windows,
        Linux,
        MacOs
    }

    private sealed class ParsedArgs
    {
        public bool ShowHelp { get; set; }
        public ServiceAction Action { get; set; }
        public string? WithTunnel { get; set; }
        public bool IsUserScope { get; set; }
        public bool DryRun { get; set; }
    }

    public static bool IsValidTunnelIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) && TunnelIdentifierRegex().IsMatch(value);

    public static async Task<int> ExecuteAsync(
        string[] args,
        TextWriter? stdout = null,
        TextWriter? stderr = null,
        CancellationToken ct = default,
        string? targetOsOverride = null,
        string? executablePathOverride = null)
    {
        var outWriter = stdout ?? Console.Out;
        var errWriter = stderr ?? Console.Error;

        if (!TryParseArgs(args, out var parsed, out var parseError))
        {
            errWriter.WriteLine(parseError);
            WriteUsage(errWriter);
            return 1;
        }

        if (parsed.ShowHelp)
        {
            WriteUsage(outWriter);
            return 0;
        }

        if (parsed.WithTunnel is not null && !IsValidTunnelIdentifier(parsed.WithTunnel))
        {
            errWriter.WriteLine(
                $"Invalid --with-tunnel identifier '{parsed.WithTunnel}'. Must match ^[A-Za-z0-9][A-Za-z0-9._-]{{0,127}}$ (cannot start with '-', no spaces or shell/XML metacharacters).");
            return 1;
        }

        if (!TryResolveTargetOs(targetOsOverride, out var targetOs))
        {
            errWriter.WriteLine($"Unsupported operating system '{targetOsOverride ?? Environment.OSVersion.Platform.ToString()}'.");
            return 1;
        }

        var exePath = ResolveExecutablePath(executablePathOverride, targetOs);

        return targetOs switch
        {
            TargetOs.Windows => await HandleWindowsAsync(parsed, exePath, outWriter, errWriter, ct).ConfigureAwait(false),
            TargetOs.Linux => await HandleLinuxAsync(parsed, exePath, outWriter, errWriter, ct).ConfigureAwait(false),
            TargetOs.MacOs => await HandleMacOsAsync(parsed, exePath, outWriter, errWriter, ct).ConfigureAwait(false),
            _ => 1
        };
    }

    public static string BuildWindowsTaskXml(
        string executablePath,
        string arguments,
        string description,
        string? workingDirectory = null,
        string? userId = null,
        bool hiddenConsole = true)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            throw new ArgumentException("Executable path cannot be empty.", nameof(executablePath));

        RejectControlChars(executablePath, nameof(executablePath));
        if (executablePath.Contains('"'))
            throw new ArgumentException("Executable path cannot contain double-quote characters.", nameof(executablePath));
        if (executablePath.TrimEnd().EndsWith('\\'))
            throw new ArgumentException("Executable path cannot end with a trailing backslash.", nameof(executablePath));
        RejectControlChars(arguments, nameof(arguments));
        RejectControlChars(description, nameof(description));
        if (workingDirectory is not null) RejectControlChars(workingDirectory, nameof(workingDirectory));

        var resolvedUserId = !string.IsNullOrWhiteSpace(userId)
            ? userId.Trim()
            : (!string.IsNullOrWhiteSpace(Environment.UserDomainName)
                ? $"{Environment.UserDomainName}\\{Environment.UserName}"
                : Environment.UserName);
        if (string.IsNullOrWhiteSpace(resolvedUserId))
        {
            resolvedUserId = "haspra";
        }
        RejectControlChars(resolvedUserId, nameof(userId));

        const string taskNs = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        using var sw = new StringWriter();
        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "  ",
            OmitXmlDeclaration = false,
            Encoding = Encoding.Unicode
        };

        using (var writer = XmlWriter.Create(sw, settings))
        {
            writer.WriteStartDocument();
            writer.WriteStartElement("Task", taskNs);
            writer.WriteAttributeString("version", "1.2");

            writer.WriteStartElement("RegistrationInfo", taskNs);
            writer.WriteElementString("Description", taskNs, description);
            writer.WriteEndElement();

            writer.WriteStartElement("Triggers", taskNs);
            writer.WriteStartElement("LogonTrigger", taskNs);
            writer.WriteElementString("Enabled", taskNs, "true");
            writer.WriteElementString("UserId", taskNs, resolvedUserId);
            writer.WriteEndElement();
            writer.WriteEndElement();

            writer.WriteStartElement("Principals", taskNs);
            writer.WriteStartElement("Principal", taskNs);
            writer.WriteAttributeString("id", "Author");
            writer.WriteElementString("UserId", taskNs, resolvedUserId);
            writer.WriteElementString("LogonType", taskNs, "InteractiveToken");
            writer.WriteElementString("RunLevel", taskNs, "LeastPrivilege");
            writer.WriteEndElement();
            writer.WriteEndElement();

            writer.WriteStartElement("Settings", taskNs);
            writer.WriteElementString("MultipleInstancesPolicy", taskNs, "IgnoreNew");
            writer.WriteElementString("DisallowStartIfOnBatteries", taskNs, "false");
            writer.WriteElementString("StopIfGoingOnBatteries", taskNs, "false");
            writer.WriteElementString("AllowHardTerminate", taskNs, "true");
            writer.WriteElementString("StartWhenAvailable", taskNs, "true");
            writer.WriteElementString("RunOnlyIfNetworkAvailable", taskNs, "false");
            writer.WriteElementString("AllowStartOnDemand", taskNs, "true");
            writer.WriteElementString("Enabled", taskNs, "true");
            writer.WriteElementString("Hidden", taskNs, "true");
            writer.WriteElementString("RunOnlyIfIdle", taskNs, "false");
            writer.WriteElementString("WakeToRun", taskNs, "false");
            writer.WriteElementString("ExecutionTimeLimit", taskNs, "PT0S");
            writer.WriteElementString("Priority", taskNs, "7");
            writer.WriteStartElement("RestartOnFailure", taskNs);
            writer.WriteElementString("Interval", taskNs, "PT1M");
            writer.WriteElementString("Count", taskNs, "3");
            writer.WriteEndElement();
            writer.WriteEndElement();

            var execCommand = hiddenConsole ? WindowsHeadlessHostCommand : executablePath;
            var execArguments = hiddenConsole
                ? BuildHiddenWindowsCommandLine(executablePath, arguments)
                : arguments;

            writer.WriteStartElement("Actions", taskNs);
            writer.WriteAttributeString("Context", "Author");
            writer.WriteStartElement("Exec", taskNs);
            writer.WriteElementString("Command", taskNs, execCommand);
            if (!string.IsNullOrWhiteSpace(execArguments))
            {
                writer.WriteElementString("Arguments", taskNs, execArguments);
            }
            if (!string.IsNullOrWhiteSpace(workingDirectory))
            {
                writer.WriteElementString("WorkingDirectory", taskNs, workingDirectory);
            }
            writer.WriteEndElement();
            writer.WriteEndElement();

            writer.WriteEndElement();
            writer.WriteEndDocument();
        }

        return sw.ToString();
    }

    public static string BuildSystemdServiceUnit(
        string executablePath,
        string? arguments,
        string description,
        string? runAsUser,
        bool isUserUnit)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            throw new ArgumentException("Executable path cannot be empty.", nameof(executablePath));

        RejectControlChars(executablePath, nameof(executablePath));
        if (arguments is not null) RejectControlChars(arguments, nameof(arguments));
        RejectControlChars(description, nameof(description));
        if (runAsUser is not null) RejectControlChars(runAsUser, nameof(runAsUser));

        var escapedExe = executablePath.Contains(' ') ? $"\"{executablePath}\"" : executablePath;
        var execStart = string.IsNullOrWhiteSpace(arguments) ? escapedExe : $"{escapedExe} {arguments}";

        var lines = new List<string>
        {
            "[Unit]",
            $"Description={description}",
            "After=network-online.target",
            "Wants=network-online.target",
            "",
            "[Service]",
            "Type=simple"
        };

        if (!isUserUnit && !string.IsNullOrWhiteSpace(runAsUser))
        {
            lines.Add($"User={runAsUser}");
        }

        lines.Add($"ExecStart={execStart}");
        lines.Add("Restart=on-failure");
        lines.Add("RestartSec=3");
        lines.Add("Environment=DOTNET_EnableWriteXorExecute=0");
        lines.Add("UMask=0077");
        lines.Add("NoNewPrivileges=true");

        if (!isUserUnit)
        {
            lines.Add("PrivateTmp=true");
        }

        lines.Add("");
        lines.Add("[Install]");
        lines.Add(isUserUnit ? "WantedBy=default.target" : "WantedBy=multi-user.target");
        lines.Add("");

        return string.Join('\n', lines);
    }

    public static string BuildMacOsLaunchAgentPlist(
        string label,
        string executablePath,
        IReadOnlyList<string> arguments,
        string logDir)
    {
        if (string.IsNullOrWhiteSpace(label))
            throw new ArgumentException("Label cannot be empty.", nameof(label));
        if (string.IsNullOrWhiteSpace(executablePath))
            throw new ArgumentException("Executable path cannot be empty.", nameof(executablePath));

        RejectControlChars(label, nameof(label));
        RejectControlChars(executablePath, nameof(executablePath));
        RejectControlChars(logDir, nameof(logDir));
        foreach (var arg in arguments)
        {
            RejectControlChars(arg, nameof(arguments));
        }

        var normalizedLogDir = logDir.TrimEnd('/', '\\');
        var stdoutLog = $"{normalizedLogDir}/{label}.stdout.log";
        var stderrLog = $"{normalizedLogDir}/{label}.stderr.log";

        using var sw = new Utf8StringWriter();
        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "  ",
            OmitXmlDeclaration = false,
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            NewLineChars = "\n"
        };

        using (var writer = XmlWriter.Create(sw, settings))
        {
            writer.WriteStartDocument();
            writer.WriteDocType("plist", "-//Apple//DTD PLIST 1.0//EN", "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null);
            writer.WriteStartElement("plist");
            writer.WriteAttributeString("version", "1.0");
            writer.WriteStartElement("dict");

            writer.WriteElementString("key", "Label");
            writer.WriteElementString("string", label);

            writer.WriteElementString("key", "ProgramArguments");
            writer.WriteStartElement("array");
            writer.WriteElementString("string", executablePath);
            foreach (var arg in arguments)
            {
                writer.WriteElementString("string", arg);
            }
            writer.WriteEndElement();

            writer.WriteElementString("key", "RunAtLoad");
            writer.WriteStartElement("true");
            writer.WriteEndElement();

            writer.WriteElementString("key", "KeepAlive");
            writer.WriteStartElement("true");
            writer.WriteEndElement();

            writer.WriteElementString("key", "StandardOutPath");
            writer.WriteElementString("string", stdoutLog);

            writer.WriteElementString("key", "StandardErrorPath");
            writer.WriteElementString("string", stderrLog);

            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteEndDocument();
        }

        return sw.ToString();
    }

    public static async Task<bool> TryRestartInstalledServiceAsync(
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct = default,
        bool quietWhenMissing = false)
    {
        if (OperatingSystem.IsWindows())
        {
            var query = await RunProcessAsync("schtasks.exe", ["/Query", "/TN", WindowsDaemonTaskName], ct).ConfigureAwait(false);
            if (query.ExitCode != 0)
            {
                if (!quietWhenMissing)
                {
                    stdout.WriteLine($"No installed Windows scheduled task '{WindowsDaemonTaskName}' found to restart.");
                }

                return false;
            }

            var stop = await RunProcessAsync("schtasks.exe", ["/End", "/TN", WindowsDaemonTaskName], ct).ConfigureAwait(false);
            if (stop.ExitCode == 0)
            {
                await Task.Delay(WindowsStopSettleDelay, ct).ConfigureAwait(false);
            }

            var start = await RunProcessAsync("schtasks.exe", ["/Run", "/TN", WindowsDaemonTaskName], ct).ConfigureAwait(false);
            if (start.ExitCode == 0)
            {
                stdout.WriteLine($"Restarted Windows scheduled task '{WindowsDaemonTaskName}'.");
                return true;
            }

            stderr.WriteLine($"Failed to restart '{WindowsDaemonTaskName}': {start.CombinedOutput}");
            return false;
        }

        if (OperatingSystem.IsLinux())
        {
            var userUnit = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".config", "systemd", "user", LinuxDaemonUnitName);

            if (File.Exists(userUnit))
            {
                return await RestartLinuxUnitAsync(isUserScope: true, stdout, stderr, ct).ConfigureAwait(false);
            }

            var systemUnit = $"/etc/systemd/system/{LinuxDaemonUnitName}";
            if (File.Exists(systemUnit))
            {
                return await RestartLinuxUnitAsync(isUserScope: false, stdout, stderr, ct).ConfigureAwait(false);
            }

            if (!quietWhenMissing)
            {
                stdout.WriteLine("No installed systemd service found to restart.");
            }

            return false;
        }

        if (OperatingSystem.IsMacOS())
        {
            var plistPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Library", "LaunchAgents", $"{MacOsDaemonLabel}.plist");
            if (!File.Exists(plistPath))
            {
                if (!quietWhenMissing)
                {
                    stdout.WriteLine($"No installed LaunchAgent '{MacOsDaemonLabel}' found to restart.");
                }

                return false;
            }

            return await RestartMacOsPlistAsync(plistPath, stdout, stderr, ct).ConfigureAwait(false);
        }

        return false;
    }

    private static async Task<bool> RestartLinuxUnitAsync(
        bool isUserScope,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        var res = await RunSystemctlAsync(isUserScope, ["restart", LinuxDaemonUnitName], ct).ConfigureAwait(false);
        if (res.ExitCode == 0)
        {
            stdout.WriteLine(isUserScope
                ? $"Restarted user systemd service '{LinuxDaemonUnitName}'."
                : $"Restarted systemd service '{LinuxDaemonUnitName}'.");
            return true;
        }

        stderr.WriteLine(isUserScope
            ? $"Failed to restart user systemd service: {res.CombinedOutput}"
            : $"Failed to restart systemd service (try with sudo): {res.CombinedOutput}");
        return false;
    }

    private static async Task<bool> RestartMacOsPlistAsync(
        string plistPath,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        await RunProcessAsync("launchctl", ["unload", plistPath], ct).ConfigureAwait(false);
        var load = await RunProcessAsync("launchctl", ["load", "-w", plistPath], ct).ConfigureAwait(false);
        if (load.ExitCode == 0)
        {
            stdout.WriteLine($"Restarted LaunchAgent '{MacOsDaemonLabel}'.");
            return true;
        }

        stderr.WriteLine($"Failed to restart LaunchAgent: {load.CombinedOutput}");
        return false;
    }

    private static string BuildHiddenWindowsCommandLine(string executablePath, string arguments)
    {
        var quotedExe = $"\"{executablePath}\"";
        var targetCmd = string.IsNullOrWhiteSpace(arguments)
            ? quotedExe
            : $"{quotedExe} {arguments}";
        return $"--headless {targetCmd}";
    }

    private static async Task<int> HandleWindowsAsync(
        ParsedArgs parsed,
        string exePath,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        var workingDir = Path.GetDirectoryName(exePath);

        if (parsed.Action == ServiceAction.Install)
        {
            var daemonXml = BuildWindowsTaskXml(
                executablePath: exePath,
                arguments: string.Empty,
                description: "Haspra Local Workspace MCP & Admin Daemon",
                workingDirectory: workingDir);

            string? tunnelXml = null;
            string? cloudflaredPath = null;
            if (parsed.WithTunnel is not null)
            {
                cloudflaredPath = parsed.DryRun
                    ? "cloudflared.exe"
                    : TryFindExecutableOnPath("cloudflared.exe", "cloudflared");

                if (cloudflaredPath is null)
                {
                    stderr.WriteLine("'cloudflared' executable was not found in PATH. Install cloudflared first or omit --with-tunnel.");
                    return 1;
                }

                tunnelXml = BuildWindowsTaskXml(
                    executablePath: cloudflaredPath,
                    arguments: $"tunnel run {parsed.WithTunnel}",
                    description: $"Haspra Cloudflare Tunnel ({parsed.WithTunnel})");
            }

            if (parsed.DryRun)
            {
                stdout.WriteLine($"[DRY-RUN] Windows Task XML ({WindowsDaemonTaskName}):");
                stdout.WriteLine(daemonXml);
                stdout.WriteLine($"[DRY-RUN] Command: schtasks.exe /Create /TN {WindowsDaemonTaskName} /XML <temp-xml> /F");
                stdout.WriteLine($"[DRY-RUN] Command: schtasks.exe /Run /TN {WindowsDaemonTaskName}");

                if (tunnelXml is not null)
                {
                    stdout.WriteLine();
                    stdout.WriteLine($"[DRY-RUN] Windows Task XML ({WindowsTunnelTaskName}):");
                    stdout.WriteLine(tunnelXml);
                    stdout.WriteLine($"[DRY-RUN] Command: schtasks.exe /Create /TN {WindowsTunnelTaskName} /XML <temp-xml> /F");
                    stdout.WriteLine($"[DRY-RUN] Command: schtasks.exe /Run /TN {WindowsTunnelTaskName}");
                }

                return 0;
            }

            var daemonInstalled = await InstallWindowsTaskAsync(WindowsDaemonTaskName, daemonXml, stdout, stderr, ct).ConfigureAwait(false);
            if (!daemonInstalled) return 1;

            if (tunnelXml is not null)
            {
                var tunnelInstalled = await InstallWindowsTaskAsync(WindowsTunnelTaskName, tunnelXml, stdout, stderr, ct).ConfigureAwait(false);
                if (!tunnelInstalled) return 1;
            }

            return 0;
        }

        if (parsed.Action == ServiceAction.Restart)
        {
            if (parsed.DryRun)
            {
                stdout.WriteLine($"[DRY-RUN] Command: schtasks.exe /End /TN {WindowsDaemonTaskName}");
                stdout.WriteLine($"[DRY-RUN] Command: schtasks.exe /Run /TN {WindowsDaemonTaskName}");
                return 0;
            }

            var restarted = await TryRestartInstalledServiceAsync(stdout, stderr, ct, quietWhenMissing: false).ConfigureAwait(false);
            return restarted ? 0 : 1;
        }

        if (parsed.Action == ServiceAction.Uninstall)
        {
            if (parsed.DryRun)
            {
                stdout.WriteLine($"[DRY-RUN] Command: schtasks.exe /End /TN {WindowsDaemonTaskName}");
                stdout.WriteLine($"[DRY-RUN] Command: schtasks.exe /Delete /TN {WindowsDaemonTaskName} /F");
                stdout.WriteLine($"[DRY-RUN] Command: schtasks.exe /End /TN {WindowsTunnelTaskName} (if present)");
                stdout.WriteLine($"[DRY-RUN] Command: schtasks.exe /Delete /TN {WindowsTunnelTaskName} /F (if present)");
                return 0;
            }

            await RunProcessAsync("schtasks.exe", ["/End", "/TN", WindowsDaemonTaskName], ct).ConfigureAwait(false);
            var del = await RunProcessAsync("schtasks.exe", ["/Delete", "/TN", WindowsDaemonTaskName, "/F"], ct).ConfigureAwait(false);
            if (del.ExitCode == 0)
            {
                stdout.WriteLine($"Uninstalled Windows scheduled task '{WindowsDaemonTaskName}'.");
            }
            else
            {
                stdout.WriteLine($"Task '{WindowsDaemonTaskName}' was not installed or could not be removed: {del.CombinedOutput}");
            }

            var tunnelQuery = await RunProcessAsync("schtasks.exe", ["/Query", "/TN", WindowsTunnelTaskName], ct).ConfigureAwait(false);
            if (tunnelQuery.ExitCode == 0)
            {
                await RunProcessAsync("schtasks.exe", ["/End", "/TN", WindowsTunnelTaskName], ct).ConfigureAwait(false);
                var delTunnel = await RunProcessAsync("schtasks.exe", ["/Delete", "/TN", WindowsTunnelTaskName, "/F"], ct).ConfigureAwait(false);
                if (delTunnel.ExitCode == 0)
                {
                    stdout.WriteLine($"Uninstalled Windows scheduled task '{WindowsTunnelTaskName}'.");
                }
            }

            return 0;
        }

        // Status
        if (parsed.DryRun)
        {
            stdout.WriteLine($"[DRY-RUN] Command: schtasks.exe /Query /TN {WindowsDaemonTaskName} /FO LIST");
            return 0;
        }

        var status = await RunProcessAsync("schtasks.exe", ["/Query", "/TN", WindowsDaemonTaskName, "/FO", "LIST"], ct).ConfigureAwait(false);
        if (status.ExitCode == 0)
        {
            stdout.WriteLine(status.Stdout.Trim());
        }
        else
        {
            stdout.WriteLine($"Windows scheduled task '{WindowsDaemonTaskName}' is not installed.");
        }

        var tunnelStatus = await RunProcessAsync("schtasks.exe", ["/Query", "/TN", WindowsTunnelTaskName, "/FO", "LIST"], ct).ConfigureAwait(false);
        if (tunnelStatus.ExitCode == 0)
        {
            stdout.WriteLine();
            stdout.WriteLine(tunnelStatus.Stdout.Trim());
        }

        return status.ExitCode == 0 ? 0 : 1;
    }

    private static async Task<bool> InstallWindowsTaskAsync(
        string taskName,
        string taskXml,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        var existing = await RunProcessAsync("schtasks.exe", ["/Query", "/TN", taskName], ct).ConfigureAwait(false);
        if (existing.ExitCode == 0)
        {
            var stop = await RunProcessAsync("schtasks.exe", ["/End", "/TN", taskName], ct).ConfigureAwait(false);
            if (stop.ExitCode == 0)
            {
                await Task.Delay(WindowsStopSettleDelay, ct).ConfigureAwait(false);
            }
        }

        var tempXmlPath = Path.Combine(Path.GetTempPath(), $"haspra-task-{Guid.NewGuid():N}.xml");
        try
        {
            // Windows schtasks.exe loads /XML into a UTF-16 COM BSTR for MSXML6; write UTF-16LE with BOM matching encoding="utf-16".
            await File.WriteAllTextAsync(tempXmlPath, taskXml, Encoding.Unicode, ct).ConfigureAwait(false);

            var create = await RunProcessAsync(
                "schtasks.exe",
                ["/Create", "/TN", taskName, "/XML", tempXmlPath, "/F"],
                ct).ConfigureAwait(false);

            if (create.ExitCode != 0)
            {
                stderr.WriteLine($"Failed to create Windows scheduled task '{taskName}': {create.CombinedOutput}");
                return false;
            }

            var run = await RunProcessAsync("schtasks.exe", ["/Run", "/TN", taskName], ct).ConfigureAwait(false);
            if (run.ExitCode != 0)
            {
                stderr.WriteLine($"Created task '{taskName}', but failed to start it immediately: {run.CombinedOutput}");
                return false;
            }

            stdout.WriteLine($"Installed and started Windows scheduled task '{taskName}'.");
            return true;
        }
        finally
        {
            try { if (File.Exists(tempXmlPath)) File.Delete(tempXmlPath); } catch { }
        }
    }

    private static async Task<int> HandleLinuxAsync(
        ParsedArgs parsed,
        string exePath,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var unitDir = parsed.IsUserScope
            ? $"{home.TrimEnd('/')}/.config/systemd/user"
            : "/etc/systemd/system";
        var daemonUnitPath = $"{unitDir}/{LinuxDaemonUnitName}";
        var tunnelUnitPath = $"{unitDir}/{LinuxTunnelUnitName}";
        var systemctlScopePrefix = parsed.IsUserScope ? "--user " : string.Empty;

        if (parsed.Action == ServiceAction.Install)
        {
            var runAsUser = parsed.IsUserScope
                ? null
                : ResolveLinuxSystemRunAsUser(Environment.GetEnvironmentVariable("SUDO_USER"), Environment.UserName);
            var daemonUnit = BuildSystemdServiceUnit(
                executablePath: exePath,
                arguments: null,
                description: "Haspra Local Workspace MCP & Admin Daemon",
                runAsUser: runAsUser,
                isUserUnit: parsed.IsUserScope);

            string? tunnelUnit = null;
            if (parsed.WithTunnel is not null)
            {
                var cloudflaredPath = parsed.DryRun
                    ? "/usr/bin/cloudflared"
                    : TryFindExecutableOnPath("cloudflared");

                if (cloudflaredPath is null)
                {
                    stderr.WriteLine("'cloudflared' executable was not found in PATH. Install cloudflared first or omit --with-tunnel.");
                    return 1;
                }

                tunnelUnit = BuildSystemdServiceUnit(
                    executablePath: cloudflaredPath,
                    arguments: $"tunnel run {parsed.WithTunnel}",
                    description: $"Haspra Cloudflare Tunnel ({parsed.WithTunnel})",
                    runAsUser: runAsUser,
                    isUserUnit: parsed.IsUserScope);
            }

            if (parsed.DryRun)
            {
                stdout.WriteLine($"[DRY-RUN] Unit path: {daemonUnitPath}");
                stdout.WriteLine(daemonUnit);
                stdout.WriteLine($"[DRY-RUN] Command: systemctl {systemctlScopePrefix}daemon-reload");
                stdout.WriteLine($"[DRY-RUN] Command: systemctl {systemctlScopePrefix}enable --now {LinuxDaemonUnitName}");

                if (tunnelUnit is not null)
                {
                    stdout.WriteLine();
                    stdout.WriteLine($"[DRY-RUN] Unit path: {tunnelUnitPath}");
                    stdout.WriteLine(tunnelUnit);
                    stdout.WriteLine($"[DRY-RUN] Command: systemctl {systemctlScopePrefix}enable --now {LinuxTunnelUnitName}");
                }

                return 0;
            }

            try
            {
                Directory.CreateDirectory(unitDir);
                await CliCommandHandler.WriteFileAtomicAsync(daemonUnitPath, daemonUnit, restrictUnixPermissions: false, ct).ConfigureAwait(false);
                if (tunnelUnit is not null)
                {
                    await CliCommandHandler.WriteFileAtomicAsync(tunnelUnitPath, tunnelUnit, restrictUnixPermissions: false, ct).ConfigureAwait(false);
                }
            }
            catch (UnauthorizedAccessException)
            {
                stderr.WriteLine($"Permission denied writing '{daemonUnitPath}'. Run with sudo or pass --user for a rootless user service.");
                return 1;
            }

            var reload = await RunSystemctlAsync(parsed.IsUserScope, ["daemon-reload"], ct).ConfigureAwait(false);
            if (reload.ExitCode != 0)
            {
                stderr.WriteLine($"systemctl daemon-reload failed: {reload.CombinedOutput}");
                return 1;
            }

            var enable = await RunSystemctlAsync(parsed.IsUserScope, ["enable", "--now", LinuxDaemonUnitName], ct).ConfigureAwait(false);
            if (enable.ExitCode != 0)
            {
                stderr.WriteLine($"Failed to enable/start '{LinuxDaemonUnitName}': {enable.CombinedOutput}");
                return 1;
            }

            stdout.WriteLine($"Installed and started systemd unit: {daemonUnitPath}");

            if (tunnelUnit is not null)
            {
                var enableTunnel = await RunSystemctlAsync(parsed.IsUserScope, ["enable", "--now", LinuxTunnelUnitName], ct).ConfigureAwait(false);
                if (enableTunnel.ExitCode != 0)
                {
                    stderr.WriteLine($"Failed to enable/start '{LinuxTunnelUnitName}': {enableTunnel.CombinedOutput}");
                    return 1;
                }

                stdout.WriteLine($"Installed and started systemd unit: {tunnelUnitPath}");
            }

            return 0;
        }

        if (parsed.Action == ServiceAction.Restart)
        {
            if (parsed.DryRun)
            {
                stdout.WriteLine($"[DRY-RUN] Command: systemctl {systemctlScopePrefix}restart {LinuxDaemonUnitName}");
                return 0;
            }

            var userDaemonUnitPath = $"{home.TrimEnd('/')}/.config/systemd/user/{LinuxDaemonUnitName}";
            var systemDaemonUnitPath = $"/etc/systemd/system/{LinuxDaemonUnitName}";

            bool effectiveUserScope;
            if (parsed.IsUserScope)
            {
                if (!File.Exists(userDaemonUnitPath))
                {
                    stdout.WriteLine($"No installed user systemd service '{LinuxDaemonUnitName}' found to restart.");
                    return 1;
                }

                effectiveUserScope = true;
            }
            else if (File.Exists(systemDaemonUnitPath))
            {
                effectiveUserScope = false;
            }
            else if (File.Exists(userDaemonUnitPath))
            {
                effectiveUserScope = true;
            }
            else
            {
                stdout.WriteLine("No installed systemd service found to restart.");
                return 1;
            }

            var restarted = await RestartLinuxUnitAsync(effectiveUserScope, stdout, stderr, ct).ConfigureAwait(false);
            return restarted ? 0 : 1;
        }

        if (parsed.Action == ServiceAction.Uninstall)
        {
            if (parsed.DryRun)
            {
                stdout.WriteLine($"[DRY-RUN] Command: systemctl {systemctlScopePrefix}disable --now {LinuxDaemonUnitName}");
                stdout.WriteLine($"[DRY-RUN] Remove: {daemonUnitPath}");
                stdout.WriteLine($"[DRY-RUN] Command: systemctl {systemctlScopePrefix}daemon-reload");
                return 0;
            }

            await RunSystemctlAsync(parsed.IsUserScope, ["disable", "--now", LinuxDaemonUnitName], ct).ConfigureAwait(false);
            if (File.Exists(daemonUnitPath))
            {
                File.Delete(daemonUnitPath);
            }

            if (File.Exists(tunnelUnitPath))
            {
                await RunSystemctlAsync(parsed.IsUserScope, ["disable", "--now", LinuxTunnelUnitName], ct).ConfigureAwait(false);
                File.Delete(tunnelUnitPath);
            }

            await RunSystemctlAsync(parsed.IsUserScope, ["daemon-reload"], ct).ConfigureAwait(false);
            stdout.WriteLine($"Uninstalled systemd service '{LinuxDaemonUnitName}'.");
            return 0;
        }

        // Status
        if (parsed.DryRun)
        {
            stdout.WriteLine($"[DRY-RUN] Command: systemctl {systemctlScopePrefix}status {LinuxDaemonUnitName} --no-pager");
            return 0;
        }

        var status = await RunSystemctlAsync(parsed.IsUserScope, ["status", LinuxDaemonUnitName, "--no-pager"], ct).ConfigureAwait(false);
        stdout.WriteLine(status.CombinedOutput);
        return status.ExitCode;
    }

    private static async Task<int> HandleMacOsAsync(
        ParsedArgs parsed,
        string exePath,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('/', '\\');
        var agentsDir = $"{home}/Library/LaunchAgents";
        var logDir = $"{home}/Library/Logs/Haspra";
        var daemonPlistPath = $"{agentsDir}/{MacOsDaemonLabel}.plist";
        var tunnelPlistPath = $"{agentsDir}/{MacOsTunnelLabel}.plist";

        if (parsed.Action == ServiceAction.Install)
        {
            var daemonPlist = BuildMacOsLaunchAgentPlist(MacOsDaemonLabel, exePath, [], logDir);

            string? tunnelPlist = null;
            if (parsed.WithTunnel is not null)
            {
                var cloudflaredPath = parsed.DryRun
                    ? "/opt/homebrew/bin/cloudflared"
                    : TryFindExecutableOnPath("cloudflared");

                if (cloudflaredPath is null)
                {
                    stderr.WriteLine("'cloudflared' executable was not found in PATH. Install cloudflared first or omit --with-tunnel.");
                    return 1;
                }

                tunnelPlist = BuildMacOsLaunchAgentPlist(
                    MacOsTunnelLabel,
                    cloudflaredPath,
                    ["tunnel", "run", parsed.WithTunnel],
                    logDir);
            }

            if (parsed.DryRun)
            {
                stdout.WriteLine($"[DRY-RUN] LaunchAgent plist: {daemonPlistPath}");
                stdout.WriteLine(daemonPlist);
                stdout.WriteLine($"[DRY-RUN] Command: launchctl load -w {daemonPlistPath}");

                if (tunnelPlist is not null)
                {
                    stdout.WriteLine();
                    stdout.WriteLine($"[DRY-RUN] LaunchAgent plist: {tunnelPlistPath}");
                    stdout.WriteLine(tunnelPlist);
                    stdout.WriteLine($"[DRY-RUN] Command: launchctl load -w {tunnelPlistPath}");
                }

                return 0;
            }

            Directory.CreateDirectory(agentsDir);
            Directory.CreateDirectory(logDir);
            await CliCommandHandler.WriteFileAtomicAsync(daemonPlistPath, daemonPlist, restrictUnixPermissions: false, ct).ConfigureAwait(false);
            await RunProcessAsync("launchctl", ["unload", daemonPlistPath], ct).ConfigureAwait(false);
            var load = await RunProcessAsync("launchctl", ["load", "-w", daemonPlistPath], ct).ConfigureAwait(false);
            if (load.ExitCode != 0)
            {
                stderr.WriteLine($"Failed to load LaunchAgent '{MacOsDaemonLabel}': {load.CombinedOutput}");
                return 1;
            }

            stdout.WriteLine($"Installed and loaded LaunchAgent: {daemonPlistPath}");

            if (tunnelPlist is not null)
            {
                await CliCommandHandler.WriteFileAtomicAsync(tunnelPlistPath, tunnelPlist, restrictUnixPermissions: false, ct).ConfigureAwait(false);
                await RunProcessAsync("launchctl", ["unload", tunnelPlistPath], ct).ConfigureAwait(false);
                var loadTunnel = await RunProcessAsync("launchctl", ["load", "-w", tunnelPlistPath], ct).ConfigureAwait(false);
                if (loadTunnel.ExitCode != 0)
                {
                    stderr.WriteLine($"Failed to load LaunchAgent '{MacOsTunnelLabel}': {loadTunnel.CombinedOutput}");
                    return 1;
                }

                stdout.WriteLine($"Installed and loaded LaunchAgent: {tunnelPlistPath}");
            }

            return 0;
        }

        if (parsed.Action == ServiceAction.Restart)
        {
            if (parsed.DryRun)
            {
                stdout.WriteLine($"[DRY-RUN] Command: launchctl unload {daemonPlistPath}");
                stdout.WriteLine($"[DRY-RUN] Command: launchctl load -w {daemonPlistPath}");
                return 0;
            }

            if (!File.Exists(daemonPlistPath))
            {
                stdout.WriteLine($"No installed LaunchAgent '{MacOsDaemonLabel}' found to restart.");
                return 1;
            }

            var restarted = await RestartMacOsPlistAsync(daemonPlistPath, stdout, stderr, ct).ConfigureAwait(false);
            return restarted ? 0 : 1;
        }

        if (parsed.Action == ServiceAction.Uninstall)
        {
            if (parsed.DryRun)
            {
                stdout.WriteLine($"[DRY-RUN] Command: launchctl unload {daemonPlistPath}");
                stdout.WriteLine($"[DRY-RUN] Remove: {daemonPlistPath}");
                return 0;
            }

            if (File.Exists(daemonPlistPath))
            {
                await RunProcessAsync("launchctl", ["unload", daemonPlistPath], ct).ConfigureAwait(false);
                File.Delete(daemonPlistPath);
            }

            if (File.Exists(tunnelPlistPath))
            {
                await RunProcessAsync("launchctl", ["unload", tunnelPlistPath], ct).ConfigureAwait(false);
                File.Delete(tunnelPlistPath);
            }

            stdout.WriteLine($"Uninstalled LaunchAgent '{MacOsDaemonLabel}'.");
            return 0;
        }

        // Status
        if (parsed.DryRun)
        {
            stdout.WriteLine($"[DRY-RUN] Command: launchctl list {MacOsDaemonLabel}");
            return 0;
        }

        var status = await RunProcessAsync("launchctl", ["list", MacOsDaemonLabel], ct).ConfigureAwait(false);
        stdout.WriteLine(status.CombinedOutput);
        return status.ExitCode;
    }

    private static Task<ProcessRunResult> RunSystemctlAsync(
        bool isUserScope,
        IReadOnlyList<string> args,
        CancellationToken ct)
    {
        var fullArgs = new List<string>(args.Count + 1);
        if (isUserScope)
        {
            fullArgs.Add("--user");
        }
        fullArgs.AddRange(args);
        return RunProcessAsync("systemctl", fullArgs, ct);
    }

    private sealed record ProcessRunResult(int ExitCode, string Stdout, string Stderr)
    {
        public string CombinedOutput =>
            string.IsNullOrWhiteSpace(Stderr)
                ? Stdout.Trim()
                : string.IsNullOrWhiteSpace(Stdout)
                    ? Stderr.Trim()
                    : $"{Stdout.Trim()}\n{Stderr.Trim()}";
    }

    private static async Task<ProcessRunResult> RunProcessAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                CreateNoWindow = true
            };
            foreach (var arg in arguments)
            {
                psi.ArgumentList.Add(arg);
            }

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return new ProcessRunResult(-1, string.Empty, $"Failed to start '{fileName}'.");
            }

            proc.StandardInput.Close();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(30));

            var outTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var errTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);

            var stdout = await outTask.ConfigureAwait(false);
            var stderr = await errTask.ConfigureAwait(false);
            return new ProcessRunResult(proc.ExitCode, stdout, stderr);
        }
        catch (Exception ex)
        {
            return new ProcessRunResult(-1, string.Empty, ex.Message);
        }
    }

    private static string? TryFindExecutableOnPath(params string[] candidates)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var name in candidates)
            {
                var full = Path.Combine(dir, name);
                if (File.Exists(full))
                {
                    return full;
                }
            }
        }

        return null;
    }

    private static string ResolveExecutablePath(string? overridePath, TargetOs targetOs)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return overridePath.Trim();
        }

        var current = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(current))
        {
            return current;
        }

        return targetOs switch
        {
            TargetOs.Windows => @"C:\Program Files\Haspra\haspra.exe",
            _ => "/usr/local/bin/haspra"
        };
    }

    private static bool TryResolveTargetOs(string? targetOsOverride, out TargetOs targetOs)
    {
        if (!string.IsNullOrWhiteSpace(targetOsOverride))
        {
            switch (targetOsOverride.Trim().ToLowerInvariant())
            {
                case "windows":
                case "win":
                case "win-x64":
                    targetOs = TargetOs.Windows;
                    return true;
                case "linux":
                case "linux-x64":
                    targetOs = TargetOs.Linux;
                    return true;
                case "macos":
                case "osx":
                case "darwin":
                case "osx-arm64":
                case "osx-x64":
                    targetOs = TargetOs.MacOs;
                    return true;
                default:
                    targetOs = default;
                    return false;
            }
        }

        if (OperatingSystem.IsWindows())
        {
            targetOs = TargetOs.Windows;
            return true;
        }

        if (OperatingSystem.IsLinux())
        {
            targetOs = TargetOs.Linux;
            return true;
        }

        if (OperatingSystem.IsMacOS())
        {
            targetOs = TargetOs.MacOs;
            return true;
        }

        targetOs = default;
        return false;
    }

    public static string ResolveLinuxSystemRunAsUser(string? sudoUser, string fallbackUser)
    {
        if (!string.IsNullOrWhiteSpace(sudoUser))
        {
            var trimmed = sudoUser.Trim();
            if (!string.Equals(trimmed, "root", StringComparison.OrdinalIgnoreCase) &&
                !trimmed.Any(char.IsControl) &&
                SafeUnixUserRegex().IsMatch(trimmed))
            {
                return trimmed;
            }
        }

        return fallbackUser;
    }

    private static void RejectControlChars(string value, string paramName)
    {
        if (value.Any(char.IsControl))
        {
            throw new ArgumentException($"Value for '{paramName}' cannot contain control characters.", paramName);
        }
    }

    private static bool TryParseArgs(string[] args, out ParsedArgs parsed, out string error)
    {
        parsed = new ParsedArgs();
        error = string.Empty;

        var startIndex = args.Length > 0 && string.Equals(args[0].Trim(), "service", StringComparison.OrdinalIgnoreCase)
            ? 1
            : 0;

        if (startIndex >= args.Length)
        {
            error = "Missing service action. Expected: install, uninstall, restart, or status.";
            return false;
        }

        var actionToken = args[startIndex].Trim().ToLowerInvariant();
        if (actionToken is "--help" or "-h" or "help")
        {
            parsed.ShowHelp = true;
            return true;
        }

        switch (actionToken)
        {
            case "install":
                parsed.Action = ServiceAction.Install;
                break;
            case "uninstall":
                parsed.Action = ServiceAction.Uninstall;
                break;
            case "restart":
                parsed.Action = ServiceAction.Restart;
                break;
            case "status":
                parsed.Action = ServiceAction.Status;
                break;
            default:
                error = $"Unknown service action '{actionToken}'. Expected: install, uninstall, restart, or status.";
                return false;
        }

        for (var i = startIndex + 1; i < args.Length; i++)
        {
            var arg = args[i].Trim();
            if (arg is "--help" or "-h")
            {
                parsed.ShowHelp = true;
                return true;
            }

            if (string.Equals(arg, "--user", StringComparison.OrdinalIgnoreCase))
            {
                parsed.IsUserScope = true;
                continue;
            }

            if (string.Equals(arg, "--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                parsed.DryRun = true;
                continue;
            }

            if (string.Equals(arg, "--with-tunnel", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length)
                {
                    error = "Missing value for --with-tunnel.";
                    return false;
                }

                parsed.WithTunnel = args[++i].Trim();
                continue;
            }

            if (arg.StartsWith("--with-tunnel=", StringComparison.OrdinalIgnoreCase))
            {
                parsed.WithTunnel = arg["--with-tunnel=".Length..].Trim();
                continue;
            }

            error = $"Unknown option for 'service': '{arg}'.";
            return false;
        }

        return true;
    }

    private static void WriteUsage(TextWriter writer)
    {
        writer.WriteLine("Usage: haspra service <install|uninstall|restart|status> [options]");
        writer.WriteLine("Options:");
        writer.WriteLine("  --with-tunnel <name-or-uuid>   Also manage companion cloudflared tunnel service");
        writer.WriteLine("  --user                         Install Linux systemd unit in ~/.config/systemd/user");
        writer.WriteLine("  --dry-run                      Print generated unit/XML/plist without modifying OS");
    }
}

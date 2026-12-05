using System.Text.Json;
using System.Text.Json.Serialization;

namespace LocalIdeBridge.Core;

/// <summary>
/// Versioned, human-readable application configuration persisted in config.json.
/// Secrets are intentionally excluded and stored exclusively in data/secret.key.
/// </summary>
public sealed class AppConfig
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public bool SetupCompleted { get; set; }
    // Running hosts publish a new list instead of mutating a list being read by agents.
    private readonly object _workspaceConfigLock = new();
    private List<WorkspaceEntry> _trustedWorkspaces = [];
    public List<WorkspaceEntry> TrustedWorkspaces
    {
        get => Volatile.Read(ref _trustedWorkspaces);
        set => Volatile.Write(ref _trustedWorkspaces, value);
    }
    public string? DefaultWorkspace { get; set; }
    public ConnectionSettings Connection { get; set; } = new();
    private AutonomySettings _autonomy = new();
    public AutonomySettings Autonomy
    {
        get=>Volatile.Read(ref _autonomy);
        set=>Volatile.Write(ref _autonomy,value);
    }
    public void SaveSupervisorAutonomy(PortablePaths paths,AutonomySettings settings)
    {
        if(settings.GitPushPolicy is not ("allow" or "deny"))throw new ArgumentException("Invalid Git push policy.");
        lock(_workspaceConfigLock)
        {
            var copy=JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(this,JsonOptions),JsonOptions)!;
            copy.Autonomy=JsonSerializer.Deserialize<AutonomySettings>(JsonSerializer.Serialize(settings,JsonOptions),JsonOptions)!;
            copy.Save(paths);
            Autonomy=copy.Autonomy;
        }
    }
    public SecuritySettings Security { get; set; } = new();
    public RetentionSettings Retention { get; set; } = new();
    public ResourceSettings Resources { get; set; } = new();
    public TuiSettings Tui { get; set; } = new();
    public string DesktopTheme { get; set; } = "graphite";
    public void SaveSupervisorDesktopTheme(PortablePaths paths,string theme)
    {
        if(theme is not ("graphite" or "violet" or "mono" or "light"))throw new ArgumentException("Unknown desktop theme.");
        lock(_workspaceConfigLock)
        {
            var copy=JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(this,JsonOptions),JsonOptions)!;
            copy.DesktopTheme=theme;
            copy.Save(paths);
            DesktopTheme=theme;
        }
    }
    public IntegrationSettings Integrations { get; set; } = new();
    public void SaveSupervisorPublicAccess(PortablePaths paths, bool enabled)
    {
        lock (_workspaceConfigLock)
        {
            var copy=JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(this,JsonOptions),JsonOptions)!;
            copy.Integrations.PublicInvitationsEnabled=enabled;
            copy.Save(paths);
            Integrations.PublicInvitationsEnabled=enabled;
        }
    }
    public void SaveSupervisorToolPreferences(PortablePaths paths,string resultMode,string profile)
    {
        if(resultMode is not ("auto" or "text" or "structured") || profile is not ("standard" or "compact"))
            throw new ArgumentException("Unknown MCP tool preference.");
        lock(_workspaceConfigLock)
        {
            var copy=JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(this,JsonOptions),JsonOptions)!;
            copy.Integrations.McpResultMode=resultMode;
            copy.Integrations.McpToolProfile=profile;
            copy.Save(paths);
            Integrations.McpResultMode=resultMode;
            Integrations.McpToolProfile=profile;
        }
    }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static AppConfig Load(PortablePaths paths)
    {
        if (!File.Exists(paths.ConfigFile))
            return new AppConfig();

        var json = File.ReadAllText(paths.ConfigFile);
        var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? new AppConfig();
        cfg.Normalize();
        return cfg;
    }

    public void Save(PortablePaths paths)
    {
        Normalize();
        var json = JsonSerializer.Serialize(this, JsonOptions) + Environment.NewLine;
        PortablePaths.AtomicWriteAllText(paths.ConfigFile, json);
    }

    /// <summary>
    /// Exports a shareable configuration JSON with machine-local certificate paths sanitized and zero secrets.
    /// </summary>
    public string ExportShareableJson()
    {
        var copy = JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(this, JsonOptions), JsonOptions)!;
        copy.Connection.TlsCertPath = null;
        copy.Connection.TlsCertPasswordEnvVar = null;
        copy.Connection.PublicEndpoint = null;
        return JsonSerializer.Serialize(copy, JsonOptions) + Environment.NewLine;
    }

    public void AddTrustedWorkspace(string path, string? alias = null, bool setAsDefault = false)
    {
        lock (_workspaceConfigLock)
        {
            var full = WorkspaceGuard.NormalizeRoot(path);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var entries = new List<WorkspaceEntry>(TrustedWorkspaces);
            var index = entries.FindIndex(w => string.Equals(WorkspaceGuard.NormalizeRoot(w.Path), full, comparison));
            var existing = index < 0 ? null : entries[index];
            var name = string.IsNullOrWhiteSpace(alias) ? existing?.Name ?? Path.GetFileName(full) : alias.Trim();
            if (entries.Any(w => !string.Equals(WorkspaceGuard.NormalizeRoot(w.Path), full, comparison)
                    && string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"Workspace alias '{name}' is already used by another folder.");
            var entry = new WorkspaceEntry { Name = name, Path = full, AddedAtUtc = existing?.AddedAtUtc ?? DateTimeOffset.UtcNow };
            if (index < 0) entries.Add(entry);
            else entries[index] = entry;
            if (setAsDefault || string.IsNullOrWhiteSpace(DefaultWorkspace))
                DefaultWorkspace = full;
            TrustedWorkspaces = entries;
        }
    }

    // Owner-only live registration: commit to disk before publishing the new trust list.
    internal string AddTrustedWorkspaceAndSave(PortablePaths paths, string path, string? alias)
    {
        lock (_workspaceConfigLock)
        {
            var full = WorkspaceGuard.NormalizeRoot(path);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var existing = TrustedWorkspaces.FirstOrDefault(w => string.Equals(WorkspaceGuard.NormalizeRoot(w.Path), full, comparison));
            if (existing is not null)
            {
                if (!string.IsNullOrWhiteSpace(alias) && !string.Equals(existing.Name, alias.Trim(), StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException($"Folder is already trusted as '{existing.Name}'. Live registration does not rename aliases.");
                return existing.Name;
            }
            var copy = JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(this, JsonOptions), JsonOptions)!;
            copy.AddTrustedWorkspace(full, alias);
            copy.Save(paths);
            DefaultWorkspace = copy.DefaultWorkspace;
            TrustedWorkspaces = copy.TrustedWorkspaces;
            return copy.TrustedWorkspaces.Last().Name;
        }
    }

    public void SaveSupervisorWorkspaceName(PortablePaths paths,string path,string alias)
    {
        if(string.IsNullOrWhiteSpace(alias)||alias.Length>80||alias.Any(char.IsControl))
            throw new ArgumentException("Workspace name must be 1–80 characters.");
        lock(_workspaceConfigLock)
        {
            var comparison=OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal;
            var full=WorkspaceGuard.NormalizeRoot(path);
            if(!TrustedWorkspaces.Any(w=>string.Equals(WorkspaceGuard.NormalizeRoot(w.Path),full,comparison)))
                throw new ArgumentException("Workspace is no longer trusted.");
            var copy=JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(this,JsonOptions),JsonOptions)!;
            copy.AddTrustedWorkspace(full,alias);
            copy.Save(paths);TrustedWorkspaces=copy.TrustedWorkspaces;
        }
    }
    public void SaveSupervisorDefaultWorkspace(PortablePaths paths,string path)
    {
        lock(_workspaceConfigLock)
        {
            var comparison=OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal;
            var full=WorkspaceGuard.NormalizeRoot(path);
            if(!TrustedWorkspaces.Any(w=>string.Equals(WorkspaceGuard.NormalizeRoot(w.Path),full,comparison)))
                throw new ArgumentException("Workspace is no longer trusted.");
            var copy=JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(this,JsonOptions),JsonOptions)!;
            copy.DefaultWorkspace=full;copy.Save(paths);DefaultWorkspace=full;
        }
    }

    public void Normalize()
    {
        SchemaVersion = CurrentSchemaVersion;
        Connection.Port = Math.Clamp(Connection.Port, 0, 65535);
        Security.RequestsPerMinute = Math.Clamp(Security.RequestsPerMinute, 10, 100_000);
        Security.FailedAuthPerMinute = Math.Clamp(Security.FailedAuthPerMinute, 3, 200);
        Security.MaxRequestBodyBytes = Math.Clamp(Security.MaxRequestBodyBytes, 64 * 1024, 64 * 1024 * 1024);
        Retention.MaxLogAgeDays = Math.Clamp(Retention.MaxLogAgeDays, 1, 365);
        Retention.MaxSessionCount = Math.Clamp(Retention.MaxSessionCount, 5, 5_000);
        Retention.MaxSingleLogBytes = Math.Clamp(Retention.MaxSingleLogBytes, 256 * 1024, 256L * 1024 * 1024);
        Retention.MaxToolOutputChars = Math.Clamp(Retention.MaxToolOutputChars, 1_024, 128_000);
        Retention.EditJournalMaxEntries = Math.Clamp(Retention.EditJournalMaxEntries, 20, 5_000);
        Resources.MaxConcurrentJobs = Math.Clamp(Resources.MaxConcurrentJobs, 1, 32);
        Resources.MaxParallelReadSteps = Math.Clamp(Resources.MaxParallelReadSteps, 1, 16);
        Resources.DefaultCommandTimeoutSeconds = Math.Clamp(Resources.DefaultCommandTimeoutSeconds, 5, 7_200);
        Resources.MaxCommandTimeoutSeconds = Math.Clamp(Resources.MaxCommandTimeoutSeconds, 10, 28_800);
        Resources.MemoryCacheMaxEntries = Math.Clamp(Resources.MemoryCacheMaxEntries, 8, 1_024);
        Resources.MemoryCacheMaxBytes = Math.Clamp(Resources.MemoryCacheMaxBytes, 256 * 1024, 64L * 1024 * 1024);
        Resources.TuiEventBufferSize = Math.Clamp(Resources.TuiEventBufferSize, 32, 1_000);
        Tui.RefreshIntervalMs = Math.Clamp(Tui.RefreshIntervalMs, 100, 5_000);
    }

    public string GetEffectiveBaseUrl()
    {
        if (!string.IsNullOrWhiteSpace(Connection.PublicEndpoint))
            return Connection.PublicEndpoint.TrimEnd('/');

        var scheme = Connection.UseHttps ? "https" : "http";
        var host = Connection.ListenHost is "0.0.0.0" or "::" or "*" ? "127.0.0.1" : Connection.ListenHost;
        return $"{scheme}://{host}:{Connection.Port}";
    }
}

public sealed class WorkspaceEntry
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public DateTimeOffset AddedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ConnectionSettings
{
    /// <summary>localhost | direct_https | tunnel</summary>
    public string Mode { get; set; } = "localhost";
    public string ListenHost { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 43170;
    public bool UseHttps { get; set; }
    public string? TlsCertPath { get; set; }
    public string? TlsCertPasswordEnvVar { get; set; }
    public bool AutoGenerateSelfSignedTls { get; set; }
    public string? PublicEndpoint { get; set; }
    /// <summary>none | cloudflared | ssh | custom</summary>
    public string TunnelProvider { get; set; } = "none";
    public string? TunnelExecutable { get; set; }
    public List<string> TunnelArguments { get; set; } = [];
}

public sealed class AutonomySettings
{
    public bool AllowFileWrites { get; set; } = true;
    public bool AllowFileDeletes { get; set; } = true;
    public bool AllowCommands { get; set; } = true;
    public bool AllowShellScripts { get; set; } = true;
    public bool AllowDependencyInstall { get; set; } = true;
    public bool AllowGitCommits { get; set; } = true;
    public bool AllowGitWorktrees { get; set; } = false;
    // Owner preference: main-only by default; explicit local opt-in for exceptions.
    public bool AllowGitBranchChanges { get; set; } = false;
    /// <summary>deny | allow</summary>
    public string GitPushPolicy { get; set; } = "allow";
    public bool RedirectChildTempToPortable { get; set; }

    public List<string> AllowedExecutables { get; set; } =
    [
        "dotnet", "git", "msbuild", "vstest.console",
        "powershell", "pwsh", "cmd",
        "npm", "npx", "node", "nuget", "csc"
    ];

    public List<string> BlockedCommandPatterns { get; set; } =
    [
        "format ", "diskpart", "bcdedit", "cipher /w",
        "reg delete", "reg add hklm", "sc create", "sc delete",
        "schtasks /create", "netsh advfirewall", "New-NetFirewallRule",
        "Set-MpPreference", "Add-MpPreference", "DisableRealtimeMonitoring",
        "Stop-Computer", "Restart-Computer", "shutdown ",
        "Remove-Item -Recurse -Force C:\\", "rm -rf /"
    ];
}

public sealed class SecuritySettings
{
    public int RequestsPerMinute { get; set; } = 600;
    public int FailedAuthPerMinute { get; set; } = 20;
    public long MaxRequestBodyBytes { get; set; } = 4 * 1024 * 1024;
    public bool RequireHttpsForRemote { get; set; } = true;
    public List<string> AllowedOrigins { get; set; } = [];
}

public sealed class RetentionSettings
{
    public int MaxLogAgeDays { get; set; } = 14;
    public int MaxSessionCount { get; set; } = 100;
    public long MaxSingleLogBytes { get; set; } = 16 * 1024 * 1024;
    public int MaxToolOutputChars { get; set; } = 16_000;
    public int EditJournalMaxEntries { get; set; } = 250;
}

public sealed class ResourceSettings
{
    public int MaxConcurrentJobs { get; set; } = 4;
    public int MaxParallelReadSteps { get; set; } = 4;
    public int DefaultCommandTimeoutSeconds { get; set; } = 180;
    public int MaxCommandTimeoutSeconds { get; set; } = 1_800;
    public int ChildProcessMemoryLimitMb { get; set; } = 0; // 0 = no explicit per-job cap
    public int MemoryCacheMaxEntries { get; set; } = 64;
    public long MemoryCacheMaxBytes { get; set; } = 4 * 1024 * 1024;
    public int TuiEventBufferSize { get; set; } = 200;
}

public sealed class TuiSettings
{
    /// <summary>minimal | high_contrast | mono</summary>
    public string Theme { get; set; } = "minimal";
    public int RefreshIntervalMs { get; set; } = 500;
}

public sealed class IntegrationSettings
{
    public bool PublicInvitationsEnabled { get; set; } = true;
    public bool EnableRoslynSemantic { get; set; } = true;
    public bool EnableOpenApi { get; set; } = true;
    public bool EnableMcpSseStream { get; set; } = true;
    /// <summary>auto preserves legacy clients; text or structured sends one full result.</summary>
    public string McpResultMode { get; set; } = "auto";
    /// <summary>Opt in to advertising multi-agent tools in the MCP catalog.</summary>
    public bool AdvertiseAgentBoardTools { get; set; }
    /// <summary>standard preserves direct tool discovery; compact exposes routine tools plus on-demand discovery.</summary>
    public string McpToolProfile { get; set; } = "standard";
}

/// <summary>
/// Optional persistent per-repository policy loaded from &lt;workspace&gt;/.localidebridge.json.
/// Can only restrict or add approved project executables; never escapes workspace confinement.
/// </summary>
public sealed class RepoPolicy
{
    public List<string> ReadOnlyPaths { get; set; } = [];
    public List<string> DeniedPaths { get; set; } = [];
    public List<string> ApprovedProjectExecutables { get; set; } = [];
    public bool? AllowGitPush { get; set; }
    public bool? AllowFileDeletes { get; set; }
    public bool? AllowShellScripts { get; set; }
}

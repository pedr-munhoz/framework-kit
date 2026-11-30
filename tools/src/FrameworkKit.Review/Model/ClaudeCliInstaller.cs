using System.ComponentModel;

namespace FrameworkKit.Review.Model;

public interface IClaudeCliLocator
{
    /// <summary>Path of a Claude Code executable that reports exactly <paramref name="version"/>.</summary>
    Task<string> LocateAsync(string version, CancellationToken ct);
}

/// <summary>
/// Finds the pinned Claude Code version: the one on PATH when it matches, otherwise a copy installed with npm
/// into its own folder per version. The pin comes from the policy, which differs between a PR's base and head
/// during calibration, so the harness resolves it rather than the workflow.
/// </summary>
public sealed class ClaudeCliLocator(
    IProcessRunner runner,
    IReadOnlyDictionary<string, string> hostEnvironment,
    string installRoot,
    TextWriter? log = null) : IClaudeCliLocator
{
    public const string Package = "@anthropic-ai/claude-code";
    private static readonly TimeSpan VersionTimeout = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly Dictionary<string, string> _found = new(StringComparer.Ordinal);

    public async Task<string> LocateAsync(string version, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (_found.TryGetValue(version, out var known)) return known;

            if (FindOnPath("claude") is { } onPath && await ReportsAsync(onPath, version, ct))
                return _found[version] = onPath;

            var directory = Path.GetFullPath(Path.Combine(installRoot, version));
            var installed = Path.Combine(directory, "node_modules", ".bin", "claude");
            if (!File.Exists(installed) || !await ReportsAsync(installed, version, ct))
            {
                await InstallAsync(directory, version, ct);
                if (!await ReportsAsync(installed, version, ct))
                    throw new ModelUnavailableException($"installed {Package}@{version}, but it does not report that version");
            }
            return _found[version] = installed;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task InstallAsync(string directory, string version, CancellationToken ct)
    {
        var npm = FindOnPath("npm")
                  ?? throw new ModelUnavailableException($"claude {version} is not installed and npm is not on PATH");
        log?.WriteLine($"installing {Package}@{version}");
        ProcessResult result;
        try
        {
            Directory.CreateDirectory(directory);
            // Runs in the install folder, never in a checkout (npm reads .npmrc from where it runs), and
            // without any credential in its environment.
            result = await runner.RunAsync(new ProcessSpec(
                npm,
                ["install", "--prefix", directory, "--no-audit", "--no-fund", $"{Package}@{version}"],
                directory,
                ChildEnvironment.WithoutCredentials(hostEnvironment),
                null,
                InstallTimeout), ct);
        }
        catch (Exception e) when (e is TimeoutException or IOException or Win32Exception or UnauthorizedAccessException)
        {
            throw new ModelUnavailableException($"could not install {Package}@{version}: {e.Message}", e);
        }
        if (result.ExitCode != 0)
            throw new ModelUnavailableException(
                $"could not install {Package}@{version} (npm exit {result.ExitCode}): {ChildEnvironment.Short(result.StandardError)}");
    }

    private async Task<bool> ReportsAsync(string binary, string version, CancellationToken ct)
    {
        try
        {
            var result = await runner.RunAsync(new ProcessSpec(
                binary, ["--version"], Path.GetTempPath(),
                ChildEnvironment.WithoutCredentials(hostEnvironment), null, VersionTimeout), ct);
            // Output shape: "2.1.332 (Claude Code)".
            return result.ExitCode == 0
                   && result.StandardOutput.Trim().Split(' ', 2)[0] == version;
        }
        catch (Exception e) when (e is TimeoutException or IOException or Win32Exception)
        {
            return false;
        }
    }

    /// <summary>Absolute PATH entries only: a relative entry would let a checkout supply the executable.</summary>
    private string? FindOnPath(string name) =>
        hostEnvironment.GetValueOrDefault("PATH", "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(Path.IsPathFullyQualified)
            .Select(d => Path.Combine(d, name))
            .FirstOrDefault(File.Exists);
}

/// <summary>
/// Builds child environments from an allow-list. The harness holds the GitHub token and may hold an API key;
/// neither the CLI nor npm receives them. An API key in the CLI's environment would also move billing off the
/// subscription.
/// </summary>
internal static class ChildEnvironment
{
    public const string TokenVariable = "CLAUDE_CODE_OAUTH_TOKEN";

    private static readonly string[] Allowed =
    [
        "PATH", "HOME", "USER", "LOGNAME", "LANG", "LC_ALL", "TMPDIR",
        "HTTP_PROXY", "HTTPS_PROXY", "NO_PROXY", "http_proxy", "https_proxy", "no_proxy",
        "NODE_EXTRA_CA_CERTS", "SSL_CERT_FILE", "SSL_CERT_DIR",
    ];

    public static Dictionary<string, string> WithoutCredentials(IReadOnlyDictionary<string, string> host)
    {
        var child = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in Allowed)
            if (host.TryGetValue(name, out var value))
                child[name] = value;
        return child;
    }

    /// <summary>
    /// Adds the subscription login: the token in CI, or on a developer's machine the stored login that
    /// <c>HOME</c> or <c>CLAUDE_CONFIG_DIR</c> points to.
    /// </summary>
    public static Dictionary<string, string> ForReview(IReadOnlyDictionary<string, string> host)
    {
        var child = WithoutCredentials(host);
        foreach (var name in new[] { TokenVariable, "CLAUDE_CONFIG_DIR" })
            if (host.TryGetValue(name, out var value) && value.Length > 0)
                child[name] = value;
        return child;
    }

    public static string Short(string s)
    {
        s = s.Trim();
        return s.Length <= 300 ? s : s[..300] + "…";
    }
}

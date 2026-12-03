using Zerus.Core;

namespace Zerus.App.Models;

/// <summary>An agent whose skill folder can receive the Zerus skill (MacCLIAgent).</summary>
internal sealed record CliAgent(string Label, string Directory);

/// <summary>An installed copy compared with the bundled bytes (MacCLIStatus matches/installed).</summary>
internal enum CliInstallState
{
    Missing,
    Matches,
    Differs,
}

/// <summary>
/// The "CLI &amp; agents" settings (macOS MacCLIInstaller / MacCLISetup):
/// install the bundled <c>zerus.exe</c> for the current user, install the
/// Zerus skill for Codex, Claude and Hermes, and register the open vault in
/// the CLI's <c>%APPDATA%\zerus\vaults.json</c>.
/// </summary>
internal static class CliSetup
{
    public static readonly CliAgent[] Agents =
    [
        new("Codex / Agent Skills", Path.Combine(".agents", "skills", "zerus")),
        new("Claude", Path.Combine(".claude", "skills", "zerus")),
        new("Hermes", Path.Combine(".hermes", "skills", "note-taking", "zerus")),
    ];

    private static string Bundled(string name) => Path.Combine(AppContext.BaseDirectory, "Assets", "CLI", name);

    /// <summary>UI tests (<c>ZERUS_TEST_CLI_HOME</c>) install into a scratch
    /// folder and never change the user PATH.</summary>
    private static string? TestHome => App.Automation ? Environment.GetEnvironmentVariable("ZERUS_TEST_CLI_HOME") is { Length: > 0 } home ? home : Path.Combine(Path.GetTempPath(), "zerus-test-cli-home") : null;

    private static string Home => TestHome ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Where the CLI is installed for this user (on the user PATH).</summary>
    public static string InstallDirectory => TestHome is { } home ? Path.Combine(home, "bin")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Zerus", "bin");

    public static string ExecutablePath => Path.Combine(InstallDirectory, "zerus.exe");

    public static CliInstallState ExecutableState() => State(ExecutablePath, Bundled("zerus.exe"));

    public static CliInstallState SkillState(CliAgent agent) => State(SkillPath(agent), Bundled("SKILL.md"));

    private static CliInstallState State(string installed, string bundled)
    {
        if (!File.Exists(installed)) return CliInstallState.Missing;
        try
        {
            return File.ReadAllBytes(installed).AsSpan().SequenceEqual(File.ReadAllBytes(bundled)) ? CliInstallState.Matches : CliInstallState.Differs;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return CliInstallState.Differs;
        }
    }

    /// <summary>"Export skill…" (MacCLIInstaller .export): the bundled SKILL.md saved where the user chose.</summary>
    public static void ExportSkill(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".md", StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("Choose a Markdown (.md) file for the skill export.");
        }
        File.Copy(Bundled("SKILL.md"), path, overwrite: true);
    }

    /// <summary>The bundled CLI's version (MacCLIStatus.version), recorded at
    /// build time from its Cargo.toml; the executable is never run to find it.</summary>
    public static string? BundledVersion =>
        typeof(CliSetup).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "ZerusCliVersion")?.Value;

    /// <summary>The bundled skill's <c>metadata.version</c> (MacCLIStatus.skillVersion).</summary>
    public static string? SkillVersion()
    {
        try
        {
            foreach (var line in File.ReadLines(Bundled("SKILL.md")))
            {
                const string prefix = "  version: \"";
                if (line.StartsWith(prefix, StringComparison.Ordinal) && line.TrimEnd('\r').EndsWith('"'))
                {
                    var value = line.TrimEnd('\r')[prefix.Length..^1];
                    if (value.Length > 0 && value.All(char.IsAsciiDigit)) return value;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    public static bool ExecutableBundled => File.Exists(Bundled("zerus.exe"));

    public static string SkillPath(CliAgent agent) => Path.Combine(Home, agent.Directory, "SKILL.md");

    /// <summary>Installed, up to date (same bytes as bundled), or missing.</summary>
    public static string SkillStatus(CliAgent agent)
    {
        var path = SkillPath(agent);
        if (!File.Exists(path)) return "Not installed";
        try
        {
            return File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(Bundled("SKILL.md"))) ? "Installed" : "Installed (different version)";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return error.Message;
        }
    }

    public static void InstallSkill(CliAgent agent)
    {
        var path = SkillPath(agent);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(Bundled("SKILL.md"), path, overwrite: true);
    }

    public static string ExecutableStatus()
    {
        var installed = Path.Combine(InstallDirectory, "zerus.exe");
        if (!ExecutableBundled) return "This build doesn't include the Windows CLI.";
        if (!File.Exists(installed)) return "Not installed";
        var same = File.ReadAllBytes(installed).AsSpan().SequenceEqual(File.ReadAllBytes(Bundled("zerus.exe")));
        return (same ? "Installed" : "Installed (different version)") + (OnUserPath() ? string.Empty : " · not on PATH");
    }

    /// <summary>Copies zerus.exe to the per-user folder and adds it to the user PATH.</summary>
    public static void InstallExecutable()
    {
        Directory.CreateDirectory(InstallDirectory);
        File.Copy(Bundled("zerus.exe"), ExecutablePath, overwrite: true);
        if (TestHome is null && !OnUserPath())
        {
            var current = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? string.Empty;
            var updated = current.Length == 0 ? InstallDirectory : current.TrimEnd(';') + ";" + InstallDirectory;
            Environment.SetEnvironmentVariable("Path", updated, EnvironmentVariableTarget.User);
        }
    }

    private static bool OnUserPath() =>
        (Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Any(entry => string.Equals(Path.TrimEndingDirectorySeparator(entry), InstallDirectory, StringComparison.OrdinalIgnoreCase));

    /// <summary>The vault's CLI registration: (registered, is default, name).</summary>
    public static (bool Registered, bool Default, string? Name) VaultStatus(string root)
    {
        try
        {
            var registry = Registry.Load(RegistryPath);
            var manifest = Vault.ReadManifest(root);
            var full = Path.GetFullPath(root);
            var record = registry.Vaults.FirstOrDefault(vault => (manifest is not null && vault.Id == manifest.VaultId)
                || string.Equals(Path.GetFullPath(vault.Path.StartsWith(@"\\?\", StringComparison.Ordinal) ? vault.Path[4..] : vault.Path), full, StringComparison.OrdinalIgnoreCase));
            return record is null ? (false, false, null) : (true, registry.DefaultVaultId == record.Id, record.Name);
        }
        catch (Exception error) when (error is RegistryException or VaultException or IOException or UnauthorizedAccessException)
        {
            return (false, false, null);
        }
    }

    /// <summary>The CLI's vault list. UI tests never touch the real
    /// <c>%APPDATA%\zerus\vaults.json</c>: they use <c>ZERUS_TEST_VAULTS_FILE</c>,
    /// else <c>vaults.json</c> in the scratch CLI home.</summary>
    public static string RegistryPath => !App.Automation ? Registry.DefaultPath()
        : Environment.GetEnvironmentVariable("ZERUS_TEST_VAULTS_FILE") is { Length: > 0 } test ? test
        : Path.Combine(TestHome!, "vaults.json");

    /// <summary>A reviewed registration (MacCLIRegistrationReview): the plan
    /// shown in the confirmation, the vault identity it records and the exact
    /// vaults.json bytes it was planned from and will write.</summary>
    internal sealed record RegistrationReview(VaultRegistrationPlan Plan, string Root, CliManifestChange Manifest, VaultRegistryWrite Registry);

    /// <summary>Works out what registering the vault changes (MacWorkspace.prepareCLIRegistration); writes nothing.</summary>
    public static RegistrationReview PrepareRegistration(string root, string name, bool makeDefault)
    {
        var path = RegistryPath;
        var before = VaultRegistryFile.Read(path);
        var registry = Registry.Load(path);
        var manifest = CliMetadata.RegistrationManifest(root);
        var plan = VaultRegistration.Plan(registry, path, root, manifest.Creates ? null : manifest.Id, name, makeDefault);
        var write = VaultRegistryFile.Prepare(path, before, manifest.Id, plan.Name, plan.Root, makeDefault);
        return new RegistrationReview(plan, root, manifest, write);
    }

    /// <summary>Registers (or renames) the reviewed vault (MacWorkspace.commitCLIRegistration):
    /// checks vaults.json is unchanged, writes the Mac-format <c>.zerus/vault.json</c>
    /// identity in a journaled transaction (only when it was missing), then
    /// rewrites vaults.json as the Mac does.</summary>
    public static void CommitRegistration(RegistrationReview review)
    {
        var current = VaultRegistryFile.Read(review.Registry.Path);
        if ((current is null) != (review.Registry.Before is null) || !(current ?? []).AsSpan().SequenceEqual(review.Registry.Before ?? []))
        {
            throw new RegistryException("The CLI vaults.json registry changed after review. Refresh and register again; nothing was replaced.");
        }
        CliMetadata.ApplyRegistrationManifest(review.Root, review.Manifest);
        try
        {
            VaultRegistryFile.Apply(review.Registry);
        }
        catch (Exception error) when (error is RegistryException or IOException or UnauthorizedAccessException)
        {
            throw new RegistryException("The vault identity is ready, but CLI registration did not finish: " + error.Message + " Refresh and register again. Your notes were not changed.", error);
        }
    }
}

namespace Zerus.Core;

/// <summary>What registering a vault for the CLI will change
/// (MacCLIRegistryReview), shown before anything is written.</summary>
/// <param name="RegistryPath">The vaults.json file that will be written.</param>
/// <param name="Name">The trimmed, validated vault name.</param>
/// <param name="Root">The vault folder (full path) to record.</param>
/// <param name="VaultId">The vault's identity, or null when registering
/// creates <c>.zerus/vault.json</c> first.</param>
/// <param name="PreviousName">The name already registered for this identity.</param>
/// <param name="PreviousPath">The folder already registered for this identity.</param>
/// <param name="IsDefault">Whether the vault is the default afterwards.</param>
/// <param name="PreviousDefaultName">The other vault that stops being the
/// default, if any (null when the default is unset or unchanged).</param>
public sealed record VaultRegistrationPlan(
    string RegistryPath,
    string Name,
    string Root,
    Guid? VaultId,
    string? PreviousName,
    string? PreviousPath,
    bool IsDefault,
    string? PreviousDefaultName)
{
    /// <summary>The vault has no <c>.zerus/vault.json</c> identity yet.</summary>
    public bool CreatesManifest => VaultId is null;

    /// <summary>An existing registration is renamed.</summary>
    public bool Renames => PreviousName is not null && PreviousName != Name;

    /// <summary>The identity was registered at another folder.</summary>
    public bool Moves => PreviousPath is not null && !string.Equals(VaultRegistration.DisplayPath(PreviousPath), Root, StringComparison.OrdinalIgnoreCase);

    /// <summary>The confirmation text, worded like MacCLISetupView's
    /// "Register this vault?" message.</summary>
    public string Summary()
    {
        var text = "Name: " + Name + "\nFolder: " + Root + "\nRegistry: " + RegistryPath;
        if (Renames) text += "\nRenames registered vault: " + PreviousName + " → " + Name;
        if (IsDefault) text += "\nThis will be the default CLI vault.";
        if (PreviousDefaultName is not null) text += "\nReplaces " + PreviousDefaultName + " as the default CLI vault.";
        if (Moves) text += "\nUpdates an existing vault identity registered at: " + PreviousPath;
        if (CreatesManifest) text += "\nCreates .zerus/vault.json to keep this vault’s identity.";
        return text;
    }
}

/// <summary>Plans and applies CLI vault registrations (MacCLIVaultRegistry.prepare).</summary>
public static class VaultRegistration
{
    /// <summary>Validates the name and works out what registering
    /// <paramref name="root"/> changes in <paramref name="registry"/>. Pure:
    /// nothing is written.</summary>
    public static VaultRegistrationPlan Plan(VaultRegistry registry, string registryPath, string root, Guid? vaultId, string name, bool makeDefault)
    {
        name = name.Trim();
        if (name.Length == 0 || name.Length > 250 || name.Any(char.IsControl))
        {
            throw new RegistryException("Use a vault name of 1–250 characters without control characters.");
        }
        if (registry.Vaults.Any(vault => vault.Id != vaultId && AsciiKey(vault.Name) == AsciiKey(name)))
        {
            throw new RegistryException("Another registered vault already uses this name. Choose a different name.");
        }
        var existing = vaultId is { } id ? registry.Vaults.FirstOrDefault(vault => vault.Id == id) : null;
        var isDefault = makeDefault || registry.DefaultVaultId is null || (vaultId is not null && registry.DefaultVaultId == vaultId);
        var previousDefault = isDefault && registry.DefaultVaultId is { } current && current != vaultId
            ? registry.Vaults.FirstOrDefault(vault => vault.Id == current)?.Name ?? current.ToString("D")
            : null;
        return new VaultRegistrationPlan(registryPath, name, Path.GetFullPath(root), vaultId, existing?.Name, existing?.Path, isDefault, previousDefault);
    }

    /// <summary>Applies a reviewed plan for the vault identity
    /// <paramref name="vaultId"/> (the manifest's, created if the plan said so).</summary>
    public static void Apply(VaultRegistry registry, VaultRegistrationPlan plan, Guid vaultId)
    {
        registry.Vaults.RemoveAll(vault => vault.Id == vaultId);
        registry.Vaults.Add(new VaultRecord { Id = vaultId, Name = plan.Name, Path = plan.Root });
        if (plan.IsDefault) registry.DefaultVaultId = vaultId;
    }

    /// <summary>Drops the <c>\\?\</c> long-path prefix the Tauri app stores.</summary>
    public static string DisplayPath(string path) =>
        path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + path[8..]
        : path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..]
        : path;

    /// <summary>ASCII-only case folding, like the Mac's cliASCIIKey.</summary>
    private static string AsciiKey(string value) =>
        string.Create(value.Length, value, static (span, source) =>
        {
            for (var index = 0; index < source.Length; index++)
            {
                var character = source[index];
                span[index] = character is >= 'A' and <= 'Z' ? (char)(character + 32) : character;
            }
        });
}

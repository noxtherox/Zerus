using Zerus.Core;

namespace Zerus.Core.Tests;

public sealed class VaultRegistrationTests
{
    private static readonly Guid Work = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid Home = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private const string File = @"C:\Users\test\AppData\Roaming\zerus\vaults.json";

    private static VaultRegistry Registry(Guid? defaultId, params VaultRecord[] vaults) =>
        new() { Version = 1, DefaultVaultId = defaultId, Vaults = [.. vaults] };

    [Fact]
    public void First_registration_creates_identity_and_becomes_default()
    {
        var plan = VaultRegistration.Plan(Registry(null), File, @"C:\Vaults\Work", null, "  Work  ", makeDefault: false);
        Assert.Equal("Work", plan.Name);
        Assert.True(plan.IsDefault);
        Assert.True(plan.CreatesManifest);
        Assert.Null(plan.PreviousDefaultName);
        Assert.Equal("Name: Work\nFolder: C:\\Vaults\\Work\nRegistry: " + File + "\nThis will be the default CLI vault.\nCreates .zerus/vault.json to keep this vault’s identity.", plan.Summary());
    }

    [Fact]
    public void Rename_move_and_default_change_are_reported()
    {
        var registry = Registry(Home,
            new VaultRecord { Id = Home, Name = "Home", Path = @"C:\Vaults\Home" },
            new VaultRecord { Id = Work, Name = "Old work", Path = @"\\?\D:\Old\Work" });
        var plan = VaultRegistration.Plan(registry, File, @"C:\Vaults\Work", Work, "Work", makeDefault: true);
        Assert.True(plan.Renames);
        Assert.True(plan.Moves);
        Assert.Equal("Home", plan.PreviousDefaultName);
        Assert.Equal(
            "Name: Work\nFolder: C:\\Vaults\\Work\nRegistry: " + File
            + "\nRenames registered vault: Old work → Work\nThis will be the default CLI vault.\nReplaces Home as the default CLI vault."
            + "\nUpdates an existing vault identity registered at: \\\\?\\D:\\Old\\Work",
            plan.Summary());

        VaultRegistration.Apply(registry, plan, Work);
        Assert.Equal(Work, registry.DefaultVaultId);
        Assert.Equal(2, registry.Vaults.Count);
        Assert.Contains(registry.Vaults, vault => vault.Id == Work && vault.Name == "Work" && vault.Path == @"C:\Vaults\Work");
    }

    [Fact]
    public void Unchanged_registration_keeps_other_default()
    {
        var registry = Registry(Home,
            new VaultRecord { Id = Home, Name = "Home", Path = @"C:\Vaults\Home" },
            new VaultRecord { Id = Work, Name = "Work", Path = @"\\?\C:\Vaults\Work" });
        var plan = VaultRegistration.Plan(registry, File, @"C:\Vaults\Work", Work, "Work", makeDefault: false);
        Assert.False(plan.Renames);
        Assert.False(plan.Moves);
        Assert.False(plan.IsDefault);
        Assert.Null(plan.PreviousDefaultName);
        Assert.Equal("Name: Work\nFolder: C:\\Vaults\\Work\nRegistry: " + File, plan.Summary());
        VaultRegistration.Apply(registry, plan, Work);
        Assert.Equal(Home, registry.DefaultVaultId);
    }

    [Fact]
    public void Already_default_vault_stays_default_without_replacing()
    {
        var registry = Registry(Work, new VaultRecord { Id = Work, Name = "Work", Path = @"C:\Vaults\Work" });
        var plan = VaultRegistration.Plan(registry, File, @"C:\Vaults\Work", Work, "Work", makeDefault: false);
        Assert.True(plan.IsDefault);
        Assert.Null(plan.PreviousDefaultName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Bad\tname")]
    public void Invalid_names_are_rejected(string name) =>
        Assert.Throws<RegistryException>(() => VaultRegistration.Plan(Registry(null), File, @"C:\Vaults\Work", null, name, false));

    [Fact]
    public void Name_used_by_another_vault_is_rejected_ascii_case_insensitively()
    {
        var registry = Registry(Home, new VaultRecord { Id = Home, Name = "Home", Path = @"C:\Vaults\Home" });
        var error = Assert.Throws<RegistryException>(() => VaultRegistration.Plan(registry, File, @"C:\Vaults\Work", Work, "HOME", false));
        Assert.Equal("Another registered vault already uses this name. Choose a different name.", error.Message);
        // Its own name is fine.
        VaultRegistration.Plan(registry, File, @"C:\Vaults\Home", Home, "home", false);
    }
}

using Zerus.App.Models;

namespace Zerus.App;

/// <summary>Inspector visibility per vault on this PC (MacNavigationState.inspector,
/// restored in MacWorkspace.openVault), kept in the vault's sidebar state in
/// the device folder (<c>ZERUS_DEVICE_DIR</c> under automation).</summary>
public sealed partial class MainWindow
{
    private string? _inspectorVault;

    /// <summary>When the window shows a different vault, shows or hides the
    /// inspector as last chosen for it (the global choice for a vault that
    /// never chose).</summary>
    private void RestoreVaultInspector(string root)
    {
        if (!_inspectorToggleHooked)
        {
            // The Toggle pattern (screen readers, UI Automation) changes
            // IsChecked without a Click: follow the button's state instead of
            // Click (which would apply a click twice).
            _inspectorToggleHooked = true;
            InspectorButton.Click -= InspectorButton_Click;
            InspectorButton.Checked += (_, _) => FollowInspectorButton();
            InspectorButton.Unchecked += (_, _) => FollowInspectorButton();
        }
        if (string.Equals(_inspectorVault, root, StringComparison.OrdinalIgnoreCase) || _sidebarState is not { } state) return;
        _inspectorVault = root;
        var open = state.Inspector ?? AppSettings.Current.InspectorOpen;
        if (open != (InspectorPane.Visibility == Microsoft.UI.Xaml.Visibility.Visible)) ShowInspector(open);
    }

    private bool _inspectorToggleHooked;

    private void FollowInspectorButton()
    {
        var open = InspectorButton.IsChecked == true;
        if (open != (InspectorPane.Visibility == Microsoft.UI.Xaml.Visibility.Visible)) ShowInspector(open, save: true);
    }

    private void SaveVaultInspector(bool open)
    {
        if (_library is not { } library || _sidebarState is not { } state) return;
        state.Inspector = open;
        state.SaveQuietly(library.Root);
    }
}

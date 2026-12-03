using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Zerus.App.Collections;

/// <summary>
/// Keyboard selection in the layouts (<c>MacCollectionKeyboard</c>): a click
/// in the layout gives it keyboard focus (without taking it from a control
/// that already has it), Ctrl+A selects every note of the view and Esc
/// clears the selection and leaves selection mode.
/// </summary>
internal sealed partial class CollectionView
{
    private void SetUpKeyboard()
    {
        _body.IsTabStop = true;
        _body.UseSystemFocusVisuals = false;
        _body.AddHandler(PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (XamlRoot is null || Within(FocusManager.GetFocusedElement(XamlRoot) as DependencyObject)) return;
            _body.Focus(FocusState.Pointer);
        }), handledEventsToo: true);
        _body.KeyDown += (_, e) =>
        {
            if (e.OriginalSource is TextBox or RichEditBox or PasswordBox) return;
            var selectAll = e.Key == VirtualKey.A && Pressed(VirtualKey.Control) && !Pressed(VirtualKey.Shift) && !Pressed(VirtualKey.Menu);
            if (selectAll || e.Key == VirtualKey.Escape) e.Handled = Command(e.Key);
        };
    }

    /// <summary>Ctrl+A (<see cref="VirtualKey.A"/>) or Esc; true when handled.
    /// UI tests call it directly instead of synthesizing keys.</summary>
    internal bool Command(VirtualKey key)
    {
        if (_data is not { } data) return false;
        if (key == VirtualKey.A)
        {
            data.SelectAll(true);
            return true;
        }
        if (key == VirtualKey.Escape && (data.Selecting() || data.Selected().Count > 0))
        {
            data.ClearSelection();
            return true;
        }
        return false;
    }

    private bool Within(DependencyObject? element)
    {
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, _body)) return true;
        }
        return false;
    }

    private static bool Pressed(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
}

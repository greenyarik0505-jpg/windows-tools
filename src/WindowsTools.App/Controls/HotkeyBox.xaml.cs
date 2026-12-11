using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;
using WindowsTools.Core.Hotkeys;

namespace WindowsTools.App.Controls;

/// <summary>
/// Settings control for capturing and displaying a <see cref="HotkeyGesture"/>.
/// </summary>
public sealed partial class HotkeyBox : UserControl
{
    /// <summary>
    /// Identifies the <see cref="Gesture"/> dependency property.
    /// </summary>
    public static readonly DependencyProperty GestureProperty = DependencyProperty.Register(
        nameof(Gesture),
        typeof(HotkeyGesture),
        typeof(HotkeyBox),
        new PropertyMetadata(HotkeyGesture.Empty, OnGestureChanged));

    /// <summary>
    /// Occurs when the user changes or clears the hotkey gesture.
    /// </summary>
    public event EventHandler<HotkeyGesture>? GestureChanged;

    /// <summary>
    /// Initializes a new instance of <see cref="HotkeyBox"/>.
    /// </summary>
    public HotkeyBox()
    {
        InitializeComponent();
        ApplyLocalizedStrings();
        UpdateDisplay();
    }

    /// <summary>
    /// Updates the placeholder and button text for the current UI language.
    /// </summary>
    public void ApplyLocalizedStrings()
    {
        ShortcutTextBox.PlaceholderText = AppStrings.Get("HotkeyBox_Placeholder", "Press shortcut...");
        ClearButton.Content = AppStrings.Get("HotkeyBox_Clear", "Clear");
    }

    /// <summary>
    /// Gets or sets the current hotkey gesture.
    /// </summary>
    public HotkeyGesture Gesture
    {
        get => (HotkeyGesture)GetValue(GestureProperty);
        set => SetValue(GestureProperty, value);
    }

    private static void OnGestureChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is HotkeyBox box)
        {
            box.UpdateDisplay();
        }
    }

    private void UpdateDisplay()
    {
        var current = Gesture;
        ShortcutTextBox.Text = current is null || current.IsEmpty ? string.Empty : current.ToString();
        ClearButton.IsEnabled = current is not null && !current.IsEmpty;
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        e.Handled = true;

        var key = e.Key;
        if (IsModifierKey(key))
        {
            return;
        }

        if (key == VirtualKey.Escape && GetCurrentModifiers() == HotkeyModifiers.None)
        {
            return;
        }

        var modifiers = GetCurrentModifiers();
        var next = new HotkeyGesture(modifiers, (int)key);
        Gesture = next;
        GestureChanged?.Invoke(this, next);
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        Gesture = HotkeyGesture.Empty;
        GestureChanged?.Invoke(this, HotkeyGesture.Empty);
    }

    private static bool IsModifierKey(VirtualKey key) => key is
        VirtualKey.Control or
        VirtualKey.LeftControl or
        VirtualKey.RightControl or
        VirtualKey.Menu or
        VirtualKey.LeftMenu or
        VirtualKey.RightMenu or
        VirtualKey.Shift or
        VirtualKey.LeftShift or
        VirtualKey.RightShift or
        VirtualKey.LeftWindows or
        VirtualKey.RightWindows;

    private static HotkeyModifiers GetCurrentModifiers()
    {
        var modifiers = HotkeyModifiers.None;
        if (IsKeyDown(VirtualKey.Control))
        {
            modifiers |= HotkeyModifiers.Control;
        }

        if (IsKeyDown(VirtualKey.Menu))
        {
            modifiers |= HotkeyModifiers.Alt;
        }

        if (IsKeyDown(VirtualKey.Shift))
        {
            modifiers |= HotkeyModifiers.Shift;
        }

        if (IsKeyDown(VirtualKey.LeftWindows) || IsKeyDown(VirtualKey.RightWindows))
        {
            modifiers |= HotkeyModifiers.Win;
        }

        return modifiers;
    }

    private static bool IsKeyDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
}

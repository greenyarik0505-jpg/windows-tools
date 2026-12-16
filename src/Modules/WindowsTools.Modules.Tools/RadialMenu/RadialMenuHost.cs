using WindowsTools.Core.Localization;
using WindowsTools.Interop;

namespace WindowsTools.Modules.Tools.RadialMenu;

/// <summary>
/// Presents the radial menu overlay at the current cursor position.
/// </summary>
public sealed class RadialMenuHost
{
    private RadialMenuOverlayWindow? _overlay;

    /// <summary>
    /// Shows the radial menu for <paramref name="controller"/> near the cursor.
    /// </summary>
    public void Show(RadialMenuController controller, ILocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(localization);

        _overlay?.Close();
        _overlay = new RadialMenuOverlayWindow(controller, localization);
        var (x, y) = WindowPlacementInterop.GetCursorPosition();
        const int size = 220;
        _overlay.AppWindow.Move(new Windows.Graphics.PointInt32(x - size / 2, y - size / 2));
        _overlay.Activate();
    }

    /// <summary>
    /// Closes any open radial menu window.
    /// </summary>
    public void Close()
    {
        _overlay?.Close();
        _overlay = null;
    }
}

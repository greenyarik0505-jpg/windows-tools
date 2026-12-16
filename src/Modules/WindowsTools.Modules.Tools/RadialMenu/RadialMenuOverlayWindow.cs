using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using WindowsTools.Core.Localization;

namespace WindowsTools.Modules.Tools.RadialMenu;

/// <summary>
/// Lightweight radial selector opened via hotkey.
/// </summary>
internal sealed class RadialMenuOverlayWindow : Window
{
    private const double _menuSize = 220;
    private const double _center = _menuSize / 2;
    private const double _ringRadius = 72;

    private readonly RadialMenuController _controller;
    private readonly Ellipse _highlight;
    private readonly TextBlock _centerLabel;
    private int _hoverIndex = -1;

    public RadialMenuOverlayWindow(RadialMenuController controller, ILocalizationService localization)
    {
        _controller = controller;

        var root = new Border
        {
            Width = _menuSize,
            Height = _menuSize,
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(220, 32, 32, 32)),
            CornerRadius = new CornerRadius(_menuSize / 2)
        };

        _highlight = new Ellipse
        {
            Width = 56,
            Height = 56,
            Fill = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(128, 255, 255, 255)),
            Visibility = Visibility.Collapsed
        };

        _centerLabel = new TextBlock
        {
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            FontSize = 12,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.WrapWholeWords,
            MaxWidth = 80,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Text = localization.GetString(ToolsModule.ModuleId, "RadialMenu_PickHint")
        };

        var canvas = new Canvas { Width = _menuSize, Height = _menuSize };
        var count = _controller.Actions.Count;
        for (var i = 0; i < count; i++)
        {
            var action = _controller.Actions[i];
            var angle = (i * (2.0 * Math.PI) / count) - (Math.PI / 2.0);
            var x = _center + (_ringRadius * Math.Cos(angle)) - 40;
            var y = _center + (_ringRadius * Math.Sin(angle)) - 16;

            var label = new TextBlock
            {
                Text = action.Title,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                FontSize = 11,
                TextWrapping = TextWrapping.WrapWholeWords,
                MaxWidth = 80,
                TextAlignment = TextAlignment.Center
            };
            Canvas.SetLeft(label, x);
            Canvas.SetTop(label, y);
            canvas.Children.Add(label);
        }

        var inner = new Grid();
        inner.Children.Add(canvas);
        inner.Children.Add(_highlight);
        inner.Children.Add(_centerLabel);
        root.Child = inner;

        root.PointerMoved += OnPointerMoved;
        root.PointerReleased += OnPointerReleased;
        root.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Escape)
            {
                Close();
            }
        };

        Content = root;
        Title = localization.GetString(ToolsModule.ModuleId, "RadialMenu_Title");
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint((UIElement)sender).Position;
        var dx = pt.X - _center;
        var dy = pt.Y - _center;
        _hoverIndex = RadialMenuController.GetSectorIndex(dx, dy, _controller.Actions.Count);
        if (_hoverIndex < 0)
        {
            _highlight.Visibility = Visibility.Collapsed;
            _centerLabel.Text = string.Empty;
            return;
        }

        var count = _controller.Actions.Count;
        var angle = (_hoverIndex * (2.0 * Math.PI) / count) - (Math.PI / 2.0);
        Canvas.SetLeft(_highlight, _center + (_ringRadius * Math.Cos(angle)) - 28);
        Canvas.SetTop(_highlight, _center + (_ringRadius * Math.Sin(angle)) - 28);
        _highlight.Visibility = Visibility.Visible;
        _centerLabel.Text = _controller.Actions[_hoverIndex].Title;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint((UIElement)sender).Position;
        var dx = pt.X - _center;
        var dy = pt.Y - _center;
        if (_controller.ExecuteAtOffset(dx, dy))
        {
            Close();
        }
    }
}

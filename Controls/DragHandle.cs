using AgentsWinBar.Helpers;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace AgentsWinBar.Controls;

/// <summary>
/// The part of a dashboard card or tile that picks it up. A press only becomes a drag after the pointer has moved a little, so
/// clicking and small slips do nothing. Pointer events rather than system drag and drop: the page draws the drag itself and
/// nothing can be dropped outside the window.
/// </summary>
public sealed partial class DragHandle : Grid
{
    private const double Threshold = 6;
    private Point _pressed;
    private bool _isPressed;
    private bool _isDragging;

    /// <summary>The key of the card this handle belongs to.</summary>
    public string CardId { get; set; } = string.Empty;

    /// <summary>The drag began or the pointer moved; read the position relative to whatever the page draws on.</summary>
    public event TypedEventHandler<DragHandle, PointerRoutedEventArgs>? Dragged;
    /// <summary>The drag ended: true when the button was released, false when it was taken away (window switch).</summary>
    public event TypedEventHandler<DragHandle, bool>? DragEnded;

    public DragHandle()
    {
        // Without a background the empty parts would not take the pointer
        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeAll);
        // Touch and pen: left to the system, a finger moving here scrolls the page and takes the pointer away
        ManipulationMode = ManipulationModes.None;
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += OnReleased;
        PointerCaptureLost += OnLost;
        PointerCanceled += OnLost;
    }

    /// <summary>Drops the drag without an event (the page already ended it).</summary>
    public void Abandon()
    {
        _isPressed = _isDragging = false;
        try { ReleasePointerCaptures(); }
        catch (Exception ex) { App.LogHandled("Releasing the drag pointer failed", ex); }
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        try
        {
            var point = e.GetCurrentPoint(this);
            if (!point.Properties.IsLeftButtonPressed || !CapturePointer(e.Pointer)) return;
            _pressed = point.Position;
            _isPressed = true;
        }
        catch (Exception ex) { App.LogHandled("Dashboard drag start failed", ex); }
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isPressed) return;
        try
        {
            var position = e.GetCurrentPoint(this).Position;
            if (!_isDragging && Math.Abs(position.X - _pressed.X) < Threshold && Math.Abs(position.Y - _pressed.Y) < Threshold) return;
            _isDragging = true;
            e.Handled = true;
            Dragged?.Invoke(this, e);
        }
        catch (Exception ex) { App.LogHandled("Dashboard drag failed", ex); }
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e) => End(committed: true);
    private void OnLost(object sender, PointerRoutedEventArgs e) => End(committed: false);

    private void End(bool committed)
    {
        var dragging = _isDragging;
        // Cleared first: releasing the capture raises PointerCaptureLost, which must not end the drag a second time
        _isPressed = _isDragging = false;
        try
        {
            ReleasePointerCaptures();
            if (dragging) DragEnded?.Invoke(this, committed);
        }
        catch (Exception ex) { App.LogHandled("Dashboard drag end failed", ex); }
    }
}

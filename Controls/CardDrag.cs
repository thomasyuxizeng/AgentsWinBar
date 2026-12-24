using AgentsWinBar.Helpers;
using AgentsWinBar.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace AgentsWinBar.Controls;

/// <summary>
/// A column a card can be dropped into: its element, where a first card would start inside it, its cards top to bottom, and whether it
/// <paramref name="Ends"/> at its bottom edge because another column can be underneath.
/// </summary>
internal sealed record DragSurface(FrameworkElement Area, double FirstCardTop, IReadOnlyList<(string Id, FrameworkElement Card)> Cards, bool Ends = false);

/// <summary>
/// Draws a card being dragged: a small label follows the pointer, a line shows where the card would land and the card itself dims. It
/// works the same on the cards and on the arranging tiles; <see cref="CardDropMath"/> decides the place and the page moves the card.
/// </summary>
internal sealed class CardDrag
{
    private const double Gap = 16;
    private const double ScrollEdge = 48;
    private readonly Canvas _overlay;
    private readonly FrameworkElement _line;
    private readonly FrameworkElement _label;
    private readonly PathIcon _labelIcon;
    private readonly TextBlock _labelText;
    private readonly ScrollViewer _scroll;
    private readonly Func<IReadOnlyList<DragSurface>> _surfaces;
    private readonly Func<string, string> _name;
    private string? _id;
    private FrameworkElement? _card;
    private double _cardOpacity;
    private DropSpot? _spot;
    private DragHandle? _handle;

    public CardDrag(Canvas overlay, FrameworkElement line, FrameworkElement label, PathIcon labelIcon, TextBlock labelText, ScrollViewer scroll,
        Func<IReadOnlyList<DragSurface>> surfaces, Func<string, string> name)
    {
        (_overlay, _line, _label, _labelIcon, _labelText, _scroll, _surfaces, _name) = (overlay, line, label, labelIcon, labelText, scroll, surfaces, name);
    }

    /// <summary>A drag is on screen: nothing may re-arrange the cards under it.</summary>
    public bool IsActive => _id != null;

    /// <summary>The drag ended. With a spot the card was dropped there; null when it was cancelled or let go where it already was.</summary>
    public event Action<string, DropSpot?>? Ended;

    public void Attach(DragHandle handle)
    {
        handle.Dragged += OnDragged;
        handle.DragEnded += OnDragEnded;
    }

    public void Detach(DragHandle handle)
    {
        handle.Dragged -= OnDragged;
        handle.DragEnded -= OnDragEnded;
        if (ReferenceEquals(handle, _handle)) Cancel();
    }

    /// <summary>Escape, or the dashboard closing: everything goes back. True when there was a drag to cancel.</summary>
    public bool Cancel()
    {
        if (_id == null) return false;
        var handle = _handle;
        Finish(committed: false);
        handle?.Abandon();
        return true;
    }

    private void OnDragged(DragHandle handle, PointerRoutedEventArgs e)
    {
        _handle = handle;
        MoveTo(handle.CardId, e.GetCurrentPoint(_overlay).Position);
    }

    private void OnDragEnded(DragHandle handle, bool committed) => Finish(committed);

    /// <summary>Starts the drag of <paramref name="id"/> or moves it: <paramref name="point"/> is in the overlay's coordinates.</summary>
    internal void MoveTo(string id, Point point)
    {
        var surfaces = _surfaces();
        if (_id == null)
        {
            _id = id;
            _card = surfaces.SelectMany(s => s.Cards).FirstOrDefault(c => c.Id == id).Card;
            if (_card != null)
            {
                _cardOpacity = _card.Opacity;
                _card.Opacity = _cardOpacity * 0.45;
            }
            _labelIcon.Data = DashboardFormat.Icon(id);
            _labelText.Text = _name(id);
            _overlay.Visibility = Visibility.Visible;
        }

        var columns = surfaces.Select(ToColumn).ToList();
        _spot = CardDropMath.Find(columns, point.X, point.Y, id, Gap);
        if (_spot is { } spot)
        {
            var column = columns[spot.Column];
            _line.Width = Math.Max(0, column.Right - column.Left);
            Canvas.SetLeft(_line, column.Left);
            // The place can be scrolled out of view (below a short column): the line then waits at that edge
            Canvas.SetTop(_line, Math.Clamp(spot.LineY - _line.Height / 2, 0, Math.Max(0, _overlay.ActualHeight - _line.Height)));
        }
        DashboardFormat.SetVisible(_line, _spot != null);
        Canvas.SetLeft(_label, Math.Clamp(point.X + 14, 0, Math.Max(0, _overlay.ActualWidth - _label.ActualWidth)));
        Canvas.SetTop(_label, Math.Clamp(point.Y + 10, 0, Math.Max(0, _overlay.ActualHeight - _label.ActualHeight)));

        // Near the top or bottom edge the page scrolls along with the pointer
        var push = point.Y < ScrollEdge ? point.Y - ScrollEdge : point.Y > _overlay.ActualHeight - ScrollEdge ? point.Y - (_overlay.ActualHeight - ScrollEdge) : 0;
        if (push != 0) _scroll.ChangeView(null, _scroll.VerticalOffset + Math.Clamp(push, -ScrollEdge, ScrollEdge), null, true);
    }

    internal void Finish(bool committed)
    {
        if (_id is not { } id) return;
        var spot = committed ? _spot : null;
        if (_card != null) _card.Opacity = _cardOpacity;
        _id = null;
        _card = null;
        _spot = null;
        _handle = null;
        _overlay.Visibility = Visibility.Collapsed;
        _line.Visibility = Visibility.Collapsed;
        Ended?.Invoke(id, spot);
    }

    private DropColumn ToColumn(DragSurface surface)
    {
        var area = Bounds(surface.Area);
        return new DropColumn(area.Left, area.Right, area.Top + surface.FirstCardTop, surface.Cards.Select(c =>
        {
            var card = Bounds(c.Card);
            return new DropCard(c.Id, card.Top, card.Bottom);
        }).ToList(), surface.Ends ? area.Bottom : double.PositiveInfinity);
    }

    private Rect Bounds(FrameworkElement element) =>
        element.TransformToVisual(_overlay).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
}

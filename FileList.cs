using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ResDock;

// Files and desktop portals share the same selection and drag gestures.
internal sealed class FileList : ListBox
{
    sealed record Press(FileView.Row Row, Point Screen, bool Deferred, bool Plain);
    Press? pressed;
    bool dragQueued;
    SelectionBox? box;
    Point start;
    FileView.Row[] prior = [];
    internal event Action<FileView.Row>? OpenItem;
    internal event Action<string[]>? DragFiles;
    internal string[] SelectedPaths => SelectedItems.Cast<FileView.Row>().Select(r => r.File.FullPath).ToArray();

    public FileList()
    {
        SelectionMode = SelectionMode.Extended;
        // Apply the hand only to rows, leaving the scrollbar and background alone.
        AddHandler(Mouse.QueryCursorEvent, new QueryCursorEventHandler((_, e) =>
        {
            if (e.OriginalSource is DependencyObject source &&
                ContainerFromElement(this, source) is ListBoxItem { DataContext: FileView.Row { Deleted: null } })
            {
                e.Cursor = Cursors.Hand;
                e.Handled = true;
            }
        }));
        Unloaded += (_, _) => CancelGesture();
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        if (e.Handled || e.ClickCount != 1 || e.OriginalSource is not DependencyObject source) return;
        if (ContainerFromElement(this, source) is ListBoxItem { DataContext: FileView.Row row } item)
        {
            // Let WPF handle Ctrl, Shift and ordinary selection. Preserve a group until
            // release so that pressing any member can start a drag of the whole group.
            bool plain = Keyboard.Modifiers == ModifierKeys.None;
            bool defer = plain && item.IsSelected && SelectedItems.Count > 1 && CaptureMouse();
            pressed = new(row, Desktop.Pointer(), defer, plain);
            e.Handled = defer;
            return;
        }
        for (var node = source; node is Visual && node != this; node = VisualTreeHelper.GetParent(node))
            if (node is ScrollBar) return;
        if (!CaptureMouse()) return;
        e.Handled = true;
        Focus();
        start = e.GetPosition(this);
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) UnselectAll();
        prior = SelectedItems.Cast<FileView.Row>().ToArray();
        box = new SelectionBox(this);
        AdornerLayer.GetAdornerLayer(this)?.Add(box);
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (pressed == null && box == null) return;
        if (e.LeftButton != MouseButtonState.Pressed || !Shell.LeftDown) { CancelGesture(); return; }
        if (box != null)
        {
            e.Handled = true;
            var rect = Rect.Intersect(new Rect(start, e.GetPosition(this)), new Rect(RenderSize));
            if (box.Bounds.IsEmpty && BelowThreshold(e.GetPosition(this) - start)) return;
            box.Bounds = rect;
            box.InvalidateVisual();
            SelectBox(rect, prior);
            return;
        }
        // Layout changes generate synthetic moves. Measure physical pointer travel
        // and leave the input callback before entering the native OLE drag loop.
        if (pressed is not { } gesture || dragQueued ||
            BelowThreshold(PointFromScreen(Desktop.Pointer()) - PointFromScreen(gesture.Screen))) return;
        e.Handled = true;
        dragQueued = true;
        Dispatcher.InvokeAsync(() =>
        {
            dragQueued = false;
            if (!ReferenceEquals(pressed, gesture)) return;
            CancelGesture();
            if (IsLoaded && Shell.LeftDown && SelectedItems.Contains(gesture.Row)) DragFiles?.Invoke(SelectedPaths);
        }, DispatcherPriority.Input);
    }

    static bool BelowThreshold(Vector delta) => Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
        Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance;

    internal void SelectBox(Rect rect, FileView.Row[] keep)
    {
        // Only walk realized containers, including in a virtualized, scrolled list.
        var selected = new HashSet<FileView.Row>(keep);
        if (ItemsHostPanel(this) is { } panel)
            foreach (ListBoxItem item in panel.Children)
                if (item.IsVisible && item.DataContext is FileView.Row row &&
                    rect.IntersectsWith(new Rect(item.TranslatePoint(default, this), item.RenderSize)))
                    selected.Add(row);
        if (selected.Count != SelectedItems.Count || !selected.SetEquals(SelectedItems.Cast<FileView.Row>()))
            SetSelectedItems(selected);
    }

    static Panel? ItemsHostPanel(DependencyObject parent)
    {
        if (parent is Panel { IsItemsHost: true } panel) return panel;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (ItemsHostPanel(VisualTreeHelper.GetChild(parent, i)) is { } found) return found;
        return null;
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        // Only open a plain click released on the same row. A captured list
        // can receive the release even if the pointer has left that row.
        if (!e.Handled && !dragQueued && pressed is { Plain: true, Deferred: false } press &&
            Keyboard.Modifiers == ModifierKeys.None && press.Row.Deleted == null &&
            BelowThreshold(PointFromScreen(Desktop.Pointer()) - PointFromScreen(press.Screen)))
        {
            var source = e.OriginalSource == this ? InputHitTest(e.GetPosition(this)) : e.OriginalSource;
            if (source is DependencyObject hit && ContainerFromElement(this, hit) is ListBoxItem item &&
                ReferenceEquals(item.DataContext, press.Row))
            {
                // Let ListBox finish selection and release its capture before navigating.
                Dispatcher.InvokeAsync(() =>
                {
                    if (IsLoaded && ReferenceEquals(item.DataContext, press.Row) && ItemContainerGenerator.IndexFromContainer(item) >= 0)
                        OpenItem?.Invoke(press.Row);
                }, DispatcherPriority.Input);
            }
        }
        if (pressed is { Deferred: true } click && !dragQueued)
        {
            SetSelectedItems(new[] { click.Row });
            (ItemContainerGenerator.ContainerFromItem(click.Row) as ListBoxItem)?.Focus();
        }
        if (box != null || pressed is { Deferred: true }) { e.Handled = true; CancelGesture(); }
        else pressed = null;
    }

    void CancelGesture()
    {
        if (box != null)
        {
            AdornerLayer.GetAdornerLayer(this)?.Remove(box);
            box = null;
            prior = [];
        }
        pressed = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (e.OriginalSource == this) CancelGesture();
    }

    protected override void OnItemsChanged(NotifyCollectionChangedEventArgs e)
    {
        CancelGesture();
        base.OnItemsChanged(e);
    }

    sealed class SelectionBox : Adorner
    {
        internal Rect Bounds = Rect.Empty;
        internal SelectionBox(FileList list) : base(list) => IsHitTestVisible = false;
        protected override void OnRender(DrawingContext dc)
        {
            if (Bounds.IsEmpty) return;
            var accent = ((FileList)AdornedElement).TryFindResource("DockAccent") as Brush ?? Brushes.LightSkyBlue;
            dc.PushOpacity(.18);
            dc.DrawRectangle(accent, null, Bounds);
            dc.Pop();
            dc.DrawRectangle(null, new Pen(accent, 1), Bounds);
        }
    }
}

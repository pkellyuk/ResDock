using System.Windows;
using System.Windows.Input;

namespace ResDock;

internal partial class GroupPopup : Window
{
    LeftClickObserver? clicks;
    internal Action? DragCancel { get; set; }
    string saved;
    readonly Func<string, bool> rename;

    internal GroupPopup(string name, int count, Func<string, bool> rename)
    {
        InitializeComponent();
        this.rename = rename;
        saved = name;
        Heading.Text = Caption;
        Icons.Columns = Math.Min(4, count);
        Width = Icons.Columns * 92 + 22 + (count > 20 ? SystemParameters.VerticalScrollBarWidth : 0);
        SizeToContent = SizeToContent.Height;
        SourceInitialized += (_, _) => clicks = new LeftClickObserver(OnLeftDown);
        Closed += (_, _) => clicks?.Dispose();
        Loaded += (_, _) => { if (ShowActivated) Icons.Focus(); };
        Heading.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (Heading.IsKeyboardFocused) return;
            e.Handled = true;
            Heading.Focus();
        };
        Heading.GotKeyboardFocus += (_, _) => { Heading.Text = saved; Heading.SelectAll(); };
        Heading.LostKeyboardFocus += (_, _) => Commit();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                if (DragCancel != null) DragCancel();
                else if (!Heading.IsKeyboardFocused) Close();
                else { Heading.Text = saved; Icons.Focus(); }
            }
            else if (e.Key == Key.Enter && Heading.IsKeyboardFocused)
            {
                e.Handled = true;
                Icons.Focus();
            }
        };
        Deactivated += (_, _) => { if (IsVisible) Close(); };
        Closing += (_, _) => Commit();
    }

    internal void OnLeftDown(int x, int y)
    {
        // Explorer can retain focus when the desktop is clicked.
        if (!IsVisible || Desktop.WindowBounds(new System.Windows.Interop.WindowInteropHelper(this).Handle) is not { } r)
            return;
        if (x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom) return;
        Dispatcher.InvokeAsync(() => { if (IsVisible) Close(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    string Caption => saved.Length == 0 ? "Unnamed group" : saved;

    void Commit()
    {
        var value = Heading.Text.Trim();
        if (value == Caption) return;
        if (value != saved && rename(value)) saved = value;
        Heading.Text = Caption;
    }
}

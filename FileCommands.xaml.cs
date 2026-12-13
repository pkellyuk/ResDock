using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ResDock;

internal sealed record FileCommand(string Label, string Category, Action Run)
{
    public override string ToString() => $"{Label} · {Category}";
}

internal partial class FileWindow
{
    internal FileCommands Palette()
    {
        var pane = Active;
        var selected = pane.Items.SelectedItems.Cast<FileView.Row>().ToArray();
        var location = LocationRef.From(pane);
        var other = SplitVisible ? LocationRef.From(OtherPane()) : null;
        var commands = new List<FileCommand>();
        void Add(string title, string kind, Action run) => commands.Add(new(title, kind, () =>
        {
            if (Active != pane || !location.Same(LocationRef.From(pane)) ||
                !selected.SequenceEqual(pane.Items.SelectedItems.Cast<FileView.Row>()) ||
                (other != null && (!SplitVisible || !other.Same(LocationRef.From(OtherPane())))))
            { Active.Status.Text = "The pane changed. Choose the command again."; return; }
            run();
        }));
        if (pane.Items.SelectedItem is FileView.Row item)
            pane.ContextFor(item, (title, run) => Add(title, "Selection", run));
        if (pane.Items.ItemsSource != null)
            pane.ContextFor(null, (title, run) => Add(title, "Folder", run));
        Add("New tab    Ctrl+T", "Tabs", () => NewTab("", null));
        Add("Close tab    Ctrl+W", "Tabs", () => CloseTab(focused, pane));
        Add(SplitVisible ? "Merge panes    F3" : "Split view    F3", "View", ToggleSplit);
        foreach (var mode in new[] { "Icons", "List", "Details", "Columns" })
            Add(mode, "View", () => pane.SetView(mode));
        WorkspaceCommands((title, run) => Add(title, "Workspace", run), () => { });
        return new FileCommands($"{pane.Location.Text}    ·    {selected.Length} selected", commands) { Owner = this };
    }
    void Commands(object sender, RoutedEventArgs e)
    {
        var palette = Palette();
        if (palette.ShowDialog() == true && IsLoaded) palette.Chosen?.Run();
    }
}

internal partial class FileCommands : Window
{
    readonly List<FileCommand> commands;
    internal FileCommand? Chosen { get; private set; }
    internal FileCommands(string scope, List<FileCommand> commands)
    {
        this.commands = commands;
        InitializeComponent();
        Scope.Text = scope;
        Loaded += (_, _) => Query.Focus();
        Filter(this, null);
    }
    void Filter(object sender, TextChangedEventArgs? e)
    {
        var words = Query.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Hint.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Choices.ItemsSource = commands.Where(c => words.All(w => c.ToString().Contains(w, StringComparison.OrdinalIgnoreCase))).ToArray();
        Choices.SelectedIndex = 0;
        if (Choices.SelectedItem != null) Choices.ScrollIntoView(Choices.SelectedItem);
    }
    void Choose(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject origin && ItemsControl.ContainerFromElement(Choices, origin) is ListBoxItem { Content: FileCommand command })
        { Chosen = command; DialogResult = true; }
    }
    void Keys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) DialogResult = false;
        else if (e.Key == Key.Enter && Choices.SelectedItem is FileCommand command)
        { Chosen = command; DialogResult = true; }
        else if (e.Key is Key.Up or Key.Down && Choices.Items.Count > 0)
        {
            Choices.SelectedIndex = Math.Clamp(Choices.SelectedIndex + (e.Key == Key.Up ? -1 : 1), 0, Choices.Items.Count - 1);
            Choices.ScrollIntoView(Choices.SelectedItem);
        }
        else return;
        e.Handled = true;
    }
}

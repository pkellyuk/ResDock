using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ResDock;

internal sealed class TransferRow(TransferPlan plan, string state) : INotifyPropertyChanged
{
    public TransferPlan Plan { get; } = plan;
    public string SourcePaths => string.Join("\n", Plan.Paths);
    public string State { get; set; } = state;
    public bool Queued => State == "Queued";
    public bool CanChange => State is "Copying" or "Queued" or "Paused" or "Failed";
    public string Action => State is "Copying" or "Queued" ? "Pause" : State == "Failed" ? "Retry" : "Resume";
    public string Detail { get; set; } = "";
    public double Percent => Plan.Finished ? 100 : Plan.Total == 0 ? 0 : Math.Clamp(Plan.Done * 100d / Plan.Total, 0, 100);
    internal string? AfterStop;
    internal long Started, Initial;
    internal CancellationTokenSource? Token;
    public event PropertyChangedEventHandler? PropertyChanged;
    internal void Update()
    {
        if (State == "Copying")
        {
            double seconds = (Environment.TickCount64 - Started) / 1000d;
            double rate = (Plan.Done - Initial - Plan.Reused) / Math.Max(.1, seconds);
            string eta = rate > 0 && seconds > 1 && Plan.Total > Plan.Done ?
                $"   ·   {Math.Ceiling((Plan.Total - Plan.Done) / rate):N0}s left" : "";
            Detail = $"{Plan.Current}   ·   {Size(Plan.Done)} / {Size(Plan.Total)}   ·   {Size((long)Math.Max(0, rate))}/s{eta}";
        }
        PropertyChanged?.Invoke(this, new(null));
    }

    internal static string Size(long bytes) => bytes switch
    {
        >= 1073741824 => $"{bytes / 1073741824d:N2} GiB",
        >= 1048576 => $"{bytes / 1048576d:N1} MiB",
        >= 1024 => $"{bytes / 1024d:N0} KiB",
        _ => $"{bytes} B"
    };
}

internal partial class TransferCenter : Window
{
    readonly FileSession session;
    readonly TransferJournal journal;
    readonly ObservableCollection<TransferRow> rows = [];
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    TransferRow? running;
    int limit;
    bool stopping;
    readonly Dictionary<Guid, TaskCompletionSource> awaitingSync = [];
    internal async Task QueueSync(TransferPlan plan)
    {
        var completion = awaitingSync[plan.Id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try { Enqueue(plan); await completion.Task; }
        finally { awaitingSync.Remove(plan.Id); }
    }

    internal TransferCenter(FileSession session, string root)
    {
        this.session = session;
        journal = new(root);
        InitializeComponent();
        Jobs.ItemsSource = rows;
        foreach (var plan in journal.Load())
        {
            plan.Done = plan.Parts.Where(p => p.Complete).Sum(p => p.Source.Length);
            rows.Add(new(plan, plan.Finished ? "Finished" : "Paused") { Detail = plan.Finished ? "Completed" : "Restored from checkpoint · resume when ready" });
        }
        timer.Tick += (_, _) => Update();
        Closing += (_, e) =>
        {
            if (!stopping && !Dispatcher.HasShutdownStarted) { e.Cancel = true; Hide(); }
        };
        IsVisibleChanged += (_, _) => { if (IsVisible) { Update(); timer.Start(); } else timer.Stop(); };
    }

    internal void Reveal()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }
    internal void Shutdown()
    {
        stopping = true;
        timer.Stop();
        running?.Token?.Cancel();
        if (IsLoaded) Close();
    }

    internal void Enqueue(TransferPlan plan)
    {
        if (rows.Any(r => r.Plan.Id == plan.Id)) { Reveal(); return; }
        journal.Save(plan);
        rows.Insert(0, new(plan, "Queued") { Detail = "Waiting for a worker" });
        Reveal();
        Start();
    }

    async void Start()
    {
        if (stopping || running != null) return;
        var row = rows.LastOrDefault(r => r.Queued);
        if (row == null) return;
        var plan = row.Plan;
        running = row;
        using var token = row.Token = new CancellationTokenSource();
        row.Started = Environment.TickCount64;
        row.Initial = plan.Parts.Where(p => p.Complete).Sum(p => p.Source.Length);
        row.State = "Copying";
        row.AfterStop = null;
        plan.LimitMiB = limit;
        session.TransferStatus("copying", plan.Id);
        try
        {
            var from = session.Resolve(plan.From);
            var to = session.Resolve(plan.To);
            var transfers = session.Files;
            Update();
            await Task.Run(() => transfers.Run(plan, from, to, journal, token.Token));
            int skipped = plan.Parts.Count(p => p.Skipped);
            row.State = "Finished";
            row.Detail = $"{TransferRow.Size(plan.Total)}   ·   {skipped} skipped   ·   {TransferRow.Size(plan.Reused)} reused";
            if (plan.Parts.Any(p => p.Replace != null)) row.Detail += "   ·   Backups saved alongside replaced files";
        }
        catch (Exception ex)
        {
            if (row.AfterStop == "Cancel") await Discard(row);
            else if (row.AfterStop == "Pause") { row.State = "Paused"; row.Detail = "Resume to verify saved chunks"; }
            else { row.State = "Failed"; row.Detail = ex.Message; }
        }
        finally
        {
            row.Token = null;
            if (awaitingSync.TryGetValue(plan.Id, out var completion))
            {
                if (plan.Finished) completion.TrySetResult();
                else completion.TrySetException(new IOException("Transfer interrupted. Check Transfers and preview sync again."));
            }
            row.Update();
            running = null;
            if (!stopping)
            {
                session.TransferStatus("refresh", plan.Id);
                Update();
                Start();
            }
        }
    }

    void Update()
    {
        running?.Update();
        var active = rows.Where(r => r.CanChange).ToArray();
        long bytes = active.Sum(r => r.Plan.Total), done = active.Sum(r => r.Plan.Done);
        Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Summary.Text = $"{active.Length} pending   ·   {rows.Count(r => r.Plan.Finished)} finished   ·   {TransferRow.Size(done)} of {TransferRow.Size(bytes)}";
        Overall.Value = bytes > 0 ? Math.Clamp(done * 100d / bytes, 0, 100) : active.Length == 0 && rows.Count > 0 ? 100 : 0;
    }
    static TransferRow Row(object sender) => (TransferRow)((Button)sender).DataContext;
    void Toggle(object sender, RoutedEventArgs e) => Toggle(Row(sender));
    internal TransferRow FindJob(Guid id) => rows.Single(r => r.Plan.Id == id);
    internal void Toggle(TransferRow row)
    {
        if (row.Token != null)
        {
            row.AfterStop = "Pause";
            row.State = "Pausing";
            row.Token.Cancel();
        }
        else row.State = row.Queued ? "Paused" : "Queued";
        row.Update();
        Start();
    }
    void Priority(object sender, RoutedEventArgs e)
    {
        var row = Row(sender);
        rows.Move(rows.IndexOf(row), rows.Count - 1);
        row.Detail = "Next in queue";
        row.Update();
    }
    async Task Discard(TransferRow row)
    {
        try
        {
            row.State = "Cancelling";
            row.Update();
            if (row.Plan.Parts.Any(p => p.Staged))
                await session.Files.Discard(row.Plan, session.Resolve(row.Plan.To), CancellationToken.None);
            journal.Remove(row.Plan);
            if (awaitingSync.TryGetValue(row.Plan.Id, out var pending)) pending.TrySetCanceled();
            rows.Remove(row);
            Update();
        }
        catch (Exception ex) { row.State = "Failed"; row.Detail = "Cleanup pending · " + ex.Message; row.Update(); }
    }
    async void Cancel(object sender, RoutedEventArgs e)
    {
        var row = Row(sender);
        if (row.Token == null) await Discard(row);
        else
        {
            row.AfterStop = "Cancel";
            row.State = "Cancelling";
            row.Token.Cancel();
            row.Update();
        }
    }
    void Clear(object sender, RoutedEventArgs e)
    {
        foreach (var row in rows.Where(r => r.Plan.Finished && r != running).ToArray())
        {
            try { journal.Remove(row.Plan); rows.Remove(row); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Transfer history"); break; }
        }
        Update();
    }
    void Destination(object sender, RoutedEventArgs e)
    {
        var plan = Row(sender).Plan;
        try { if (plan.Folder != null) session.Browse(plan.Folder, session.Resolve(plan.To)); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Destination unavailable"); }
    }
    void Speed(object sender, SelectionChangedEventArgs e)
    {
        if (Limit?.SelectedItem is ComboBoxItem { Tag: string value }) limit = int.Parse(value);
        if (running != null) Volatile.Write(ref running.Plan.LimitMiB, limit);
    }
    void HideCenter(object sender, RoutedEventArgs e) => Hide();
}

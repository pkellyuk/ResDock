using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ResDock;

static partial class Desktop
{
    [DllImport("kernel32")] internal static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    internal static (long Total, long Used) MemoryUse()
    {
        long[] data = new long[8];
        data[0] = 64;
        return GlobalMemoryStatusEx(data) ? (data[1], data[1] - data[2]) : (0, 0);
    }
}

internal sealed class GpuSampler : IDisposable
{
    [DllImport("pdh", CharSet = CharSet.Unicode)] static extern uint PdhOpenQueryW(string? source, nint user, out nint query);
    [DllImport("pdh", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(nint query, string path, nint user, out nint counter);
    [DllImport("pdh")] static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh")] static extern uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint size, out uint count, nint buffer);
    [DllImport("pdh")] static extern uint PdhCloseQuery(nint query);
    [StructLayout(LayoutKind.Sequential)]
    struct Item { internal nint Name; internal uint Status; internal double Value; }
    [DllImport("pdh")] static extern uint PdhGetFormattedCounterValue(nint counter, uint format, out uint type, out CounterValue value);
    [StructLayout(LayoutKind.Sequential)]
    struct CounterValue { internal uint Status; internal double Value; }
    nint query, counter, diskRead, diskWrite;
    internal (double Read, double Write)? DiskRates()
    {
        lock (this)
        {
            if (diskRead == 0 || diskWrite == 0 ||
                PdhGetFormattedCounterValue(diskRead, 512, out _, out var read) != 0 || read.Status > 1 ||
                PdhGetFormattedCounterValue(diskWrite, 512, out _, out var write) != 0 || write.Status > 1)
                return null;
            return (read.Value, write.Value);
        }
    }
    internal double? Read()
    {
        lock (this)
        {
            if (query == 0)
            {
                if (PdhOpenQueryW(null, 0, out query) != 0) return null;
                PdhAddEnglishCounterW(query, @"\PhysicalDisk(_Total)\Disk Read Bytes/sec", 0, out diskRead);
                PdhAddEnglishCounterW(query, @"\PhysicalDisk(_Total)\Disk Write Bytes/sec", 0, out diskWrite);
                PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", 0, out counter);
            }
            if (PdhCollectQueryData(query) != 0 || counter == 0) return null;
            uint size = 0;
            PdhGetFormattedCounterArrayW(counter, 512, ref size, out _, 0);
            if (size is 0 or > 4194304) return null;
            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArrayW(counter, 512, ref size, out var count, buffer) != 0) return null;
                double highest = 0;
                for (int i = 0; i < count; i++)
                {
                    var sample = Marshal.PtrToStructure<Item>(buffer + i * Marshal.SizeOf<Item>());
                    if (sample.Status <= 1 && double.IsFinite(sample.Value)) highest = Math.Max(highest, sample.Value);
                }
                return Math.Min(100, highest);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }
    public void Dispose()
    {
        lock (this) { if (query != 0) PdhCloseQuery(query); query = counter = diskRead = diskWrite = 0; }
    }
}

internal partial class WidgetBoard : UserControl
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly Sampler sampler = new();
    readonly GpuSampler graphics = new();
    readonly Func<string> deviceInfo;
    readonly Action close;
    internal int Samples { get; private set; }
    bool sampling;
    long idle, total, sent, received, then;
    internal WidgetBoard(Func<string> devices, Action? transfers, Action close)
    {
        InitializeComponent();
        this.close = close;
        deviceInfo = devices;
        Transfers.Visibility = transfers != null ? Visibility.Visible : Visibility.Collapsed;
        Transfers.Click += (_, _) => transfers?.Invoke();
        timer.Tick += (_, _) => Sample();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { timer.Start(); Sample(); }
            else { timer.Stop(); if (!sampling) graphics.Dispose(); }
        };
        Unloaded += (_, _) => { timer.Stop(); if (!sampling) graphics.Dispose(); };
    }

    async void Sample()
    {
        if (!IsVisible || sampling || Window.GetWindow(this)?.WindowState == WindowState.Minimized) return;
        sampling = true;
        Samples++;
        Clock.Text = DateTime.Now.ToString("HH:mm");
        Day.Text = DateTime.Now.ToString("dddd, d MMMM");
        Devices.Text = deviceInfo();
        try
        {
            var info = await Task.Run(() =>
            {
                Desktop.GetSystemTimes(out var idle, out var kernel, out var user);
                var ram = Desktop.MemoryUse();
                var stats = NetworkInterface.GetAllNetworkInterfaces().Where(i => i.OperationalStatus == OperationalStatus.Up &&
                    i.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211).Select(i => i.GetIPStatistics()).ToArray();
                var storage = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                    .Select(d => $"{d.Name}   {TransferRow.Size(d.AvailableFreeSpace)} free of {TransferRow.Size(d.TotalSize)}").ToArray();
                var apps = sampler.Read([]).Stats.OrderByDescending(kv => kv.Value.Cpu).Take(4)
                    .Select(kv => $"{kv.Value.Cpu ?? 0,4:F1}%   ·   {kv.Value.Bytes / 1048576:N0} MiB    {Pins.Label(kv.Key)}");
                return (idle, total: kernel + user, ram, up: stats.Sum(i => i.BytesSent), down: stats.Sum(i => i.BytesReceived),
                    storage: string.Join("\n", storage), apps: string.Join("\n", apps), gpu: graphics.Read(), disk: graphics.DiskRates());
            });
            if (!IsVisible) return;
            if (total > 0 && info.total > total) Cpu.Value = 100 * (1d - (info.idle - idle) / (double)(info.total - total));
            Processor.Text = $"CPU    {Cpu.Value:F1}%";
            Ram.Value = info.ram.Used * 100d / Math.Max(1, info.ram.Total);
            Memory.Text = $"RAM    {TransferRow.Size(info.ram.Used)} / {TransferRow.Size(info.ram.Total)}";
            Gpu.Value = info.gpu ?? 0;
            Graphics.Text = info.gpu == null ? "GPU    unavailable" : $"GPU    {info.gpu:F1}% busiest engine";
            long now = Environment.TickCount64;
            long Speed(long delta) => Math.Max(0, delta * 1000 / Math.Max(1, now - then));
            if (then > 0) Network.Text = $"↓ {TransferRow.Size(Speed(info.down - received))}/s      ↑ {TransferRow.Size(Speed(info.up - sent))}/s";
            (then, idle, total, sent, received) = (now, info.idle, info.total, info.up, info.down);
            Disk.Text = info.disk is { } rates
                ? $"Disk    {TransferRow.Size((long)rates.Read)}/s read    {TransferRow.Size((long)rates.Write)}/s write"
                : "Disk rates unavailable";
            Apps.Text = info.apps;
            Storage.Text = info.storage;
        }
        catch (Exception ex) { Network.Text = "Sample unavailable"; Health.Log("desktop", ex.GetType().Name); }
        finally { sampling = false; if (!IsVisible) graphics.Dispose(); }
    }
    void Dismiss(object sender, RoutedEventArgs e) => close();
    void ToggleCalendar(object sender, RoutedEventArgs e) => Calendar.Visibility = Calendar.IsVisible ? Visibility.Collapsed : Visibility.Visible;
}

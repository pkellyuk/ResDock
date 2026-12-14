using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;

namespace ResDock;

// A single ordered duplex stream per child. Only metadata crosses the dock.
// File bytes flow directly between the transfer worker and disk or TLS.
internal record ComponentMessage(string Op, DockOptions? Options = null, Peer[]? Devices = null,
    string? Path = null, string? Source = null, string? Target = null, string[]? Paths = null,
    Guid Id = default, FileRequest? Request = null, FileReply? Reply = null, string? Error = null, byte[]? Preview = null, Conflict Conflict = Conflict.KeepBoth, bool Move = false);

internal sealed class ComponentPipe(PipeStream stream, int peerPid) : IDisposable
{
    [DllImport("kernel32")] static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32")] static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);

    [DllImport("user32")] static extern bool AllowSetForegroundWindow(int processId);

    readonly Channel<ComponentMessage> output = Channel.CreateBounded<ComponentMessage>(256);
    readonly CancellationTokenSource closed = new();
    internal void Send(ComponentMessage message)
    {
        // Pass the user's foreground permission along the desktop -> dock -> Files
        // route before the receiving process tries to activate its new window.
        if (message.Op == "browse") AllowSetForegroundWindow(peerPid);
        if (!output.Writer.TryWrite(message)) Dispose(); // Never block the UI on a stalled child.
    }

    internal static (ComponentPipe Pipe, Process Child) Launch(string role, string? testRoot = null)
    {
        string name = "ResDock-v1-" + Guid.NewGuid().ToString("N");
        var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false,
                ArgumentList = { "--component-v1", role, Environment.ProcessId.ToString(), name }
            };
            if (testRoot != null) start.ArgumentList.Add(testRoot);
            var child = Process.Start(start) ?? throw new IOException("Cannot start ResDock " + role);
            return (new(server, child.Id), child);
        }
        catch { server.Dispose(); throw; }
    }

    internal static ComponentPipe Connect(int pid, string name)
    {
        using var parent = Process.GetProcessById(pid);
        if (parent.HasExited || parent.MainModule?.FileName != Environment.ProcessPath) throw new IOException();
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        client.Connect(10000);
        if (!GetNamedPipeServerProcessId(client.SafePipeHandle, out int actual) || actual != pid || parent.HasExited)
            throw new IOException("Invalid dock owner.");
        return new(client, pid);
    }

    internal async Task Pump(int childId, Action<ComponentMessage> receive, Action disconnected)
    {
        try
        {
            if (stream is NamedPipeServerStream server)
            {
                using var startup = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
                startup.CancelAfter(15000);
                await server.WaitForConnectionAsync(startup.Token);
                if (!GetNamedPipeClientProcessId(server.SafePipeHandle, out int actual) || actual != childId)
                    throw new IOException("Invalid component.");
            }
            var writer = Write();
            try
            {
                Task<ComponentMessage> ReadFrame() => LanService.Read<ComponentMessage>(stream, closed.Token, 32 * 1024 * 1024);
                while (!closed.IsCancellationRequested)
                {
                    var message = await ReadFrame();
                    if (message.Reply is { More: true } reply)
                    {
                        async Task<FileReply> Next()
                        {
                            var page = await ReadFrame();
                            if (page.Id != message.Id || page.Op != message.Op || page.Target != message.Target || page.Reply == null)
                                throw new IOException("Unexpected folder reply.");
                            return page.Reply;
                        }
                        message = message with { Reply = await reply.Assemble(Next, closed.Token) };
                    }
                    receive(message);
                }
            }
            finally { Dispose(); await writer; }
        }
        catch (Exception ex) { Debug.WriteLine(ex.GetType().Name); }
        finally { Dispose(); disconnected(); }
    }

    async Task Write()
    {
        try
        {
            await foreach (var message in output.Reader.ReadAllAsync(closed.Token))
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
                limit.CancelAfter(15000);
                if (message.Reply?.Items is { Length: > 0 })
                {
                    foreach (var frame in message.Reply.Frames())
                        await LanService.Write(stream, message with { Reply = frame }, limit.Token);
                }
                else await LanService.Write(stream, message, limit.Token);
            }
        }
        finally { Dispose(); }
    }

    int stopped;
    public void Dispose()
    {
        if (Interlocked.Exchange(ref stopped, 1) != 0) return;
        output.Writer.TryComplete();
        closed.Cancel();
        stream.Dispose();
    }
}

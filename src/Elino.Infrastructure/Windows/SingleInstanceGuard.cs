using System.IO.Pipes;

namespace Elino.Infrastructure.Windows;

/// <summary>Prevents multiple conflicting GUI instances from running concurrently and activates the primary window.</summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private const string MutexName = @"Local\Elino_SingleInstance_Mutex_v1";
    private const string PipeName = "Elino_SingleInstance_Activate_v1";

    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _cts = new();
    public bool IsPrimaryInstance { get; }

    public event EventHandler? ActivationRequested;

    public SingleInstanceGuard()
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        IsPrimaryInstance = createdNew;
        if (IsPrimaryInstance)
        {
            _ = Task.Run(ListenForActivationsAsync);
        }
    }

    public static void SignalExistingInstance()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(1000);
            using var writer = new StreamWriter(client);
            writer.WriteLine("ACTIVATE");
            writer.Flush();
        }
        catch
        {
            // Existing instance might be closing
        }
    }

    private async Task ListenForActivationsAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(_cts.Token);
                using var reader = new StreamReader(server);
                var msg = await reader.ReadLineAsync(_cts.Token);
                if (string.Equals(msg, "ACTIVATE", StringComparison.Ordinal))
                {
                    ActivationRequested?.Invoke(this, EventArgs.Empty);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(200);
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
        if (IsPrimaryInstance)
        {
            try { _mutex.ReleaseMutex(); } catch { /* ignore */ }
        }
        _mutex.Dispose();
    }
}

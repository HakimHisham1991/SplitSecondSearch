using System.IO.Pipes;
using System.Text;

namespace SplitSecondSearch;

public sealed class SingleInstance : IDisposable
{
    readonly string _name;
    readonly CancellationTokenSource _cancel = new();
    int _listening;

    SingleInstance(string name) => _name = PipeName(name);

    public static bool TryBecomePrimary(string instance, out SingleInstance? primary)
    {
        primary = null;
        var mutexName = @"Local\SplitSecondSearch.Mutex." + Safe(instance);
        try
        {
            var mutex = new Mutex(true, mutexName, out var created);
            if (!created)
            {
                mutex.Dispose();
                return false;
            }

            primary = new SingleInstance(instance) { Mutex = mutex };
            return true;
        }
        catch
        {
            return true;
        }
    }

    Mutex? Mutex { get; init; }

    public void Listen(Action<string> onMessage)
    {
        if (Interlocked.Exchange(ref _listening, 1) == 1)
            return;
        var token = _cancel.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await using var pipe = new NamedPipeServerStream(_name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await pipe.WaitForConnectionAsync(token);
                    using var reader = new StreamReader(pipe, Encoding.UTF8);
                    var text = await reader.ReadToEndAsync(token);
                    if (!string.IsNullOrEmpty(text))
                        onMessage(text);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(200, token).ContinueWith(static _ => { });
                }
            }
        }, token);
    }

    public static void Send(string instance, string message)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName(instance), PipeDirection.Out);
            pipe.Connect(1500);
            var bytes = Encoding.UTF8.GetBytes(message);
            pipe.Write(bytes, 0, bytes.Length);
            pipe.Flush();
        }
        catch
        {
            // The other instance may already be closing.
        }
    }

    public void Dispose()
    {
        _cancel.Cancel();
        try { Mutex?.Dispose(); } catch { /* abandoned on exit */ }
    }

    static string PipeName(string instance) => "SplitSecondSearch.Pipe." + Safe(instance);

    static string Safe(string name)
    {
        var sb = new StringBuilder();
        foreach (var c in name)
        {
            if (char.IsLetterOrDigit(c))
                sb.Append(c);
        }

        return sb.Length == 0 ? "default" : sb.ToString();
    }
}

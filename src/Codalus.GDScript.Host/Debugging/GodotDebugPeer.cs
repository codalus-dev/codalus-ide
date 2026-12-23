using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Codalus.GDScript.Host.Debugging;

/// <summary>A message of Godot's remote debugger: its name, the game's thread it's from or for, and its data.</summary>
internal sealed record GodotMessage(string Name, ulong ThreadId, IReadOnlyList<object?> Data);

/// <summary>
/// The IDE's end of Godot's remote debugger connection (<c>core/debugger/remote_debugger_peer.cpp</c>, MIT): the game
/// started with <c>--remote-debug tcp://127.0.0.1:&lt;port&gt;</c> connects to <see cref="Listen"/>'s port. Each message
/// either way is a 32-bit little-endian length and an encoded <c>Array</c> <c>[name, thread id, data]</c>
/// (<see cref="GodotVariant"/>). One game per listener: the first connection is the game's.
/// </summary>
internal sealed class GodotDebugPeer : IAsyncDisposable
{
    /// <summary>Godot's own limit on a message (8 MiB), past which it drops the connection.</summary>
    private const int MaxMessage = 8 << 20;

    private readonly TcpListener _listener;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _stop = new();
    private TcpClient? _client;
    private NetworkStream? _stream;
    private int _disposed;

    private GodotDebugPeer(TcpListener listener)
    {
        _listener = listener;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>
    /// The port games connect to, read once: the listener stops when the game connects, and a launch that named the port
    /// in the log just then failed with "Cannot access a disposed object" (Windows CI, run 51207509098).
    /// </summary>
    public int Port { get; }

    /// <summary>Completes once the game connected.</summary>
    public Task Connected => _connected.Task;

    /// <summary>Completes when the game's connection ended (the game ended, or broke the connection).</summary>
    public Task Closed => _closed.Task;

    /// <summary>Each message from the game, in order, on the reading thread.</summary>
    public event Action<GodotMessage>? MessageReceived;

    /// <summary>What went wrong with a message (it's skipped), for the host's log.</summary>
    public event Action<string>? Problem;

    /// <summary>Listens on the loopback address at <paramref name="port"/> (0: any free one) and accepts the game in the background.</summary>
    public static GodotDebugPeer Listen(int port)
    {
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start(1);
        var peer = new GodotDebugPeer(listener);
        _ = peer.AcceptAsync();
        return peer;
    }

    private async Task AcceptAsync()
    {
        try
        {
            var client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            client.NoDelay = true;
            _client = client;
            _stream = client.GetStream();
            _listener.Stop(); // one game per session
            _connected.TrySetResult();
            await ReadAsync(_stream).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or IOException or ObjectDisposedException)
        {
        }
        finally
        {
            _connected.TrySetCanceled();
            _closed.TrySetResult();
        }
    }

    private async Task ReadAsync(NetworkStream stream)
    {
        var header = new byte[4];
        while (!_stop.IsCancellationRequested)
        {
            if (!await ReadExactlyAsync(stream, header).ConfigureAwait(false))
            {
                return;
            }

            var length = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (length is < 4 or > MaxMessage)
            {
                Problem?.Invoke($"A message of {length} bytes: the connection is closed.");
                return;
            }

            var body = new byte[length];
            if (!await ReadExactlyAsync(stream, body).ConfigureAwait(false))
            {
                return;
            }

            GodotMessage message;
            try
            {
                message = Parse(GodotVariant.Decode(body));
            }
            catch (InvalidDataException ex)
            {
                Problem?.Invoke("A message that couldn't be read: " + ex.Message);
                continue;
            }

            MessageReceived?.Invoke(message);
        }
    }

    private async Task<bool> ReadExactlyAsync(NetworkStream stream, byte[] buffer)
    {
        try
        {
            await stream.ReadExactlyAsync(buffer, _stop.Token).ConfigureAwait(false);
            return true;
        }
        catch (EndOfStreamException)
        {
            return false;
        }
    }

    /// <summary>A decoded message: an <c>Array</c> of a name, a thread id and an <c>Array</c> of data.</summary>
    internal static GodotMessage Parse(object? value) =>
        value is WireArray { Items: [string name, long thread, WireArray data] }
            ? new GodotMessage(name, unchecked((ulong)thread), data.Items)
            : throw new InvalidDataException("A message isn't [name, thread, data].");

    /// <summary>A message's bytes as the game reads them: its length, then <c>[name, thread, data]</c>.</summary>
    internal static byte[] Frame(string name, ulong threadId, IReadOnlyList<object?> data)
    {
        var body = GodotVariant.Encode(new WireArray([name, unchecked((long)threadId), new WireArray(data)]));
        var framed = new byte[body.Length + 4];
        BinaryPrimitives.WriteInt32LittleEndian(framed, body.Length);
        body.CopyTo(framed, 4);
        return framed;
    }

    /// <summary>Sends <paramref name="name"/> to the game's thread <paramref name="threadId"/>; false when the game isn't connected.</summary>
    public async Task<bool> SendAsync(string name, ulong threadId, IReadOnlyList<object?> data)
    {
        if (_stream is not { } stream || _closed.Task.IsCompleted)
        {
            return false;
        }

        var framed = Frame(name, threadId, data);
        await _write.WaitAsync().ConfigureAwait(false);
        try
        {
            await stream.WriteAsync(framed).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
        {
            return false;
        }
        finally
        {
            _write.Release();
        }
    }

    /// <summary>
    /// Ends the connection and stops listening. Safe to call more than once: an attached session's Disconnect disposes
    /// the peer, and the adapter's <c>await using</c> disposes it again (M77a QA: the second call threw on the disposed
    /// cancellation source and printed an unhandled exception in the Debug Console after Stop).
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        _listener.Stop();
        _client?.Dispose();
        await _closed.Task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _stop.Dispose();
        _write.Dispose();
    }
}

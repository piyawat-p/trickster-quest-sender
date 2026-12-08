using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using TricksterQuestSender.Core;

namespace QuestSenderWin;

internal sealed class BrowserDialogReader : IDisposable
{
    private const string Origin = "chrome-extension://ghpamapeechooemmlpknknfcncikgbmh";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly TcpListener _listener = new(IPAddress.Loopback, 47651) { ExclusiveAddressUse = true };
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private (BrowserDialog Snapshot, long Received)? _latest;
    public SocketError? StartError { get; }

    public BrowserDialogReader()
    {
        try
        {
            _listener.Start();
            _ = ReceiveAsync(_stop.Token);
        }
        catch (SocketException ex)
        {
            StartError = ex.SocketErrorCode;
            _listener.Stop();
        }
    }

    public BrowserDialog? Current()
    {
        lock (_gate)
            return _latest is { } latest && Environment.TickCount64 - latest.Received < 1500
                ? latest.Snapshot : null;
    }

    private async Task ReceiveAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { return; }
            _ = RespondAsync(client, ct);
        }
    }

    private async Task RespondAsync(TcpClient client, CancellationToken ct)
    {
        using var connection = client;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var stream = client.GetStream();
            var status = await ProcessAsync(stream, timeout.Token).ConfigureAwait(false);
            var response = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(response, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or JsonException or OperationCanceledException)
        {
            // An incomplete or malformed request does not replace the last good snapshot.
        }
    }

    private async Task<string> ProcessAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[20_480];
        var received = 0;
        var separator = -1;
        while (separator < 0 && received < 4096)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(received, 4096 - received), ct).ConfigureAwait(false);
            if (count == 0) return "400 Bad Request";
            received += count;
            separator = buffer.AsSpan(0, received).IndexOf("\r\n\r\n"u8);
        }
        if (separator < 0) return "400 Bad Request";
        var lines = Encoding.ASCII.GetString(buffer, 0, separator).Split("\r\n");
        if (lines[0] != "POST /dialog HTTP/1.1") return "404 Not Found";
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0 || !headers.TryAdd(line[..colon], line[(colon + 1)..].Trim()))
                return "400 Bad Request";
        }
        if (headers.GetValueOrDefault("Origin") != Origin) return "403 Forbidden";
        if (headers.ContainsKey("Transfer-Encoding") || !int.TryParse(headers.GetValueOrDefault("Content-Length"), out int length)
            || length is < 1 or > 16384) return "400 Bad Request";

        var start = separator + 4;
        var end = start + length;
        while (received < end)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(received, end - received), ct).ConfigureAwait(false);
            if (count == 0) return "400 Bad Request";
            received += count;
        }
        var snapshot = JsonSerializer.Deserialize<BrowserDialog>(buffer.AsSpan(start, length), Json);
        if (snapshot is not { Signature: not null, Option: not null, Lines: not null }
            || snapshot.Session == Guid.Empty || snapshot.Lines.Any(line => line is null))
            return "400 Bad Request";
        lock (_gate)
        {
            if (snapshot.Active && (snapshot.Focused || _latest is null) || _latest?.Snapshot.Session == snapshot.Session)
            {
                _latest = (snapshot, Environment.TickCount64);
            }
        }
        return "204 No Content";
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        _stop.Dispose();
    }
}

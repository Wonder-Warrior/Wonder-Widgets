using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WonderDiscordRpcAddon;

internal sealed class DiscordActivityPayload
{
    [JsonPropertyName("type")]
    public int Type { get; set; }

    [JsonPropertyName("name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; set; }

    [JsonPropertyName("status_display_type")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? StatusDisplayType { get; set; }

    [JsonPropertyName("details")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Details { get; set; }

    [JsonPropertyName("state")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? State { get; set; }

    [JsonPropertyName("timestamps")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DiscordTimestamps? Timestamps { get; set; }

    [JsonPropertyName("assets")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DiscordAssets? Assets { get; set; }

    [JsonPropertyName("party")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DiscordParty? Party { get; set; }

    [JsonPropertyName("buttons")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<DiscordButton>? Buttons { get; set; }

    [JsonPropertyName("instance")]
    public bool Instance { get; set; } = false;
}

internal sealed class DiscordTimestamps
{
    [JsonPropertyName("start")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? Start { get; set; }

    [JsonPropertyName("end")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? End { get; set; }
}

internal sealed class DiscordAssets
{
    [JsonPropertyName("large_image")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LargeImage { get; set; }

    [JsonPropertyName("large_text")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LargeText { get; set; }

    [JsonPropertyName("small_image")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SmallImage { get; set; }

    [JsonPropertyName("small_text")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SmallText { get; set; }
}

internal sealed class DiscordParty
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "wonder-rpc-party";

    [JsonPropertyName("size")]
    public int[] Size { get; set; } = [1, 1];
}

internal sealed class DiscordButton
{
    [JsonPropertyName("label")]
    public string Label { get; set; } = "";

    [JsonPropertyName("url")]
    public string Url { get; set; } = "";
}

/// <summary>
/// Zero-dependency native Discord Rich Presence IPC client over Windows Named Pipes (discord-ipc-0..9).
/// Handles handshake, READY user identification, PING/PONG keepalives, SET_ACTIVITY, CLEAR, and auto-reconnect.
/// </summary>
internal sealed class DiscordIpcClient : IDisposable
{
    private const uint OpHandshake = 0;
    private const uint OpFrame = 1;
    private const uint OpClose = 2;
    private const uint OpPing = 3;
    private const uint OpPong = 4;

    private readonly object _writeLock = new();
    private NamedPipeClientStream? _pipe;
    private CancellationTokenSource? _cts;
    private Task? _readLoopTask;
    private string _clientId = "";
    private bool _isReady;

    public bool IsConnected => _pipe is { IsConnected: true } && _isReady;
    public string ConnectedUser { get; private set; } = "";
    public string StatusMessage { get; private set; } = "Disconnected";

    public event Action<bool, string>? StatusChanged;

    public bool Connect(string clientId)
    {
        clientId = (clientId ?? "").Trim();
        if (string.IsNullOrEmpty(clientId))
        {
            Disconnect("Enter a Discord Application ID");
            return false;
        }

        if (IsConnected && _clientId.Equals(clientId, StringComparison.Ordinal))
            return true;

        Disconnect("Connecting to Discord...");
        _clientId = clientId;

        NamedPipeClientStream? connectedPipe = null;
        for (int i = 0; i <= 9; i++)
        {
            var candidate = new NamedPipeClientStream(".", $"discord-ipc-{i}", PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                candidate.Connect(180);
                connectedPipe = candidate;
                break;
            }
            catch
            {
                candidate.Dispose();
            }
        }

        if (connectedPipe == null)
        {
            UpdateStatus(false, "Waiting for Discord desktop app...");
            return false;
        }

        _pipe = connectedPipe;
        _cts = new CancellationTokenSource();

        try
        {
            string handshake = JsonSerializer.Serialize(new { v = 1, client_id = _clientId });
            SendPacket(OpHandshake, handshake);

            // Read initial READY / ERROR response synchronously with short timeout so caller knows immediately
            var (op, json) = ReadPacket(_pipe, _cts.Token);
            if (op == OpFrame && !string.IsNullOrEmpty(json))
            {
                HandleIncomingJson(json);
            }
            else if (op == OpClose)
            {
                Disconnect("Discord rejected Application ID");
                return false;
            }

            if (!_isReady)
            {
                Disconnect("Handshake failed — check Application ID");
                return false;
            }

            var ct = _cts.Token;
            var pipeRef = _pipe;
            _readLoopTask = Task.Run(() => ReadLoop(pipeRef, ct), ct);
            return true;
        }
        catch (Exception ex)
        {
            Disconnect($"Connection failed ({ex.GetType().Name})");
            return false;
        }
    }

    public bool SetActivity(DiscordActivityPayload? activity)
    {
        if (!IsConnected || _pipe == null) return false;

        try
        {
            var frame = new
            {
                cmd = "SET_ACTIVITY",
                args = new
                {
                    pid = Environment.ProcessId,
                    activity
                },
                nonce = Guid.NewGuid().ToString("N")
            };
            string json = JsonSerializer.Serialize(frame);
            SendPacket(OpFrame, json);
            return true;
        }
        catch
        {
            Disconnect("Lost connection to Discord");
            return false;
        }
    }

    public void ClearActivity() => SetActivity(null);

    public void Disconnect(string reason = "Disconnected")
    {
        _isReady = false;
        ConnectedUser = "";
        try { _cts?.Cancel(); } catch { }
        try { _cts?.Dispose(); } catch { }
        _cts = null;

        lock (_writeLock)
        {
            if (_pipe != null)
            {
                try
                {
                    if (_pipe.IsConnected)
                        SendPacketNoLock(OpClose, "{}");
                }
                catch { }
                try { _pipe.Dispose(); } catch { }
                _pipe = null;
            }
        }

        UpdateStatus(false, reason);
    }

    private void ReadLoop(NamedPipeClientStream pipe, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && pipe.IsConnected)
            {
                var (op, json) = ReadPacket(pipe, ct);
                if (op == uint.MaxValue) break;

                if (op == OpPing)
                {
                    SendPacket(OpPong, json ?? "{}");
                }
                else if (op == OpClose)
                {
                    break;
                }
                else if (op == OpFrame && !string.IsNullOrEmpty(json))
                {
                    HandleIncomingJson(json);
                }
            }
        }
        catch { }

        if (!ct.IsCancellationRequested)
            Disconnect("Disconnected from Discord");
    }

    private void HandleIncomingJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string evt = root.TryGetProperty("evt", out var evProp) ? (evProp.GetString() ?? "") : "";

            if (evt.Equals("READY", StringComparison.OrdinalIgnoreCase))
            {
                string user = "";
                if (root.TryGetProperty("data", out var data) && data.TryGetProperty("user", out var u))
                {
                    if (u.TryGetProperty("global_name", out var gn) && gn.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(gn.GetString()))
                        user = gn.GetString()!;
                    else if (u.TryGetProperty("username", out var un) && un.ValueKind == JsonValueKind.String)
                        user = un.GetString()!;
                }
                ConnectedUser = user;
                _isReady = true;
                UpdateStatus(true, string.IsNullOrEmpty(user) ? "Connected to Discord" : $"Connected as {user}");
            }
            else if (evt.Equals("ERROR", StringComparison.OrdinalIgnoreCase))
            {
                string msg = "Discord RPC error";
                if (root.TryGetProperty("data", out var data) && data.TryGetProperty("message", out var mp) && mp.ValueKind == JsonValueKind.String)
                    msg = mp.GetString()!;
                UpdateStatus(_isReady, $"Discord error: {msg}");
            }
        }
        catch { }
    }

    private void SendPacket(uint opcode, string json)
    {
        lock (_writeLock)
            SendPacketNoLock(opcode, json);
    }

    private void SendPacketNoLock(uint opcode, string json)
    {
        if (_pipe == null || !_pipe.IsConnected) return;
        byte[] body = Encoding.UTF8.GetBytes(json);
        byte[] packet = new byte[8 + body.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0, 4), opcode);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4, 4), (uint)body.Length);
        Buffer.BlockCopy(body, 0, packet, 8, body.Length);
        _pipe.Write(packet, 0, packet.Length);
        _pipe.Flush();
    }

    private static (uint Op, string? Json) ReadPacket(NamedPipeClientStream pipe, CancellationToken ct)
    {
        byte[] header = new byte[8];
        if (!ReadExact(pipe, header, 8, ct)) return (uint.MaxValue, null);
        uint op = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0, 4));
        uint len = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4, 4));
        if (len > 1_048_576) return (uint.MaxValue, null);

        byte[] body = new byte[len];
        if (len > 0 && !ReadExact(pipe, body, (int)len, ct)) return (uint.MaxValue, null);
        return (op, Encoding.UTF8.GetString(body));
    }

    private static bool ReadExact(Stream s, byte[] buf, int count, CancellationToken ct)
    {
        int read = 0;
        while (read < count)
        {
            int n = s.ReadAsync(buf.AsMemory(read, count - read), ct).AsTask().GetAwaiter().GetResult();
            if (n <= 0) return false;
            read += n;
        }
        return true;
    }

    private void UpdateStatus(bool connected, string message)
    {
        StatusMessage = message;
        StatusChanged?.Invoke(connected, message);
    }

    public void Dispose() => Disconnect("Stopped");
}

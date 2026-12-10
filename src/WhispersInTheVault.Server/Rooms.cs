using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using WhispersInTheVault.Game;

namespace WhispersInTheVault.Server;

/// <summary>One browser connected over a WebSocket. Outgoing messages go through a queue,
/// so the game loop never waits on a slow network.</summary>
public sealed class Connection
{
    private readonly WebSocket _socket;
    private readonly Channel<string> _outbox = Channel.CreateBounded<string>(
        new BoundedChannelOptions(32) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    public Connection(WebSocket socket) => _socket = socket;

    public GameRoom? Room { get; set; }
    public int PlayerId { get; set; }

    public void Send(string json) => _outbox.Writer.TryWrite(json);

    public async Task PumpAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var msg in _outbox.Reader.ReadAllAsync(ct))
                await _socket.SendAsync(Encoding.UTF8.GetBytes(msg), WebSocketMessageType.Text, true, ct);
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException) { }
    }

    public void Close() => _outbox.Writer.TryComplete();
}

/// <summary>A match plus the people connected to it. All access goes through Lock.</summary>
public sealed class GameRoom
{
    public GameRoom(string code, int seed)
    {
        Code = code;
        Match = new Match(seed);
    }

    public string Code { get; }
    public Match Match { get; }
    public object Lock { get; } = new();
    public Dictionary<int, Connection> Connections { get; } = new();
    public DateTime EmptySince { get; set; } = DateTime.UtcNow;
}

public sealed class RoomRegistry
{
    // No easily confused letters (I/1, O/0).
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    private readonly ConcurrentDictionary<string, GameRoom> _rooms = new();

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public IEnumerable<GameRoom> All => _rooms.Values;

    public GameRoom Create()
    {
        while (true)
        {
            var code = new string(Enumerable.Range(0, 4)
                .Select(_ => Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]).ToArray());
            var room = new GameRoom(code, RandomNumberGenerator.GetInt32(int.MaxValue));
            if (_rooms.TryAdd(code, room)) return room;
        }
    }

    public GameRoom? Find(string? code) =>
        code != null && _rooms.TryGetValue(code.Trim().ToUpperInvariant(), out var r) ? r : null;

    public void Remove(GameRoom room) => _rooms.TryRemove(room.Code, out _);
}

/// <summary>Runs every room 20 times a second and sends each player their own view.</summary>
public sealed class GameLoop : BackgroundService
{
    public const double TickSeconds = 0.05;
    private readonly RoomRegistry _rooms;

    public GameLoop(RoomRegistry rooms) => _rooms = rooms;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(TickSeconds));
        var last = DateTime.UtcNow;
        while (await timer.WaitForNextTickAsync(ct))
        {
            var now = DateTime.UtcNow;
            double dt = Math.Min(0.1, (now - last).TotalSeconds);  // never jump far after a stall
            last = now;
            foreach (var room in _rooms.All)
            {
                lock (room.Lock)
                {
                    room.Match.Tick(dt);
                    foreach (var (playerId, conn) in room.Connections)
                        conn.Send(JsonSerializer.Serialize(new { t = "state", s = Views.For(room.Match, playerId) }, RoomRegistry.Json));
                    if (room.Connections.Count > 0) room.EmptySince = now;
                    else if (now - room.EmptySince > TimeSpan.FromMinutes(2)) _rooms.Remove(room);
                }
            }
        }
    }
}

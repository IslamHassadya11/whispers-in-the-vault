using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using WhispersInTheVault.Game;

namespace WhispersInTheVault.Server;

/// <summary>
/// Reads commands from one browser and applies them to its room.
/// The client only says what the player wants to do; the server checks every
/// command against the rules, so a modified client can't cheat.
/// </summary>
public static class SocketHandler
{
    public static async Task RunAsync(WebSocket socket, RoomRegistry rooms, CancellationToken ct)
    {
        var conn = new Connection(socket);
        var pump = conn.PumpAsync(ct);
        var buffer = new byte[8 * 1024];
        try
        {
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var text = await ReceiveAsync(socket, buffer, ct);
                if (text == null) break;
                try
                {
                    using var doc = JsonDocument.Parse(text);
                    Handle(conn, rooms, doc.RootElement);
                }
                catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
                {
                    Error(conn, e is InvalidOperationException ? e.Message : "Bad message.");
                }
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException) { }
        finally
        {
            if (conn.Room is { } room)
                lock (room.Lock)
                {
                    room.Connections.Remove(conn.PlayerId);
                    room.Match.RemovePlayer(conn.PlayerId);
                }
            conn.Close();
            await pump;
            if (socket.State == WebSocketState.Open)
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        }
    }

    private static async Task<string?> ReceiveAsync(WebSocket socket, byte[] buffer, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        WebSocketReceiveResult r;
        do
        {
            r = await socket.ReceiveAsync(buffer, ct);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buffer, 0, r.Count);
            if (ms.Length > 64 * 1024) return null;  // nobody needs messages that big
        } while (!r.EndOfMessage);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void Error(Connection conn, string message) =>
        conn.Send(JsonSerializer.Serialize(new { t = "error", message }, RoomRegistry.Json));

    private static void Handle(Connection conn, RoomRegistry rooms, JsonElement msg)
    {
        string type = msg.GetProperty("t").GetString() ?? "";

        if (conn.Room == null)
        {
            string name = msg.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            GameRoom? room = type switch
            {
                "create" => rooms.Create(),
                "join" => rooms.Find(msg.TryGetProperty("code", out var c) ? c.GetString() : null),
                _ => throw new InvalidOperationException("Create or join a room first."),
            };
            if (room == null) throw new InvalidOperationException("No room with that code.");
            lock (room.Lock)
            {
                var player = room.Match.AddPlayer(name);  // throws if full or already playing
                conn.Room = room;
                conn.PlayerId = player.Id;
                room.Connections[player.Id] = conn;
                conn.Send(JsonSerializer.Serialize(
                    new { t = "welcome", code = room.Code, you = player.Id, map = Views.Map(room.Match.Map) },
                    RoomRegistry.Json));
            }
            return;
        }

        var r = conn.Room;
        int id = conn.PlayerId;
        lock (r.Lock)
        {
            var m = r.Match;
            CommandResult result = type switch
            {
                "input" => SetInput(m, id, msg),
                "start" => m.Start(id),
                "addBot" => AddBot(m, id),
                "removeBot" => RemoveBot(m, id, msg.GetProperty("id").GetInt32()),
                "arrest" => m.Arrest(id),
                "report" => m.Report(id),
                "huddle" => m.Huddle(id),
                "sabotage" => m.Sabotage(id),
                "scan" => m.Scan(id),
                "swipe" => m.Swipe(id),
                "disguise" => m.Disguise(id),
                "powercut" => m.PowerCut(id),
                "lock" => m.Lock(id),
                "radio" => m.Radio(id, msg.GetProperty("room").GetString() ?? ""),
                "plant" => m.Plant(id),
                "wipe" => m.Wipe(id),
                "cctv" => Reply(conn, m.Cctv(id, out var footage), () => new { t = "cctv", frames = footage }),
                "doorlog" => Reply(conn, m.DoorLog(id, out var lines), () => new { t = "doorlog", lines }),
                "alibi" => m.AnswerAlibi(id, msg.GetProperty("room").GetString() ?? ""),
                "rumor" => m.FakeRumor(id, msg.GetProperty("target").GetInt32(), msg.GetProperty("room").GetString() ?? ""),
                "settings" => m.SetRivalCrews(id, msg.GetProperty("rival").GetBoolean()),
                "vote" => m.CastVote(id, msg.GetProperty("target").GetInt32()),
                "chat" => m.Chat(id, msg.GetProperty("text").GetString() ?? ""),
                "lobby" => m.ReturnToLobby(id),
                _ => CommandResult.Fail("Unknown command."),
            };
            if (!result.Ok) Error(conn, result.Error!);
        }
    }

    /// <summary>Some commands answer only the player who asked, like a replay of the camera tapes.</summary>
    private static CommandResult Reply(Connection conn, CommandResult result, Func<object> payload)
    {
        if (result.Ok) conn.Send(JsonSerializer.Serialize(payload(), RoomRegistry.Json));
        return result;
    }

    private static CommandResult SetInput(Match m, int id, JsonElement msg)
    {
        double x = msg.GetProperty("x").GetDouble(), y = msg.GetProperty("y").GetDouble();
        if (!double.IsFinite(x) || !double.IsFinite(y)) return CommandResult.Fail("Bad input.");
        m.SetInput(id, new PlayerInput { Move = new Vec2(Math.Clamp(x, -1, 1), Math.Clamp(y, -1, 1)), Use = msg.GetProperty("use").GetBoolean() });
        return CommandResult.Success;
    }

    private static CommandResult AddBot(Match m, int id)
    {
        if (id != m.HostId) return CommandResult.Fail("Only the host can add bots.");
        m.AddBot();
        return CommandResult.Success;
    }

    private static CommandResult RemoveBot(Match m, int id, int botId)
    {
        if (id != m.HostId) return CommandResult.Fail("Only the host can remove bots.");
        if (m.Phase != Phase.Lobby || m.Find(botId) is not { IsBot: true }) return CommandResult.Fail("Can't remove that player.");
        m.RemovePlayer(botId);
        return CommandResult.Success;
    }
}

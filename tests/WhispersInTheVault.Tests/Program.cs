using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using WhispersInTheVault.Game;
using WhispersInTheVault.Server;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

// A tiny test runner: each test is a method; Check() records failures.
var tests = new (string Name, Func<Task> Run)[]
{
    ("every task, the alarm panel and the table can be reached", T.MapIsConnected),
    ("players can't walk through walls", T.WallsBlockMovement),
    ("roles and tasks are dealt correctly", T.RolesAndTasks),
    ("a task needs the full time, in range", T.TaskTiming),
    ("arrest: range, cooldown and only cops", T.ArrestRules),
    ("report and huddle start meetings, with limits", T.MeetingTriggers),
    ("voting: majority, ties and skips", T.Voting),
    ("voting out the cop wins it for the crew", T.EjectingCopWins),
    ("finishing every task wins it for the crew", T.TasksWin),
    ("the alarm: fix it in time or the police come", T.Alarm),
    ("robbers never learn who the cop is", T.SecretRoles),
    ("caught robbers can still finish tasks", T.GhostsDoTasks),
    ("a player leaving mid-game is replaced by a bot", T.LeaverBecomesBot),
    ("bot-only games finish, and both sides can win", T.BotGames),
    ("games replay exactly from the same seed", T.Deterministic),
    ("server: create, join, add bots, start, play over WebSockets", T.ServerEndToEnd),
};

int failed = 0;
foreach (var (name, run) in tests)
{
    T.Failures.Clear();
    try { await run(); }
    catch (Exception e) { T.Failures.Add($"threw {e.GetType().Name}: {e.Message}"); }
    Console.WriteLine($"{(T.Failures.Count == 0 ? "[ ok ]" : "[FAIL]")} {name}");
    foreach (var f in T.Failures) Console.WriteLine($"         {f}");
    if (T.Failures.Count > 0) failed++;
}
Console.WriteLine($"\n{tests.Length} tests, {failed} failed");
return failed == 0 ? 0 : 1;

static class T
{
    public static readonly List<string> Failures = new();

    static void Check(bool ok, string what)
    {
        if (!ok) Failures.Add(what);
    }

    /// <summary>A started game with n humans (no bots) and known roles: player 1 is the cop.</summary>
    static Match Game(int n = 5, int seed = 1)
    {
        var m = new Match(seed);
        for (int i = 0; i < n; i++) m.AddPlayer("P" + (i + 1));
        m.Start(m.HostId!.Value);
        foreach (var p in m.Players) p.Role = Role.Robber;
        m.Players[0].Role = Role.Cop;
        return m;
    }

    static void Run(Match m, double seconds)
    {
        for (int i = 0, n = (int)Math.Round(seconds / 0.05); i < n; i++) m.Tick(0.05);
    }

    // ------------------------------------------------------------------ map

    public static Task MapIsConnected()
    {
        var map = new GameMap();
        foreach (var spot in map.Tasks)
        {
            Check(map.FindPath(map.Spawn, spot.Position).Count > 0, $"no path to {spot.Name}");
            Check(map.Fits(spot.Position, Rules.PlayerRadius) || map.IsFloor((int)spot.Position.X, (int)spot.Position.Y), $"{spot.Name} is inside a wall");
        }
        Check(map.FindPath(map.Spawn, map.AlarmPanel).Count > 0, "no path to the alarm panel");
        Check(map.RoomAt(map.Spawn) == "Lobby", "spawn should be in the lobby");
        return Task.CompletedTask;
    }

    public static Task WallsBlockMovement()
    {
        var m = Game();
        var p = m.Players[1];
        p.Position = new Vec2(15, 11.5);  // lobby, just below its north wall (away from the door)
        m.SetInput(p.Id, new PlayerInput { Move = new Vec2(0, -1) });
        Run(m, 2);
        Check(p.Position.Y >= 11 + Rules.PlayerRadius - 1e-6, $"walked into the wall (y={p.Position.Y:F2})");
        Check(p.Position.Y < 11 + Rules.PlayerRadius + 0.01, $"should stop right at the wall (y={p.Position.Y:F3})");
        m.SetInput(p.Id, new PlayerInput { Move = new Vec2(1, 0) });
        var before = p.Position;
        Run(m, 0.5);
        Check(Math.Abs(p.Position.X - before.X - Rules.Speed * 0.5) < 0.1, "should slide along the wall at full speed");
        return Task.CompletedTask;
    }

    public static Task RolesAndTasks()
    {
        foreach (int n in new[] { 4, 6, 7, 10 })
        {
            var m = new Match(n);
            for (int i = 0; i < n; i++) m.AddPlayer("P" + i);
            Check(m.Start(m.HostId!.Value).Ok, "start failed");
            Check(m.Cops.Count() == (n >= 7 ? 2 : 1), $"{n} players should have {(n >= 7 ? 2 : 1)} cop(s)");
            foreach (var p in m.Players)
                Check(p.Tasks.Count == Rules.TasksPerPlayer && p.Tasks.Select(t => t.Spot.Id).Distinct().Count() == Rules.TasksPerPlayer,
                      "each player needs distinct tasks");
        }
        var small = new Match();
        for (int i = 0; i < 3; i++) small.AddPlayer("P" + i);
        Check(!small.Start(small.HostId!.Value).Ok, "3 players must not be able to start");
        var notHost = Game();
        Check(!new Match().Start(99).Ok, "a stranger can't start");
        Check(notHost.Phase == Phase.Playing, "game should be running");
        return Task.CompletedTask;
    }

    public static Task TaskTiming()
    {
        var m = Game();
        var p = m.Players[1];
        var task = p.Tasks[0];
        p.Position = task.Spot.Position;
        m.SetInput(p.Id, new PlayerInput { Use = true });
        Run(m, task.Spot.Seconds - 0.5);
        Check(!task.Done, "finished too early");
        m.SetInput(p.Id, new PlayerInput());
        Run(m, 2);
        Check(!task.Done && task.Progress > 0, "letting go should pause the task, not finish or reset it");
        m.SetInput(p.Id, new PlayerInput { Use = true });
        Run(m, 0.6);
        Check(task.Done, "should finish after the full time");

        var far = p.Tasks[1];
        p.Position = far.Spot.Position + new Vec2(0, 2);  // out of range
        Run(m, far.Spot.Seconds + 1);
        Check(far.Progress == 0 || !m.Map.Fits(p.Position, Rules.PlayerRadius), "a task far away must not progress");
        return Task.CompletedTask;
    }

    public static Task ArrestRules()
    {
        var m = Game();
        var cop = m.Players[0];
        var victim = m.Players[1];
        Check(!m.Arrest(victim.Id).Ok, "a robber must not be able to arrest");

        cop.ArrestCooldown = 0;
        cop.Position = new Vec2(30.5, 3.5);
        victim.Position = new Vec2(33.5, 3.5);
        foreach (var other in m.Players.Skip(2)) other.Position = new Vec2(3.5, 22.5);
        Check(!m.Arrest(cop.Id).Ok, "arrest from too far away");
        victim.Position = new Vec2(31.5, 3.5);
        Check(m.Arrest(cop.Id).Ok, "arrest in range should work");
        Check(victim.Caught && m.Markers.Count == 1, "victim should be caught and leave handcuffs");
        Check(m.Markers[0].Witnesses.Count == 0, "nobody was near enough to witness");

        var second = m.Players[2];
        second.Position = cop.Position + new Vec2(0.5, 0);
        Check(!m.Arrest(cop.Id).Ok, "cooldown must block a second arrest");
        Run(m, Rules.ArrestCooldown + 0.1);
        second.Position = cop.Position + new Vec2(0.5, 0);
        Check(m.Arrest(cop.Id).Ok, "arrest should work again after the cooldown");
        return Task.CompletedTask;
    }

    public static Task MeetingTriggers()
    {
        var m = Game();
        var robber = m.Players[2];
        Check(!m.Report(robber.Id).Ok, "nothing to report yet");

        robber.Position = new Vec2(5, 3);
        Check(!m.Huddle(robber.Id).Ok, "huddle only works at the table");
        robber.Position = m.Map.MeetingTable;
        Check(m.Huddle(robber.Id).Ok, "huddle at the table should work");
        Check(m.Phase == Phase.Meeting, "should be in a meeting");
        foreach (var p in m.Players.Where(p => p.Alive)) m.CastVote(p.Id, -1);
        Run(m, Rules.ResultSeconds + 0.1);
        Check(m.Phase == Phase.Playing, "should be back to playing");
        robber.Position = m.Map.MeetingTable;
        Check(!m.Huddle(robber.Id).Ok, "only one huddle per player");

        var cop = m.Players[0];
        cop.ArrestCooldown = 0;
        var victim = m.Players[3];
        victim.Position = new Vec2(3.5, 22.5);
        cop.Position = new Vec2(4.5, 22.5);
        m.Arrest(cop.Id);
        robber.Position = victim.Position + new Vec2(1, 0);
        Check(m.Report(robber.Id).Ok, "reporting next to handcuffs should work");
        Check(m.Meeting?.VictimId == victim.Id && m.Markers.Count == 0, "the meeting should name the victim and clear the handcuffs");
        return Task.CompletedTask;
    }

    static Match InMeeting()
    {
        var m = Game(6);
        var caller = m.Players[1];
        caller.Position = m.Map.MeetingTable;
        m.Huddle(caller.Id);
        return m;
    }

    public static Task Voting()
    {
        // Plurality: 3 votes for P3, 2 skips, 1 for P4 -> P3 is out.
        var m = InMeeting();
        var ids = m.Players.Select(p => p.Id).ToArray();
        m.CastVote(ids[0], ids[2]); m.CastVote(ids[1], ids[2]); m.CastVote(ids[3], ids[2]);
        Check(!m.CastVote(ids[3], ids[1]).Ok, "no voting twice");
        m.CastVote(ids[4], -1); m.CastVote(ids[5], ids[3]);
        Check(m.Phase == Phase.Meeting, "meeting waits for the last voter");
        m.CastVote(ids[2], -1);
        Check(m.Phase == Phase.MeetingResult && m.LastVote!.EjectedId == ids[2], "most votes should be voted out");

        // A tie means nobody leaves.
        m = InMeeting();
        ids = m.Players.Select(p => p.Id).ToArray();
        m.CastVote(ids[0], ids[2]); m.CastVote(ids[1], ids[2]); m.CastVote(ids[2], ids[3]);
        m.CastVote(ids[3], ids[3]); m.CastVote(ids[4], -1); m.CastVote(ids[5], -1);
        Check(m.LastVote!.EjectedId == null, "a tie should eject nobody");

        // When time runs out, missing votes count as skips.
        m = InMeeting();
        ids = m.Players.Select(p => p.Id).ToArray();
        m.CastVote(ids[0], ids[2]);
        Run(m, Rules.MeetingSeconds + 0.1);
        Check(m.Phase == Phase.MeetingResult && m.LastVote!.EjectedId == null, "one vote against five skips ejects nobody");
        return Task.CompletedTask;
    }

    public static Task EjectingCopWins()
    {
        var m = InMeeting();
        int cop = m.Players[0].Id;
        foreach (var p in m.Players) m.CastVote(p.Id, p.Id == cop ? -1 : cop);
        Check(m.LastVote!.EjectedWasCop, "the vote result should reveal the cop");
        Run(m, Rules.ResultSeconds + 0.1);
        Check(m.Phase == Phase.GameOver && m.Outcome!.Winner == Role.Robber, "the crew should win");
        return Task.CompletedTask;
    }

    public static Task TasksWin()
    {
        var m = Game();
        foreach (var t in m.Robbers.SelectMany(p => p.Tasks).Skip(1)) t.Progress = t.Spot.Seconds;
        Run(m, 0.1);
        Check(m.Phase == Phase.Playing, "one task left: not won yet");
        Check(m.TaskProgress > 0.9 && m.TaskProgress < 1, "progress should be almost full");
        var last = m.Robbers.SelectMany(p => p.Tasks).First();
        var owner = m.Robbers.First(p => p.Tasks.Contains(last));
        owner.Position = last.Spot.Position;
        m.SetInput(owner.Id, new PlayerInput { Use = true });
        Run(m, last.Spot.Seconds + 0.2);
        Check(m.Phase == Phase.GameOver && m.Outcome!.Winner == Role.Robber, "the crew should win");
        return Task.CompletedTask;
    }

    public static Task Alarm()
    {
        var m = Game();
        var cop = m.Players[0];
        Check(!m.Sabotage(cop.Id).Ok, "sabotage starts on cooldown");
        Run(m, Rules.FirstSabotageCooldown + 0.1);
        Check(m.Sabotage(cop.Id).Ok, "sabotage should be ready");
        Check(m.AlarmLeft != null, "alarm should be ringing");
        var robber = m.Players[1];
        robber.Position = m.Map.MeetingTable;
        Check(!m.Huddle(robber.Id).Ok, "no meetings while the alarm rings");

        robber.Position = m.Map.AlarmPanel;
        m.SetInput(robber.Id, new PlayerInput { Use = true });
        Run(m, Rules.AlarmFixSeconds + 0.1);
        Check(m.AlarmLeft == null, "holding the panel should fix the alarm");

        m.SetInput(robber.Id, new PlayerInput());
        Run(m, Rules.SabotageCooldown + 0.1);
        Check(m.Sabotage(cop.Id).Ok, "second sabotage");
        Run(m, Rules.AlarmSeconds + 0.1);
        Check(m.Phase == Phase.GameOver && m.Outcome!.Winner == Role.Cop, "the police should arrive and the cop wins");
        return Task.CompletedTask;
    }

    public static Task SecretRoles()
    {
        var m = Game(8);
        var cops = m.Players.Take(2).ToList();
        cops[1].Role = Role.Cop;
        var robberView = Views.For(m, m.Players[3].Id);
        Check(robberView.Players.Where(p => p.Id != m.Players[3].Id).All(p => p.Role == null), "a robber sees someone's role");
        Check(robberView.YourRole == "Robber", "a robber should know their own role");
        var copView = Views.For(m, cops[0].Id);
        Check(copView.Players.First(p => p.Id == cops[1].Id).Role == "Cop", "cops should see each other");
        Check(copView.Players.Where(p => !cops.Any(c => c.Id == p.Id)).All(p => p.Role == null), "cops learn nothing else");

        // Caught players are hidden from the living, but visible to other ghosts.
        cops[0].ArrestCooldown = 0;
        var victim = m.Players[4];
        foreach (var p in m.Players) p.Position = new Vec2(3.5, 22.5);
        victim.Position = new Vec2(30.5, 3.5);
        cops[0].Position = new Vec2(31.5, 3.5);
        Check(m.Arrest(cops[0].Id).Ok, "arrest");
        Check(Views.For(m, m.Players[3].Id).Players.All(p => p.Id != victim.Id), "the living must not see a ghost");
        Check(Views.For(m, victim.Id).Players.Count == m.Players.Count, "a ghost sees everyone");
        Check(JsonSerializer.Serialize(Views.For(m, m.Players[3].Id)).Contains("\"Cop\"") == false, "no 'Cop' anywhere in a robber's data");
        return Task.CompletedTask;
    }

    public static Task GhostsDoTasks()
    {
        var m = Game();
        var ghost = m.Players[1];
        ghost.Caught = true;
        var t = ghost.Tasks[0];
        ghost.Position = t.Spot.Position;
        m.SetInput(ghost.Id, new PlayerInput { Use = true });
        Run(m, t.Spot.Seconds + 0.1);
        Check(t.Done, "a ghost should be able to finish a task");
        return Task.CompletedTask;
    }

    public static Task LeaverBecomesBot()
    {
        var m = Game();
        var p = m.Players[2];
        m.RemovePlayer(p.Id);
        Check(p.IsBot && !p.Connected && m.Players.Contains(p), "the player should stay in the game as a bot");
        Run(m, 5);
        Check(p.Position != m.Map.Spawn, "the bot should be moving");
        m.RemovePlayer(m.HostId!.Value);
        Check(m.HostId == m.Players[1].Id, "host passes to the next human");
        return Task.CompletedTask;
    }

    static Match BotGame(int seed, int bots = 6)
    {
        var m = new Match(seed);
        var host = m.AddPlayer("Host");
        for (int i = 0; i < bots - 1; i++) m.AddBot();
        m.Start(host.Id);
        m.RemovePlayer(host.Id);  // the host leaves too, so it is bots only
        return m;
    }

    public static Task BotGames()
    {
        var wins = new Dictionary<Role, int> { [Role.Cop] = 0, [Role.Robber] = 0 };
        var reasons = new HashSet<string>();
        for (int seed = 1; seed <= 30; seed++)
        {
            var m = BotGame(seed);
            for (int i = 0; i < 20 * 60 * 15 && m.Phase != Phase.GameOver; i++) m.Tick(0.05);
            Check(m.Phase == Phase.GameOver, $"seed {seed}: game did not end within 15 minutes");
            if (m.Outcome != null)
            {
                wins[m.Outcome.Winner]++;
                reasons.Add(m.Outcome.Reason);
            }
        }
        Console.WriteLine($"         30 bot games: crew {wins[Role.Robber]}, cop {wins[Role.Cop]}; endings: {reasons.Count}");
        Check(wins[Role.Cop] > 0 && wins[Role.Robber] > 0, "both sides should be able to win");
        return Task.CompletedTask;
    }

    public static Task Deterministic()
    {
        string Play(int seed)
        {
            var m = BotGame(seed);
            for (int i = 0; i < 20 * 120; i++) m.Tick(0.05);
            return JsonSerializer.Serialize(m.Players.Select(p => new { p.Id, p.Position, p.Caught, p.Ejected, Role = p.Role.ToString() }));
        }
        Check(Play(7) == Play(7), "same seed, different game");
        Check(Play(7) != Play(8), "different seeds should give different games");
        return Task.CompletedTask;
    }

    // ---------------------------------------------------------------- server

    public static async Task ServerEndToEnd()
    {
        var app = VaultServer.Build(new[] { "--urls", "http://127.0.0.1:0", "--Logging:LogLevel:Default=Warning" });
        await app.StartAsync();
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            var ws = new Uri(address.Replace("http", "ws") + "/ws");
            using var http = new HttpClient();
            Check((await http.GetAsync(address + "/health")).IsSuccessStatusCode, "health check");
            Check((await http.GetStringAsync(address + "/")).Contains("WHISPERS"), "the client page should be served");

            using var host = new Client();
            await host.Connect(ws);
            await host.Send(new { t = "create", name = "Host" });
            var welcome = await host.WaitFor("welcome");
            string code = welcome.GetProperty("code").GetString()!;
            Check(code.Length == 4, "room code should have 4 letters");
            Check(welcome.GetProperty("map").GetProperty("rows").GetArrayLength() == GameMap.Height, "map should be sent");

            using var friend = new Client();
            await friend.Connect(ws);
            await friend.Send(new { t = "join", name = "Friend", code = "zzzz" });
            Check((await friend.WaitFor("error")).GetProperty("message").GetString()!.Contains("No room"), "bad code should be refused");
            await friend.Send(new { t = "join", name = "Friend", code = code.ToLowerInvariant() });
            await friend.WaitFor("welcome");

            await friend.Send(new { t = "start" });
            Check((await friend.WaitFor("error")).GetProperty("message").GetString()!.Contains("host"), "only the host can start");
            for (int i = 0; i < 3; i++) await host.Send(new { t = "addBot" });
            await host.Send(new { t = "start" });
            var state = await host.WaitFor("state", s => s.GetProperty("s").GetProperty("phase").GetString() == "Playing");
            var s = state.GetProperty("s");
            Check(s.GetProperty("players").GetArrayLength() == 5, "5 players in the game");
            Check(s.GetProperty("yourRole").GetString() is "Cop" or "Robber", "you should get a role");
            Check(s.GetProperty("tasks").GetArrayLength() == Rules.TasksPerPlayer, "you should get tasks");

            // Walk left for a moment and check the server moved us.
            double startX = Me(s).GetProperty("x").GetDouble();
            for (int i = 0; i < 10; i++)
            {
                await host.Send(new { t = "input", x = -1, y = 0, use = false });
                await Task.Delay(50);
            }
            var moved = await host.WaitFor("state", x => Me(x.GetProperty("s")).GetProperty("x").GetDouble() < startX - 0.5);
            Check(moved.ValueKind == JsonValueKind.Object, "the player should move");

            await host.Send(new { t = "nonsense" });
            Check((await host.WaitFor("error")).GetProperty("message").GetString() == "Unknown command.", "unknown commands are refused");
        }
        finally
        {
            await app.StopAsync();
        }

        static JsonElement Me(JsonElement s)
        {
            int you = s.GetProperty("you").GetInt32();
            return s.GetProperty("players").EnumerateArray().First(p => p.GetProperty("id").GetInt32() == you);
        }
    }

    sealed class Client : IDisposable
    {
        private readonly ClientWebSocket _ws = new();
        public Task Connect(Uri uri) => _ws.ConnectAsync(uri, CancellationToken.None);
        public Task Send(object msg) => _ws.SendAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(msg)), WebSocketMessageType.Text, true, CancellationToken.None);

        public async Task<JsonElement> WaitFor(string type, Func<JsonElement, bool>? match = null)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var buf = new byte[256 * 1024];
            while (true)
            {
                var ms = new MemoryStream();
                WebSocketReceiveResult r;
                do
                {
                    r = await _ws.ReceiveAsync(buf, cts.Token);
                    ms.Write(buf, 0, r.Count);
                } while (!r.EndOfMessage);
                var doc = JsonDocument.Parse(ms.ToArray()).RootElement;
                if (doc.GetProperty("t").GetString() == type && (match == null || match(doc))) return doc;
            }
        }

        public void Dispose() => _ws.Dispose();
    }
}

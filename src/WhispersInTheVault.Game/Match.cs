namespace WhispersInTheVault.Game;

public enum Phase { Lobby, Playing, Meeting, MeetingResult, GameOver }

public readonly record struct CommandResult(bool Ok, string? Error = null)
{
    public static readonly CommandResult Success = new(true);
    public static CommandResult Fail(string error) => new(false, error);
}

public sealed record ChatMessage(int PlayerId, string Text);

public sealed class Meeting
{
    public required int CallerId { get; init; }
    public int? VictimId { get; init; }  // set when a caught robber was reported
    public double TimeLeft { get; set; } = Rules.MeetingSeconds;
    public List<ChatMessage> Chat { get; } = new();
}

public sealed record VoteResult(int? EjectedId, bool EjectedWasCop, IReadOnlyDictionary<int, int> Tally, int Skips);

public sealed record Outcome(Role Winner, string Reason);

/// <summary>
/// One game room: the players, the rules and the state machine
/// Lobby -> Playing <-> Meeting -> MeetingResult ... -> GameOver -> Lobby.
///
/// Everything happens in Tick(dt) and in the command methods; there is no
/// clock or randomness inside except the seeded Random, so a game can be
/// replayed exactly and tested without a server.
/// </summary>
public sealed class Match
{
    private readonly Random _rng;
    private readonly Dictionary<int, BotBrain> _brains = new();
    private int _nextId = 1;
    private double _resultTimer;

    public GameMap Map { get; } = new();
    public List<Player> Players { get; } = new();
    public Phase Phase { get; private set; } = Phase.Lobby;
    public int? HostId { get; private set; }
    public double? AlarmLeft { get; private set; }
    public double AlarmFix { get; private set; }
    public List<CaughtMarker> Markers { get; } = new();
    public Meeting? Meeting { get; private set; }
    public VoteResult? LastVote { get; private set; }
    public Outcome? Outcome { get; private set; }
    public List<string> Events { get; } = new();
    public double Elapsed { get; private set; }

    public Match(int seed = 0) => _rng = new Random(seed);

    public Player? Find(int id) => Players.FirstOrDefault(p => p.Id == id);
    public IEnumerable<Player> Robbers => Players.Where(p => p.Role == Role.Robber);
    public IEnumerable<Player> Cops => Players.Where(p => p.Role == Role.Cop);

    /// <summary>Share of the robbers' tasks that are finished, from 0 to 1.</summary>
    public double TaskProgress
    {
        get
        {
            var tasks = Robbers.SelectMany(p => p.Tasks).ToList();
            return tasks.Count == 0 ? 0 : tasks.Count(t => t.Done) / (double)tasks.Count;
        }
    }

    private void Log(string message)
    {
        Events.Add(message);
        if (Events.Count > 8) Events.RemoveAt(0);
    }

    // ================================ lobby ==================================

    public Player AddPlayer(string name, bool isBot = false)
    {
        if (Phase != Phase.Lobby) throw new InvalidOperationException("The game has already started.");
        if (Players.Count >= Rules.MaxPlayers) throw new InvalidOperationException("The room is full.");
        name = string.IsNullOrWhiteSpace(name) ? "Player" : name.Trim();
        if (name.Length > 16) name = name[..16];

        string color = Rules.Colors.First(c => Players.All(p => p.Color != c));
        var player = new Player { Id = _nextId++, Name = name, Color = color, IsBot = isBot, Position = Map.Spawn };
        Players.Add(player);
        if (isBot) _brains[player.Id] = new BotBrain(_rng.Next());
        else HostId ??= player.Id;
        ArrangeAroundTable();
        return player;
    }

    public Player AddBot()
    {
        string[] names = { "Ava", "Noam", "Lina", "Omar", "Maya", "Yousef", "Tal", "Rana", "Eli", "Sara" };
        string name = names.First(n => Players.All(p => p.Name != "Bot " + n));
        return AddPlayer("Bot " + name, isBot: true);
    }

    /// <summary>A player left. In the lobby they are removed; during a game a bot takes over.</summary>
    public void RemovePlayer(int id)
    {
        var p = Find(id);
        if (p == null) return;
        if (Phase == Phase.Lobby)
        {
            Players.Remove(p);
            _brains.Remove(id);
        }
        else
        {
            p.Connected = false;
            p.IsBot = true;
            p.Input = default;
            _brains[id] = new BotBrain(_rng.Next());
            Log($"{p.Name} left; a bot took over");
        }
        if (HostId == id) HostId = Players.FirstOrDefault(q => !q.IsBot && q.Connected)?.Id;
    }

    public CommandResult Start(int requesterId)
    {
        if (Phase != Phase.Lobby) return CommandResult.Fail("The game has already started.");
        if (requesterId != HostId) return CommandResult.Fail("Only the host can start the game.");
        if (Players.Count < Rules.MinPlayers)
            return CommandResult.Fail($"You need at least {Rules.MinPlayers} players. Add bots to fill the crew.");

        // Pick the cops at random; everyone else is a robber.
        var shuffled = Players.OrderBy(_ => _rng.Next()).ToList();
        int cops = Rules.CopsFor(Players.Count);
        for (int i = 0; i < shuffled.Count; i++) shuffled[i].Role = i < cops ? Role.Cop : Role.Robber;

        foreach (var p in Players)
        {
            p.Tasks.Clear();
            // Cops get tasks too, so they can pretend; theirs just don't count.
            foreach (var spot in Map.Tasks.OrderBy(_ => _rng.Next()).Take(Rules.TasksPerPlayer))
                p.Tasks.Add(new AssignedTask { Spot = spot });
            p.Caught = p.Ejected = p.HuddleUsed = false;
            p.ArrestCooldown = Rules.FirstArrestCooldown;
            p.SabotageCooldown = Rules.FirstSabotageCooldown;
        }
        Markers.Clear();
        Events.Clear();
        AlarmLeft = null;
        AlarmFix = 0;
        Outcome = null;
        LastVote = null;
        Elapsed = 0;
        ArrangeAroundTable();
        Phase = Phase.Playing;
        Log("The heist has begun. One of you is an undercover cop.");
        return CommandResult.Success;
    }

    public CommandResult ReturnToLobby(int requesterId)
    {
        if (Phase != Phase.GameOver) return CommandResult.Fail("The game is not over yet.");
        if (requesterId != HostId) return CommandResult.Fail("Only the host can do that.");
        // Humans who left during the game were replaced by bots; drop them now.
        foreach (var gone in Players.Where(p => !p.Connected).ToList())
        {
            Players.Remove(gone);
            _brains.Remove(gone.Id);
        }
        foreach (var p in Players)
        {
            p.Role = Role.Robber;
            p.Tasks.Clear();
            p.Caught = p.Ejected = false;
        }
        Phase = Phase.Lobby;
        ArrangeAroundTable();
        return CommandResult.Success;
    }

    private void ArrangeAroundTable()
    {
        var alive = Players.Where(p => p.Alive).ToList();
        for (int i = 0; i < alive.Count; i++)
        {
            double a = 2 * Math.PI * i / Math.Max(1, alive.Count);
            alive[i].Position = new Vec2(Map.MeetingTable.X + Math.Cos(a) * 2.4, Map.MeetingTable.Y + Math.Sin(a) * 1.6);
            alive[i].Input = default;
        }
    }

    // =============================== playing ==================================

    public void SetInput(int id, PlayerInput input)
    {
        var p = Find(id);
        if (p != null && !p.IsBot) p.Input = input;
    }

    /// <summary>The nearest robber the cop could arrest right now, if any.</summary>
    public Player? ArrestTarget(Player cop) =>
        Phase != Phase.Playing || cop.Role != Role.Cop || !cop.Alive || cop.ArrestCooldown > 0
            ? null
            : Players.Where(p => p.Role == Role.Robber && p.Alive && p.Position.DistanceTo(cop.Position) <= Rules.ArrestRange)
                     .OrderBy(p => p.Position.DistanceTo(cop.Position))
                     .FirstOrDefault();

    public CommandResult Arrest(int copId)
    {
        var cop = Find(copId);
        if (cop == null || cop.Role != Role.Cop) return CommandResult.Fail("Only the cop can arrest.");
        if (Phase != Phase.Playing || !cop.Alive) return CommandResult.Fail("You can't arrest now.");
        if (cop.ArrestCooldown > 0) return CommandResult.Fail($"Arrest is ready in {Math.Ceiling(cop.ArrestCooldown)} s.");
        var victim = ArrestTarget(cop);
        if (victim == null) return CommandResult.Fail("Nobody is close enough.");

        victim.Caught = true;
        victim.Input = default;
        cop.ArrestCooldown = Rules.ArrestCooldown;
        cop.Position = victim.Position;  // like a tackle: the cop ends up where the robber was
        var witnesses = Players
            .Where(p => p.Alive && p.Id != cop.Id && p.Position.DistanceTo(victim.Position) <= Rules.WitnessRange)
            .Select(p => p.Id).ToList();
        Markers.Add(new CaughtMarker(victim.Id, victim.Position, cop.Id, witnesses));
        CheckWin();
        return CommandResult.Success;
    }

    public CaughtMarker? ReportableMarker(Player p) =>
        Phase != Phase.Playing || !p.Alive || AlarmLeft != null
            ? null
            : Markers.FirstOrDefault(m => m.Position.DistanceTo(p.Position) <= Rules.ReportRange);

    public CommandResult Report(int id)
    {
        var p = Find(id);
        if (p == null) return CommandResult.Fail("Unknown player.");
        if (AlarmLeft != null) return CommandResult.Fail("Fix the alarm first!");
        var marker = ReportableMarker(p);
        if (marker == null) return CommandResult.Fail("There is nothing to report here.");
        StartMeeting(p, marker.VictimId);
        return CommandResult.Success;
    }

    public bool CanHuddle(Player p) =>
        Phase == Phase.Playing && p.Alive && !p.HuddleUsed && AlarmLeft == null &&
        p.Position.DistanceTo(Map.MeetingTable) <= Rules.HuddleRange;

    public CommandResult Huddle(int id)
    {
        var p = Find(id);
        if (p == null) return CommandResult.Fail("Unknown player.");
        if (p.HuddleUsed) return CommandResult.Fail("You already called your huddle.");
        if (!CanHuddle(p)) return CommandResult.Fail("Go to the lobby table to call a huddle.");
        p.HuddleUsed = true;
        StartMeeting(p, null);
        return CommandResult.Success;
    }

    public bool CanSabotage(Player p) =>
        Phase == Phase.Playing && p.Role == Role.Cop && p.Alive && AlarmLeft == null && p.SabotageCooldown <= 0;

    /// <summary>The cop secretly tips off the police. The crew must fix the alarm panel in time.</summary>
    public CommandResult Sabotage(int id)
    {
        var p = Find(id);
        if (p == null || p.Role != Role.Cop) return CommandResult.Fail("Only the cop can do that.");
        if (!CanSabotage(p)) return CommandResult.Fail("You can't tip off the police right now.");
        AlarmLeft = Rules.AlarmSeconds;
        AlarmFix = 0;
        foreach (var c in Cops) c.SabotageCooldown = Rules.SabotageCooldown;
        Log("ALARM! Someone tipped off the police. Fix the panel in the lobby!");
        return CommandResult.Success;
    }

    // =============================== meetings =================================

    private void StartMeeting(Player caller, int? victimId)
    {
        Meeting = new Meeting { CallerId = caller.Id, VictimId = victimId };
        Markers.Clear();
        foreach (var p in Players)
        {
            p.Vote = null;
            p.HasVoted = false;
        }
        ArrangeAroundTable();
        Phase = Phase.Meeting;
        Log(victimId is int v
            ? $"{caller.Name} found {Find(v)!.Name} in handcuffs!"
            : $"{caller.Name} called a huddle.");
    }

    public CommandResult CastVote(int id, int target)
    {
        var p = Find(id);
        if (Phase != Phase.Meeting || p == null) return CommandResult.Fail("There is no vote right now.");
        if (!p.Alive) return CommandResult.Fail("Caught players can't vote.");
        if (p.HasVoted) return CommandResult.Fail("You already voted.");
        if (target != -1 && Find(target) is not { Alive: true })
            return CommandResult.Fail("You can only vote for someone still in the game.");
        p.Vote = target;
        p.HasVoted = true;
        if (Players.Where(q => q.Alive).All(q => q.HasVoted)) EndMeeting();
        return CommandResult.Success;
    }

    public CommandResult Chat(int id, string text)
    {
        var p = Find(id);
        if (Phase != Phase.Meeting || p == null || !p.Alive) return CommandResult.Fail("You can't chat now.");
        text = (text ?? "").Trim();
        if (text.Length == 0) return CommandResult.Fail("Empty message.");
        if (text.Length > Rules.MaxChatLength) text = text[..Rules.MaxChatLength];
        Meeting!.Chat.Add(new ChatMessage(id, text));
        if (Meeting.Chat.Count > 50) Meeting.Chat.RemoveAt(0);
        return CommandResult.Success;
    }

    private void EndMeeting()
    {
        var voters = Players.Where(p => p.Alive).ToList();
        var tally = voters.Where(p => p.Vote is >= 0).GroupBy(p => p.Vote!.Value)
                          .ToDictionary(g => g.Key, g => g.Count());
        int skips = voters.Count(p => p.Vote is -1 or null);

        // The most-voted player is out, unless it's a tie or skipping got as many votes.
        int? ejected = null;
        if (tally.Count > 0)
        {
            int top = tally.Values.Max();
            var leaders = tally.Where(kv => kv.Value == top).ToList();
            if (leaders.Count == 1 && top > skips) ejected = leaders[0].Key;
        }

        bool wasCop = false;
        if (ejected is int e)
        {
            var p = Find(e)!;
            p.Ejected = true;
            wasCop = p.Role == Role.Cop;
            Log(wasCop ? $"{p.Name} was the undercover cop!" : $"{p.Name} was not the cop...");
        }
        else
        {
            Log("Nobody was voted out.");
        }
        LastVote = new VoteResult(ejected, wasCop, tally, skips);
        Meeting = null;
        Phase = Phase.MeetingResult;
        _resultTimer = Rules.ResultSeconds;
    }

    // ================================= ticking ================================

    public void Tick(double dt)
    {
        switch (Phase)
        {
            case Phase.Playing:
                Elapsed += dt;
                foreach (var bot in Players.Where(p => p.IsBot).ToList())
                    if (_brains.TryGetValue(bot.Id, out var brain)) brain.Update(this, bot, dt);
                if (Phase != Phase.Playing) return;  // a bot may have called a meeting
                TickPlaying(dt);
                break;

            case Phase.Meeting:
                foreach (var bot in Players.Where(p => p.IsBot && p.Alive && !p.HasVoted).ToList())
                    if (_brains.TryGetValue(bot.Id, out var brain)) brain.UpdateMeeting(this, bot, dt);
                if (Phase != Phase.Meeting) return;
                Meeting!.TimeLeft -= dt;
                if (Meeting.TimeLeft <= 0) EndMeeting();
                break;

            case Phase.MeetingResult:
                _resultTimer -= dt;
                if (_resultTimer <= 0)
                {
                    foreach (var c in Cops) c.ArrestCooldown = Math.Max(c.ArrestCooldown, Rules.FirstArrestCooldown);
                    Phase = Phase.Playing;
                    CheckWin();
                }
                break;
        }
    }

    private void TickPlaying(double dt)
    {
        bool fixing = false;
        foreach (var p in Players)
        {
            p.ArrestCooldown = Math.Max(0, p.ArrestCooldown - dt);
            p.SabotageCooldown = Math.Max(0, p.SabotageCooldown - dt);
            Move(p, dt);

            if (!p.Input.Use) continue;
            if (AlarmLeft != null && p.Alive && p.Position.DistanceTo(Map.AlarmPanel) <= Rules.UseRange)
            {
                fixing = true;
                continue;
            }
            var task = p.Tasks.FirstOrDefault(t => !t.Done && t.Spot.Position.DistanceTo(p.Position) <= Rules.UseRange);
            if (task != null)
            {
                // No announcement when a task is done: it would give the cop away,
                // because the cop's fake tasks never count.
                task.Progress = Math.Min(task.Spot.Seconds, task.Progress + dt);
            }
        }

        if (AlarmLeft != null)
        {
            // Fixing needs someone holding the panel continuously.
            AlarmFix = fixing ? AlarmFix + dt : 0;
            AlarmLeft -= dt;
            if (AlarmFix >= Rules.AlarmFixSeconds)
            {
                AlarmLeft = null;
                AlarmFix = 0;
                Log("The alarm was switched off. Phew.");
            }
            else if (AlarmLeft <= 0)
            {
                AlarmLeft = 0;
                Finish(Role.Cop, "The police arrived before the alarm was fixed.");
                return;
            }
        }
        CheckWin();
    }

    private void Move(Player p, double dt)
    {
        var dir = p.Input.Move.Normalized();
        if (dir.Length == 0) return;
        double step = Rules.Speed * dt;
        // Move along each axis separately so players slide along walls.
        p.Position = Advance(p.Position, new Vec2(dir.X * step, 0));
        p.Position = Advance(p.Position, new Vec2(0, dir.Y * step));
    }

    /// <summary>Moves as far as possible along `delta`, stopping right at a wall.</summary>
    private Vec2 Advance(Vec2 from, Vec2 delta)
    {
        if (delta.Length == 0) return from;
        if (Map.Fits(from + delta, Rules.PlayerRadius)) return from + delta;
        double lo = 0, hi = 1;  // binary search for the largest fraction that fits
        for (int i = 0; i < 10; i++)
        {
            double mid = (lo + hi) / 2;
            if (Map.Fits(from + delta * mid, Rules.PlayerRadius)) lo = mid;
            else hi = mid;
        }
        return from + delta * lo;
    }

    private void CheckWin()
    {
        if (Phase is Phase.GameOver or Phase.Lobby) return;
        int robbers = Robbers.Count(p => p.Alive), cops = Cops.Count(p => p.Alive);
        if (cops == 0) Finish(Role.Robber, "The crew unmasked the undercover cop.");
        else if (TaskProgress >= 1) Finish(Role.Robber, "The crew finished the heist and got away.");
        else if (cops >= robbers) Finish(Role.Cop, "The cop arrested enough of the crew.");
    }

    private void Finish(Role winner, string reason)
    {
        Outcome = new Outcome(winner, reason);
        Phase = Phase.GameOver;
        Meeting = null;
        AlarmLeft = null;
        Log(reason);
    }
}

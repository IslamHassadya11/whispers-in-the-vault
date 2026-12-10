namespace WhispersInTheVault.Game;

public enum Phase { Lobby, Playing, Meeting, MeetingResult, GameOver }

public readonly record struct CommandResult(bool Ok, string? Error = null)
{
    public static readonly CommandResult Success = new(true);
    public static CommandResult Fail(string error) => new(false, error);
}

public sealed record ChatMessage(int PlayerId, string Text);

/// <summary>An answer to the meeting's interrogation question, and what the cameras say about it.</summary>
public sealed class Alibi
{
    public required string TrueRoom { get; init; }
    public string? Answer { get; set; }
    public string? Check { get; set; }  // "confirmed", "contradicted", "wiped" or null (not checked)
}

public sealed class Meeting
{
    public required int CallerId { get; init; }
    public int? VictimId { get; init; }  // set when cuffs were reported
    public string? CrimeRoom { get; init; }
    public double TimeLeft { get; set; } = Rules.MeetingSeconds;
    public List<ChatMessage> Chat { get; } = new();
    public Dictionary<int, Alibi> Alibis { get; } = new();
    public List<string> Rumors { get; } = new();
    public HashSet<int> RumorSent { get; } = new();
}

public sealed record VoteResult(int? EjectedId, bool EjectedWasCop, IReadOnlyDictionary<int, int> Tally, int Skips);

/// <summary>Who won. For robbers in Rival Crews, Team says which crew (null: every robber).</summary>
public sealed record Outcome(Role Winner, string Reason, int? Team = null);

/// <summary>
/// One game room: the players, the rules and the state machine
/// Lobby -> Playing <-> Meeting -> MeetingResult ... -> GameOver -> Lobby.
///
/// Everything happens in Tick(dt) and in the command methods; there is no
/// clock or randomness inside except the seeded Random, so a game can be
/// replayed exactly and tested without a server. The rules are split over
/// several files: Heist (tasks, vault, gold, getaway), Police (the cop's
/// abilities) and Evidence (cameras, fingerprints, interrogation, rumors).
/// </summary>
public sealed partial class Match
{
    private readonly Random _rng;
    private readonly Dictionary<int, BotBrain> _brains = new();
    private int _nextId = 1;
    private int _inboxSeq;
    private double _resultTimer;

    public GameMap Map { get; } = new();
    public List<Player> Players { get; } = new();
    public Phase Phase { get; private set; } = Phase.Lobby;
    public int? HostId { get; private set; }
    public bool RivalCrews { get; private set; }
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
    public int Crews => RivalCrews ? 2 : 1;
    public IEnumerable<Player> CrewOf(int team) => Robbers.Where(p => p.Team == team);

    private void Log(string message)
    {
        Events.Add(message);
        if (Events.Count > 8) Events.RemoveAt(0);
    }

    /// <summary>Sends a private message that only this player sees.</summary>
    public void Tell(Player p, string text)
    {
        p.Inbox.Add(new InboxMessage(++_inboxSeq, text));
        if (p.Inbox.Count > 6) p.Inbox.RemoveAt(0);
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

    public CommandResult SetRivalCrews(int requesterId, bool on)
    {
        if (Phase != Phase.Lobby) return CommandResult.Fail("Change the mode in the lobby.");
        if (requesterId != HostId) return CommandResult.Fail("Only the host can change the mode.");
        RivalCrews = on;
        return CommandResult.Success;
    }

    public CommandResult Start(int requesterId)
    {
        if (Phase != Phase.Lobby) return CommandResult.Fail("The game has already started.");
        if (requesterId != HostId) return CommandResult.Fail("Only the host can start the game.");
        int min = RivalCrews ? Rules.MinRivalPlayers : Rules.MinPlayers;
        if (Players.Count < min)
            return CommandResult.Fail($"You need at least {min} players{(RivalCrews ? " for Rival Crews" : "")}. Add bots to fill the crew.");

        // Pick the cops at random; everyone else is a robber. In Rival Crews each crew gets one hidden cop.
        var shuffled = Players.OrderBy(_ => _rng.Next()).ToList();
        int cops = Rules.CopsFor(Players.Count, RivalCrews);
        ArrestCooldown = Rules.ArrestCooldownByPlayers[Players.Count];
        for (int i = 0; i < shuffled.Count; i++)
        {
            shuffled[i].Role = i < cops ? Role.Cop : Role.Robber;
            shuffled[i].Team = RivalCrews ? i % 2 : 0;
        }

        foreach (var p in Players)
        {
            p.Tasks.Clear();
            // Cops get tasks too, so they can pretend; theirs just don't count.
            foreach (var spot in Map.Tasks.OrderBy(_ => _rng.Next()).Take(Rules.TasksPerPlayer))
                p.Tasks.Add(new AssignedTask { Spot = spot });
            p.Caught = p.Ejected = p.Escaped = p.HuddleUsed = p.Carrying = false;
            p.DetainLeft = p.RescueProgress = p.HandProgress = p.DisguiseLeft = 0;
            p.DisguiseAs = null;
            p.HandTarget = p.CurrentDoor = null;
            p.Scanned.Clear();
            p.Inbox.Clear();
            p.ArrestCooldown = Rules.FirstArrestCooldown;
            p.SabotageCooldown = Rules.FirstSabotageCooldown;
            p.SwipeCooldown = p.PlantCooldown = 0;
            p.DisguiseCooldown = p.PowerCutCooldown = p.LockCooldown = p.WipeCooldown = Rules.FirstSabotageCooldown;
            p.RadioCooldown = Rules.RadioCooldown / 2;
        }
        Markers.Clear();
        Events.Clear();
        ResetHeist();
        ResetPolice();
        ResetEvidence();
        AlarmLeft = null;
        AlarmFix = 0;
        Outcome = null;
        LastVote = null;
        Elapsed = 0;
        ArrangeAroundTable();
        Phase = Phase.Playing;
        Log(RivalCrews
            ? "Two crews, one bank. Each crew has an undercover cop."
            : "The heist has begun. One of you is an undercover cop.");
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
            p.Team = 0;
            p.Tasks.Clear();
            p.Caught = p.Ejected = p.Escaped = p.Carrying = false;
            p.DisguiseAs = null;
        }
        ResetPolice();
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

    public void SetInput(int id, PlayerInput input)
    {
        var p = Find(id);
        if (p != null && !p.IsBot) p.Input = input;
    }

    // =============================== meetings =================================

    public CaughtMarker? ReportableMarker(Player p) =>
        Phase != Phase.Playing || !p.Alive || AlarmLeft != null || Getaway != null
            ? null
            : Markers.FirstOrDefault(m => m.Position.DistanceTo(p.Position) <= Rules.ReportRange && !(Find(m.VictimId)?.Id == p.Id));

    public CommandResult Report(int id)
    {
        var p = Find(id);
        if (p == null) return CommandResult.Fail("Unknown player.");
        if (AlarmLeft != null) return CommandResult.Fail("Fix the alarm first!");
        var marker = ReportableMarker(p);
        if (marker == null) return CommandResult.Fail("There is nothing to report here.");
        StartMeeting(p, marker);
        return CommandResult.Success;
    }

    public bool CanHuddle(Player p) =>
        Phase == Phase.Playing && p.Alive && !p.HuddleUsed && AlarmLeft == null && Getaway == null &&
        p.Position.DistanceTo(Map.MeetingTable) <= Rules.HuddleRange;

    public CommandResult Huddle(int id)
    {
        var p = Find(id);
        if (p == null) return CommandResult.Fail("Unknown player.");
        if (p.HuddleUsed) return CommandResult.Fail("You already rang the bell.");
        if (!CanHuddle(p)) return CommandResult.Fail("Go to the lobby table to call a huddle.");
        p.HuddleUsed = true;
        StartMeeting(p, null);
        return CommandResult.Success;
    }

    private void StartMeeting(Player caller, CaughtMarker? marker)
    {
        Meeting = new Meeting
        {
            CallerId = caller.Id,
            VictimId = marker?.VictimId,
            CrimeRoom = marker != null ? Map.RoomAt(marker.Position) : null,
        };
        // Robbers still in cuffs are taken away; nobody can rescue them now.
        foreach (var p in Players.Where(p => p.Detained))
        {
            p.DetainLeft = 0;
            p.RescueProgress = 0;
        }
        Markers.Clear();
        ClearHazards();
        foreach (var p in Players)
        {
            p.Vote = null;
            p.HasVoted = false;
            p.DisguiseAs = null;
            p.DisguiseLeft = 0;
            p.HandProgress = 0;
        }
        PrepareInterrogation(Meeting);
        ArrangeAroundTable();
        Phase = Phase.Meeting;
        Log(marker != null
            ? $"{caller.Name} found {Find(marker.VictimId)!.Name} in handcuffs!"
            : $"{caller.Name} rang the bell.");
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
            p.Carrying = false;
            wasCop = p.Role == Role.Cop;
            Log(wasCop ? $"{p.Name} was an undercover cop!" : $"{p.Name} was not a cop...");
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
                    if (Phase == Phase.Playing && _brains.TryGetValue(bot.Id, out var brain)) brain.Update(this, bot, dt);
                if (Phase != Phase.Playing) return;  // a bot may have called a meeting
                TickPlaying(dt);
                break;

            case Phase.Meeting:
                foreach (var bot in Players.Where(p => p.IsBot && p.Alive).ToList())
                    if (Phase == Phase.Meeting && _brains.TryGetValue(bot.Id, out var brain)) brain.UpdateMeeting(this, bot, dt);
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
        foreach (var p in Players)
        {
            p.ArrestCooldown = Math.Max(0, p.ArrestCooldown - dt);
            p.SabotageCooldown = Math.Max(0, p.SabotageCooldown - dt);
            p.SwipeCooldown = Math.Max(0, p.SwipeCooldown - dt);
            p.DisguiseCooldown = Math.Max(0, p.DisguiseCooldown - dt);
            p.PowerCutCooldown = Math.Max(0, p.PowerCutCooldown - dt);
            p.LockCooldown = Math.Max(0, p.LockCooldown - dt);
            p.RadioCooldown = Math.Max(0, p.RadioCooldown - dt);
            p.PlantCooldown = Math.Max(0, p.PlantCooldown - dt);
            p.WipeCooldown = Math.Max(0, p.WipeCooldown - dt);
            if (!p.Detained && !p.Escaped) Move(p, dt);
        }
        TickDetentions(dt);
        TickUse(dt);
        TickPolice(dt);
        if (Phase != Phase.Playing) return;
        TickEvidence(dt);
        TickAlarm(dt);
        if (Phase != Phase.Playing) return;
        TickGetaway(dt);
        CheckWin();
    }

    private void TickAlarm(double dt)
    {
        if (AlarmLeft == null) return;
        bool fixing = Players.Any(p => p.Alive && !p.Detained && p.Input.Use &&
                                       p.Position.DistanceTo(Map.AlarmPanel) <= Rules.UseRange);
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
        }
    }

    private void Move(Player p, double dt)
    {
        var dir = p.Input.Move.Normalized();
        if (dir.Length == 0) return;
        double step = Rules.Speed * (p.Carrying ? Rules.CarrySpeed : 1) * dt;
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
        int robbers = Robbers.Count(p => p.InPlay), cops = Cops.Count(p => p.Alive);
        if (cops == 0) Finish(Role.Robber, "The crew unmasked the undercover cop" + (Cops.Count() > 1 ? "s." : "."));
        else if (PoliceStash >= Rules.StashTarget) Finish(Role.Cop, "The cop quietly stashed away the gold.");
        else if (cops >= robbers) Finish(Role.Cop, "The police arrested enough of the crew.");
    }

    private void Finish(Role winner, string reason, int? team = null)
    {
        Outcome = new Outcome(winner, reason, team);
        Phase = Phase.GameOver;
        Meeting = null;
        AlarmLeft = null;
        Log(reason);
    }
}

namespace WhispersInTheVault.Game;

/// <summary>Where one player was at one moment, as the cameras saw it.</summary>
public sealed record Sighting(int PlayerId, int ShownAs, Vec2 Position, string Room);

public sealed class CameraFrame
{
    public required double Time { get; init; }
    public required IReadOnlyList<Sighting> Sightings { get; init; }
    public bool Wiped { get; set; }
}

public sealed record DoorEntry(double Time, string Door, int ShownAs);

public sealed record CctvSighting(int Id, string Name, string Color, double X, double Y);
public sealed record CctvFrame(double Ago, bool Wiped, IReadOnlyList<CctvSighting> Players);
public sealed record DoorLogLine(double Ago, string Door, string Name, string Color);

/// <summary>
/// Evidence: the security cameras' 30-second memory, the door log, fingerprints
/// on handcuffs, the interrogation question and rumors at meetings.
/// Cameras record what people looked like, so a disguise fools them too.
/// </summary>
public sealed partial class Match
{
    private readonly List<CameraFrame> _frames = new();
    private readonly List<DoorEntry> _doorLog = new();
    private double _sinceFrame;

    public IReadOnlyList<CameraFrame> Frames => _frames;
    /// <summary>How often the cameras check an alibi. Tests set it to 1 to make checks certain.</summary>
    public double FactCheckChance { get; set; } = Rules.FactCheckChance;
    public static readonly string[] AlibiRooms =
        { "Security", "Manager's Office", "Vault", "Lobby", "Server Room", "Locker Room", "Garage", "Hallway" };

    private void ResetEvidence()
    {
        _frames.Clear();
        _doorLog.Clear();
        _sinceFrame = Rules.HistoryInterval;
    }

    private void TickEvidence(double dt)
    {
        foreach (var p in Players)
        {
            string? door = p.Alive && !p.Escaped ? Map.DoorAt(p.Position)?.Name : null;
            if (door != null && door != p.CurrentDoor)
            {
                _doorLog.Add(new DoorEntry(Elapsed, door, ShownAs(p).Id));
                if (_doorLog.Count > 60) _doorLog.RemoveAt(0);
            }
            p.CurrentDoor = door;
        }

        _sinceFrame += dt;
        if (_sinceFrame < Rules.HistoryInterval) return;
        _sinceFrame = 0;
        _frames.Add(new CameraFrame
        {
            Time = Elapsed,
            Sightings = Players.Where(p => p.Alive && !p.Escaped)
                               .Select(p => new Sighting(p.Id, ShownAs(p).Id, p.Position, Map.RoomAt(p.Position))).ToList(),
        });
        _frames.RemoveAll(f => f.Time < Elapsed - Rules.HistorySeconds - 1);
    }

    /// <summary>The camera frame closest to `secondsAgo`, or null if the game is younger than that.</summary>
    public CameraFrame? FrameAt(double secondsAgo)
    {
        double t = Elapsed - secondsAgo;
        if (_frames.Count == 0 || t < _frames[0].Time - Rules.HistoryInterval) return null;
        return _frames.MinBy(f => Math.Abs(f.Time - t));
    }

    private bool Near(Player p, Vec2 spot) => p.Position.DistanceTo(spot) <= Rules.UseRange;

    // ----------------------------- security room ------------------------------

    public bool AtCctv(Player p) => Phase == Phase.Playing && p.Alive && Near(p, Map.CctvConsole);
    public bool AtDoorLog(Player p) => Phase == Phase.Playing && p.Alive && Near(p, Map.DoorLogConsole);

    /// <summary>Replays the last 30 seconds of camera footage, one frame per second.</summary>
    public CommandResult Cctv(int id, out IReadOnlyList<CctvFrame> footage)
    {
        footage = Array.Empty<CctvFrame>();
        var p = Find(id);
        if (p == null || !AtCctv(p)) return CommandResult.Fail("Go to the camera screens in Security.");
        var list = new List<CctvFrame>();
        double lastAgo = double.MaxValue;
        foreach (var f in _frames)
        {
            double ago = Math.Round(Elapsed - f.Time);
            if (ago > Rules.HistorySeconds || ago >= lastAgo) continue;
            lastAgo = ago;
            list.Add(new CctvFrame(ago, f.Wiped, f.Wiped ? Array.Empty<CctvSighting>() : f.Sightings.Select(s =>
            {
                var shown = Find(s.ShownAs)!;
                return new CctvSighting(shown.Id, shown.Name, shown.Color, Math.Round(s.Position.X, 2), Math.Round(s.Position.Y, 2));
            }).ToList()));
        }
        footage = list;
        return CommandResult.Success;
    }

    /// <summary>Who walked through which door in the last 30 seconds.</summary>
    public CommandResult DoorLog(int id, out IReadOnlyList<DoorLogLine> lines)
    {
        lines = Array.Empty<DoorLogLine>();
        var p = Find(id);
        if (p == null || !AtDoorLog(p)) return CommandResult.Fail("Go to the door log terminal in Security.");
        lines = _doorLog.Where(e => Elapsed - e.Time <= Rules.HistorySeconds).Reverse().Select(e =>
        {
            var shown = Find(e.ShownAs)!;
            return new DoorLogLine(Math.Round(Elapsed - e.Time), e.Door, shown.Name, shown.Color);
        }).ToList();
        return CommandResult.Success;
    }

    /// <summary>The cop erases the tapes: all footage so far and the door log are gone.</summary>
    public CommandResult Wipe(int copId)
    {
        var cop = Find(copId);
        if (!CopReady(cop, out var fail)) return fail;
        if (cop!.WipeCooldown > 0) return Cooling(cop.WipeCooldown, "Wipe");
        if (!Near(cop, Map.CctvConsole) && !Near(cop, Map.DoorLogConsole))
            return CommandResult.Fail("Go to the security screens to wipe the tapes.");
        foreach (var f in _frames) f.Wiped = true;
        _doorLog.Clear();
        cop.WipeCooldown = Rules.WipeCooldown;
        Tell(cop, "Tapes wiped.");
        return CommandResult.Success;
    }

    // ------------------------------ fingerprints ------------------------------

    public CaughtMarker? ScanTarget(Player p) =>
        Phase != Phase.Playing || !p.Alive
            ? null
            : Markers.FirstOrDefault(m => m.VictimId != p.Id && !p.Scanned.Contains(m.VictimId) &&
                                          m.Position.DistanceTo(p.Position) <= Rules.ReportRange);

    /// <summary>Dusts a pair of handcuffs. You learn the color family of whoever left prints on them.</summary>
    public CommandResult Scan(int id)
    {
        var p = Find(id);
        if (p == null) return CommandResult.Fail("Unknown player.");
        var marker = ScanTarget(p);
        if (marker == null) return CommandResult.Fail("There are no handcuffs here to dust.");
        p.Scanned.Add(marker.VictimId);
        var victim = Find(marker.VictimId)!;
        if (marker.PrintsOf is int who && Find(who) is { } owner)
            Tell(p, $"Prints on {victim.Name}'s cuffs: someone {Rules.ColorFamily(owner.Color)}.");
        else
            Tell(p, $"No prints on {victim.Name}'s cuffs. That was a police raid.");
        return CommandResult.Success;
    }

    // ---------------------------- meeting evidence -----------------------------

    /// <summary>Asks everyone "where were you 15 seconds ago?" and hands out rumors from the cameras.</summary>
    private void PrepareInterrogation(Meeting meeting)
    {
        var then = FrameAt(Rules.AlibiSecondsAgo);
        foreach (var p in Players.Where(p => p.Alive))
        {
            var seen = then?.Sightings.FirstOrDefault(s => s.PlayerId == p.Id);
            meeting.Alibis[p.Id] = new Alibi { TrueRoom = seen?.Room ?? Map.RoomAt(p.Position) };
        }

        // Two true rumors from the tapes: what people looked like 20 seconds ago.
        var old = FrameAt(Rules.RumorSecondsAgo);
        if (old != null && !old.Wiped)
            foreach (var s in old.Sightings.Where(s => Find(s.PlayerId)!.Alive).OrderBy(_ => _rng.Next()).Take(2))
                meeting.Rumors.Add(RumorText(Find(s.ShownAs)!.Name, s.Room));
    }

    private static string RumorText(string name, string room) =>
        room == "Hallway" ? $"Someone saw {name} walking the hallway 20 seconds ago."
                          : $"Someone saw {name} in the {room} 20 seconds ago.";

    /// <summary>A player answers the interrogation question. The cameras may check the answer.</summary>
    public CommandResult AnswerAlibi(int id, string room)
    {
        if (Phase != Phase.Meeting || Meeting == null) return CommandResult.Fail("There is no interrogation now.");
        if (!Meeting.Alibis.TryGetValue(id, out var alibi)) return CommandResult.Fail("You can't answer.");
        if (alibi.Answer != null) return CommandResult.Fail("You already answered.");
        if (!AlibiRooms.Contains(room)) return CommandResult.Fail("Pick a room.");
        alibi.Answer = room;

        if (_rng.NextDouble() >= FactCheckChance) { alibi.Check = "unchecked"; return CommandResult.Success; }
        var frame = FrameAt(Rules.AlibiSecondsAgo);
        if (frame == null) alibi.Check = "unchecked";
        else if (frame.Wiped) alibi.Check = "wiped";
        else
        {
            // The camera looks for someone who *looked like* this player.
            var looks = frame.Sightings.Where(s => s.ShownAs == id).ToList();
            alibi.Check = looks.Count == 0 ? "missing"
                        : looks.Any(s => s.Room == room) ? "confirmed" : "contradicted";
        }
        return CommandResult.Success;
    }

    /// <summary>The cop whispers one made-up rumor into the meeting. It looks exactly like the real ones.</summary>
    public CommandResult FakeRumor(int copId, int targetId, string room)
    {
        var cop = Find(copId);
        if (cop == null || cop.Role != Role.Cop || !cop.Alive) return CommandResult.Fail("Only the cop can do that.");
        if (Phase != Phase.Meeting || Meeting == null) return CommandResult.Fail("Rumors only spread during meetings.");
        if (!Meeting.RumorSent.Add(copId)) return CommandResult.Fail("You already spread a rumor this meeting.");
        var target = Find(targetId);
        if (target == null || !target.Alive || !AlibiRooms.Contains(room))
        {
            Meeting.RumorSent.Remove(copId);
            return CommandResult.Fail("Pick a player and a room.");
        }
        Meeting.Rumors.Insert(_rng.Next(Meeting.Rumors.Count + 1), RumorText(target.Name, room));
        return CommandResult.Success;
    }
}

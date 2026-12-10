namespace WhispersInTheVault.Game;

public sealed record PendingRaid(string Room, int CopId)
{
    public double Left { get; set; } = Rules.RaidDelay;
}

/// <summary>The undercover cop's tricks: arrests, the alarm, disguises, power cuts, door locks, radio raids and gold swiping.</summary>
public sealed partial class Match
{
    private readonly Dictionary<string, double> _dark = new();
    private readonly List<(Door Door, double Left)> _locked = new();
    private readonly List<PendingRaid> _raids = new();

    public int PoliceStash { get; private set; }
    /// <summary>Seconds between one cop's arrests in this game (it depends on how many started).</summary>
    public double ArrestCooldown { get; private set; } = Rules.ArrestCooldownByPlayers[6];
    public IReadOnlyDictionary<string, double> DarkRooms => _dark;
    public IEnumerable<Door> LockedDoors => _locked.Select(l => l.Door);
    public (string Room, double Age)? LastRaid { get; private set; }

    private void ResetPolice()
    {
        PoliceStash = 0;
        LastRaid = null;
        ClearHazards();
    }

    /// <summary>Lights back on, doors open, radio calls cancelled. Happens at every meeting.</summary>
    private void ClearHazards()
    {
        foreach (var (door, _) in _locked) Map.SetLocked(door, false);
        _locked.Clear();
        _dark.Clear();
        _raids.Clear();
    }

    /// <summary>The player this one appears to be: a disguised cop looks like someone else.</summary>
    public Player ShownAs(Player p) => p.DisguiseAs is int d && Find(d) is { } other ? other : p;

    public bool IsDark(Vec2 p) => _dark.ContainsKey(Map.RoomAt(p));

    /// <summary>Can `viewer` see `target`? In a dark room you only see as far as your flashlight.</summary>
    public bool CanSee(Player viewer, Player target)
    {
        if (viewer.Role == Role.Cop || viewer.Id == target.Id) return true;  // the cop knows the dark
        if (!IsDark(viewer.Position) && !IsDark(target.Position)) return true;
        return viewer.Position.DistanceTo(target.Position) <= Rules.FlashlightRange;
    }

    private bool CopReady(Player? cop, out CommandResult fail)
    {
        fail = CommandResult.Success;
        if (cop == null || cop.Role != Role.Cop) fail = CommandResult.Fail("Only the cop can do that.");
        else if (Phase != Phase.Playing || !cop.Alive) fail = CommandResult.Fail("You can't do that now.");
        return fail.Ok;
    }

    private static CommandResult Cooling(double left, string what) =>
        CommandResult.Fail($"{what} is ready in {Math.Ceiling(left)} s.");

    // ---------------------------------- arrest ----------------------------------

    /// <summary>The nearest robber the cop could arrest right now, if any.</summary>
    public Player? ArrestTarget(Player cop) =>
        Phase != Phase.Playing || cop.Role != Role.Cop || !cop.Alive || cop.ArrestCooldown > 0
            ? null
            : Players.Where(p => p.Role == Role.Robber && p.Alive && !p.Escaped &&
                                 p.Position.DistanceTo(cop.Position) <= Rules.ArrestRange)
                     .OrderBy(p => p.Position.DistanceTo(cop.Position))
                     .FirstOrDefault();

    public CommandResult Arrest(int copId)
    {
        var cop = Find(copId);
        if (!CopReady(cop, out var fail)) return fail;
        if (cop!.ArrestCooldown > 0) return Cooling(cop.ArrestCooldown, "Arrest");
        var victim = ArrestTarget(cop);
        if (victim == null) return CommandResult.Fail("Nobody is close enough.");

        cop.ArrestCooldown = ArrestCooldown;
        cop.Position = victim.Position;  // like a tackle: the cop ends up where the robber was
        int seenAs = ShownAs(cop).Id;
        var witnesses = Players
            .Where(p => p.Alive && p.Id != cop.Id && p.Id != victim.Id && !p.Escaped &&
                        p.Position.DistanceTo(victim.Position) <= Rules.WitnessRange && CanSee(p, cop))
            .Select(p => (p.Id, seenAs)).ToList();
        Cuff(victim, new CaughtMarker
        {
            VictimId = victim.Id, Position = victim.Position, CopId = cop.Id,
            Witnesses = witnesses, PrintsOf = cop.Id,
        });
        CheckWin();
        return CommandResult.Success;
    }

    private void Cuff(Player victim, CaughtMarker marker)
    {
        victim.Caught = true;
        victim.DetainLeft = Rules.DetainSeconds;
        victim.RescueProgress = 0;
        victim.Carrying = false;  // a dropped bag rolls back to the pile
        victim.Input = default;
        Markers.Add(marker);
    }

    // ---------------------------------- alarm -----------------------------------

    public bool CanSabotage(Player p) =>
        Phase == Phase.Playing && p.Role == Role.Cop && p.Alive && AlarmLeft == null && Getaway == null && p.SabotageCooldown <= 0;

    /// <summary>The cop secretly tips off the police. The crew must fix the alarm panel in time.</summary>
    public CommandResult Sabotage(int id)
    {
        var p = Find(id);
        if (!CopReady(p, out var fail)) return fail;
        if (!CanSabotage(p!)) return CommandResult.Fail("You can't tip off the police right now.");
        AlarmLeft = Rules.AlarmSeconds;
        AlarmFix = 0;
        foreach (var c in Cops) c.SabotageCooldown = Rules.SabotageCooldown;
        Log("ALARM! Someone tipped off the police. Fix the panel in the lobby!");
        return CommandResult.Success;
    }

    // ---------------------------------- swipe -----------------------------------

    public Player? SwipeTarget(Player cop) =>
        cop.Role != Role.Cop || !cop.Alive || cop.Carrying || cop.SwipeCooldown > 0 || Phase != Phase.Playing
            ? null
            : Players.Where(p => p.Id != cop.Id && p.Carrying && p.Alive && p.Position.DistanceTo(cop.Position) <= Rules.ArrestRange)
                     .OrderBy(p => p.Position.DistanceTo(cop.Position)).FirstOrDefault();

    /// <summary>The cop lifts a bag of gold off a robber, to take it to the police stash.</summary>
    public CommandResult Swipe(int copId)
    {
        var cop = Find(copId);
        if (!CopReady(cop, out var fail)) return fail;
        if (cop!.SwipeCooldown > 0) return Cooling(cop.SwipeCooldown, "Swipe");
        var victim = SwipeTarget(cop);
        if (victim == null) return CommandResult.Fail("Nobody near you is carrying gold.");
        victim.Carrying = false;
        victim.HandTarget = null;
        cop.Carrying = true;
        cop.SwipeCooldown = Rules.SwipeCooldown;
        Tell(victim, "Someone swiped your bag of gold!");
        return CommandResult.Success;
    }

    // --------------------------------- disguise ---------------------------------

    public Player? DisguiseTarget(Player cop) =>
        Players.Where(p => p.Id != cop.Id && p.Alive && !p.Escaped && p.Position.DistanceTo(cop.Position) <= Rules.DisguiseRange)
               .OrderBy(p => p.Position.DistanceTo(cop.Position)).FirstOrDefault();

    /// <summary>For a few seconds the cop looks exactly like the nearest player: same name, same color.</summary>
    public CommandResult Disguise(int copId)
    {
        var cop = Find(copId);
        if (!CopReady(cop, out var fail)) return fail;
        if (cop!.DisguiseCooldown > 0) return Cooling(cop.DisguiseCooldown, "Disguise");
        var target = DisguiseTarget(cop);
        if (target == null) return CommandResult.Fail("Get close to someone to copy their look.");
        cop.DisguiseAs = target.Id;
        cop.DisguiseLeft = Rules.DisguiseSeconds;
        cop.DisguiseCooldown = Rules.DisguiseCooldown;
        Tell(cop, $"You look like {target.Name} for {Rules.DisguiseSeconds:0} seconds.");
        return CommandResult.Success;
    }

    // -------------------------------- power cut ---------------------------------

    public CommandResult PowerCut(int copId)
    {
        var cop = Find(copId);
        if (!CopReady(cop, out var fail)) return fail;
        if (cop!.PowerCutCooldown > 0) return Cooling(cop.PowerCutCooldown, "Power cut");
        string room = Map.RoomAt(cop.Position);
        if (room == "Hallway") return CommandResult.Fail("Stand inside a room to cut its lights.");
        _dark[room] = Rules.PowerCutSeconds;
        foreach (var c in Cops) c.PowerCutCooldown = Rules.PowerCutCooldown;
        Log($"The lights went out in the {room}!");
        return CommandResult.Success;
    }

    // -------------------------------- door lock ---------------------------------

    public Door? LockTarget(Player cop) =>
        Map.Doors.Where(d => d.Center.DistanceTo(cop.Position) <= Rules.LockRange && _locked.All(l => l.Door != d))
                 .OrderBy(d => d.Center.DistanceTo(cop.Position)).FirstOrDefault();

    public CommandResult Lock(int copId)
    {
        var cop = Find(copId);
        if (!CopReady(cop, out var fail)) return fail;
        if (cop!.LockCooldown > 0) return Cooling(cop.LockCooldown, "Lock");
        var door = LockTarget(cop);
        if (door == null) return CommandResult.Fail("Stand next to a door to lock it.");
        Map.SetLocked(door, true);
        // Never shut a door on someone standing in it.
        if (Players.Any(p => !Map.Fits(p.Position, Rules.PlayerRadius)))
        {
            Map.SetLocked(door, false);
            return CommandResult.Fail("Someone is standing in the doorway.");
        }
        _locked.Add((door, Rules.LockSeconds));
        foreach (var c in Cops) c.LockCooldown = Rules.LockCooldown;
        return CommandResult.Success;
    }

    // ------------------------------- radio raid ---------------------------------

    public IEnumerable<string> RaidRooms => Map.Rooms.Select(r => r.Name);

    /// <summary>
    /// The cop radios the police to raid a room in 15 seconds. Robbers inside when
    /// they arrive are cuffed. But anyone standing near the cop hears the radio crackle.
    /// </summary>
    public CommandResult Radio(int copId, string room)
    {
        var cop = Find(copId);
        if (!CopReady(cop, out var fail)) return fail;
        if (cop!.RadioCooldown > 0) return Cooling(cop.RadioCooldown, "Radio");
        if (!RaidRooms.Contains(room)) return CommandResult.Fail("Pick a room to raid.");
        _raids.Add(new PendingRaid(room, cop.Id));
        foreach (var c in Cops) c.RadioCooldown = Rules.RadioCooldown;
        var shown = ShownAs(cop);
        foreach (var p in Players.Where(p => p.Alive && p.Role == Role.Robber && !p.Escaped &&
                                             p.Position.DistanceTo(cop.Position) <= Rules.RadioHearRange))
            Tell(p, $"You heard a police radio crackle right next to {shown.Name}!");
        Tell(cop, $"Police raid on the {room} in {Rules.RaidDelay:0} seconds.");
        return CommandResult.Success;
    }

    // ---------------------------------- plant -----------------------------------

    public CaughtMarker? PlantTarget(Player cop) =>
        Markers.Where(m => !m.Planted && m.Position.DistanceTo(cop.Position) <= Rules.ReportRange)
               .OrderBy(m => m.Position.DistanceTo(cop.Position)).FirstOrDefault();

    /// <summary>The cop wipes the handcuffs and leaves someone else's fingerprints on them.</summary>
    public CommandResult Plant(int copId)
    {
        var cop = Find(copId);
        if (!CopReady(cop, out var fail)) return fail;
        if (cop!.PlantCooldown > 0) return Cooling(cop.PlantCooldown, "Plant");
        var marker = PlantTarget(cop);
        if (marker == null) return CommandResult.Fail("Stand by a pair of handcuffs to plant evidence.");
        var framed = Players.Where(p => p.Role == Role.Robber && p.Alive && p.Id != marker.VictimId)
                            .OrderBy(_ => _rng.Next()).FirstOrDefault();
        if (framed == null) return CommandResult.Fail("There is nobody left to frame.");
        marker.PrintsOf = framed.Id;
        marker.Planted = true;
        cop.PlantCooldown = Rules.PlantCooldown;
        Tell(cop, $"You left {framed.Name}'s fingerprints on the cuffs.");
        return CommandResult.Success;
    }

    // ---------------------------------- ticking ---------------------------------

    private void TickPolice(double dt)
    {
        foreach (var c in Players.Where(p => p.DisguiseAs != null))
        {
            c.DisguiseLeft -= dt;
            if (c.DisguiseLeft <= 0 || !c.Alive) { c.DisguiseAs = null; c.DisguiseLeft = 0; }
        }
        foreach (var room in _dark.Keys.ToList())
            if ((_dark[room] -= dt) <= 0) _dark.Remove(room);
        for (int i = _locked.Count - 1; i >= 0; i--)
        {
            var (door, left) = _locked[i];
            if (left - dt <= 0) { Map.SetLocked(door, false); _locked.RemoveAt(i); }
            else _locked[i] = (door, left - dt);
        }
        if (LastRaid is { } lr) LastRaid = lr.Age + dt > 4 ? null : (lr.Room, lr.Age + dt);

        foreach (var raid in _raids.ToList())
        {
            raid.Left -= dt;
            if (raid.Left > 0) continue;
            _raids.Remove(raid);
            LastRaid = (raid.Room, 0);
            var area = Map.Rooms.First(r => r.Name == raid.Room);
            var center = new Vec2(area.X + area.Width / 2.0, area.Y + area.Height / 2.0);
            var caught = Players.Where(p => p.Role == Role.Robber && p.Alive && !p.Escaped && Map.RoomAt(p.Position) == raid.Room)
                                .OrderBy(p => p.Position.DistanceTo(center)).Take(2).ToList();
            foreach (var v in caught)
                Cuff(v, new CaughtMarker { VictimId = v.Id, Position = v.Position, CopId = null, Witnesses = Array.Empty<(int, int)>() });
            Log(caught.Count == 0
                ? $"POLICE RAID on the {raid.Room}! Nobody was there."
                : $"POLICE RAID on the {raid.Room}! {string.Join(" and ", caught.Select(c => c.Name))} got cuffed.");
        }
    }
}

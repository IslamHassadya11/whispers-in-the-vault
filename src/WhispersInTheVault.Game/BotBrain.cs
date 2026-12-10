using System.Text.RegularExpressions;

namespace WhispersInTheVault.Game;

/// <summary>
/// A computer player. Robber bots do their tasks, open the vault in pairs, carry
/// gold to the van, free cuffed friends, fix the alarm, dust handcuffs for
/// prints and run for the getaway van. In meetings they answer the interrogation
/// truthfully and vote on what they saw, heard or read on the tapes.
///
/// Cop bots blend in, then pick their moments: arrests nobody can see, power
/// cuts, disguises, locked doors, radio raids, swiped gold, planted prints and
/// wiped tapes. In meetings they lie when the truth would hurt and spread a
/// fake rumor. Bots only act on what a player in their place could know.
/// </summary>
public sealed partial class BotBrain
{
    private readonly Random _rng;
    private List<Vec2> _path = new();
    private Vec2? _goal;
    private double _repath;
    private double _idle;
    private double _react = -1;
    private double _voteDelay = -1;
    private double _alibiDelay = -1;
    private int? _suspect;          // seen arresting someone (as they looked at the time)
    private int? _heard;            // stood next to a police radio
    private string? _printFamily;   // color family from dusted handcuffs
    private int _inboxSeen;
    private bool _spoke;
    private double _pause;
    private string _lastRoom = "the Lobby";
    private string? _lastTask;
    private double _strolling;
    private readonly Dictionary<int, bool> _rescueChoice = new();
    private bool _wantWipe;

    public BotBrain(int seed) => _rng = new Random(seed);

    public void Update(Match m, Player me, double dt)
    {
        _voteDelay = -1;
        _alibiDelay = -1;
        _spoke = false;
        if (me.Detained || me.Escaped)
        {
            me.Input = default;
            return;
        }
        var room = m.Map.RoomAt(me.Position);
        if (room != "Hallway") _lastRoom = room == "Lobby" ? "the Lobby" : "the " + room;
        var near = me.Tasks.FirstOrDefault(t => t.Spot.Position.DistanceTo(me.Position) <= Rules.UseRange);
        if (near != null) _lastTask = near.Spot.Name.ToLowerInvariant();
        ReadInbox(m, me);
        if (me.Role == Role.Cop) UpdateCop(m, me, dt);
        else UpdateRobber(m, me, dt);
    }

    [GeneratedRegex(@"crackle right next to (.+)!$")]
    private static partial Regex RadioLine();
    [GeneratedRegex(@": someone (.+)\.$")]
    private static partial Regex PrintsLine();

    private void ReadInbox(Match m, Player me)
    {
        foreach (var msg in me.Inbox.Where(i => i.Seq > _inboxSeen))
        {
            _inboxSeen = msg.Seq;
            if (RadioLine().Match(msg.Text) is { Success: true } r)
                _heard = m.Players.FirstOrDefault(p => p.Name == r.Groups[1].Value)?.Id;
            else if (PrintsLine().Match(msg.Text) is { Success: true } f)
                _printFamily = f.Groups[1].Value;
        }
    }

    // ------------------------------------------------------------------ robber

    private void UpdateRobber(Match m, Player me, double dt)
    {
        foreach (var mk in m.Markers)
            foreach (var (witness, seenAs) in mk.Witnesses)
                if (witness == me.Id) _suspect = seenAs;

        if (me.Alive)
        {
            if (m.ScanTarget(me) != null && _rng.NextDouble() < 0.5) m.Scan(me.Id);

            // Someone in handcuffs nearby: free them, or call everyone in.
            var cuffed = m.Players.Where(p => p.Detained && p.Id != me.Id && p.Position.DistanceTo(me.Position) < 10)
                                  .OrderBy(p => p.Position.DistanceTo(me.Position)).FirstOrDefault();
            if (cuffed != null)
            {
                if (!_rescueChoice.TryGetValue(cuffed.Id, out bool rescue))
                    _rescueChoice[cuffed.Id] = rescue = _rng.NextDouble() < 0.4;
                double needed = cuffed.Position.DistanceTo(me.Position) / Rules.Speed * 1.5 + Rules.RescueSeconds + 1;
                if (rescue && cuffed.DetainLeft > needed && m.Getaway == null)
                {
                    WalkTo(m, me, cuffed.Position, dt, use: true);
                    return;
                }
            }
            else _rescueChoice.Clear();

            if (m.ReportableMarker(me) != null)
            {
                if (_react < 0) _react = 0.5 + _rng.NextDouble();
                _react -= dt;
                if (_react <= 0)
                {
                    _react = -1;
                    m.Report(me.Id);
                    return;
                }
            }
            // Only robbers nearby run to the alarm; the rest keep working.
            if (m.AlarmLeft != null && (me.Position.DistanceTo(m.Map.AlarmPanel) < 16 || m.AlarmLeft < 15))
            {
                WalkTo(m, me, m.Map.AlarmPanel, dt, use: true);
                return;
            }
            if (m.Getaway is { } g && g.Team == me.Team)
            {
                var garage = m.Map.Garage;
                WalkTo(m, me, new Vec2(garage.X + garage.Width / 2.0, garage.Y + garage.Height / 2.0), dt, use: false, repathEvery: 1);
                return;
            }
            if (me.Carrying)
            {
                WalkTo(m, me, m.Map.VanDrop, dt, use: true);
                return;
            }
        }
        // Like a person, pause now and then and look around between tasks.
        if (_pause > 0)
        {
            _pause -= dt;
            me.Input = default;
            return;
        }
        var task = me.Tasks.FirstOrDefault(t => !t.Done);
        if (task == null && me.Alive && HeistJob(m, me, dt)) return;
        if (task == null || _strolling > 0)
        {
            _strolling -= dt;
            Wander(m, me, dt);
            return;
        }
        WalkTo(m, me, task.Spot.Position, dt, use: true);
        if (task.Done)
        {
            _pause = 1 + _rng.NextDouble() * 3;
            if (_rng.NextDouble() < 0.35) _strolling = 4 + _rng.NextDouble() * 6;
        }
    }

    /// <summary>After their tasks: man a vault console, then fetch gold until the van is full.</summary>
    private bool HeistJob(Match m, Player me, double dt)
    {
        if (!m.VaultOpen)
        {
            var consoles = m.Map.VaultConsoles;
            int mine = Array.FindIndex(consoles, c => me.Position.DistanceTo(c) <= Rules.UseRange * 0.8);
            if (mine < 0)
            {
                // Head to the console with nobody at it.
                mine = Enumerable.Range(0, consoles.Length)
                    .OrderBy(i => m.Players.Count(p => p.Id != me.Id && p.Alive && p.Position.DistanceTo(consoles[i]) <= Rules.UseRange))
                    .ThenBy(i => consoles[i].DistanceTo(me.Position)).First();
            }
            WalkTo(m, me, consoles[mine], dt, use: true);
            return true;
        }
        int inFlight = m.CrewOf(me.Team).Count(p => p.Carrying);
        if (m.Loot(me.Team) + inFlight < m.LootTarget(me.Team))
        {
            WalkTo(m, me, m.Map.GoldPile, dt, use: true);
            return true;
        }
        return false;
    }

    // --------------------------------------------------------------------- cop

    private void UpdateCop(Match m, Player me, double dt)
    {
        if (!me.Alive)
        {
            me.Input = default;
            return;
        }
        double roll = _rng.NextDouble();
        if (m.CanSabotage(me) && roll < 0.05 * dt) { m.Sabotage(me.Id); return; }

        if (me.Carrying)
        {
            WalkTo(m, me, m.Map.Stash, dt, use: true);
            return;
        }
        if (m.SwipeTarget(me) is { } carrier && !Witnessed(m, me, carrier))
        {
            m.Swipe(me.Id);
            return;
        }
        if (m.PlantTarget(me) != null && me.PlantCooldown <= 0 && _rng.NextDouble() < 0.5 * dt)
        {
            m.Plant(me.Id);
            return;
        }
        if (me.RadioCooldown <= 0 && _rng.NextDouble() < 0.05 * dt)
        {
            // Raid the room with the most robbers in it, not counting where I stand.
            string here = m.Map.RoomAt(me.Position);
            var busiest = m.Robbers.Where(r => r.Alive && !r.Escaped).Select(r => m.Map.RoomAt(r.Position))
                           .Where(r => r != "Hallway" && r != here).GroupBy(r => r)
                           .OrderByDescending(g => g.Count()).FirstOrDefault();
            if (busiest != null) { m.Radio(me.Id, busiest.Key); return; }
        }
        if (me.LockCooldown <= 0 && m.LockTarget(me) != null && _rng.NextDouble() < 0.04 * dt)
            m.Lock(me.Id);

        // Clean up after an arrest: wipe the tapes.
        if (_wantWipe && me.WipeCooldown <= 0)
        {
            if (m.AtCctv(me)) { m.Wipe(me.Id); _wantWipe = false; return; }
            WalkTo(m, me, m.Map.CctvConsole, dt, use: false);
            return;
        }

        // During the getaway there are no more meetings: lock the garage and arrest anyone.
        if (m.Getaway != null)
        {
            var garageDoor = m.Map.Doors.First(d => d.Name == "Garage door");
            if (me.LockCooldown <= 0 && m.LockTarget(me) == garageDoor && m.Lock(me.Id).Ok) return;
            if (m.ArrestTarget(me) != null) { m.Arrest(me.Id); return; }
            var runner = m.Robbers.Where(r => r.Alive && !r.Escaped).OrderBy(r => r.Position.DistanceTo(me.Position)).FirstOrDefault();
            WalkTo(m, me, runner?.Position ?? garageDoor.Center, dt, use: false, repathEvery: 0.4);
            return;
        }

        // Arrest a robber only if nobody else can see it.
        var target = m.ArrestTarget(me);
        if (target != null)
        {
            if (Witnessed(m, me, target) && me.PowerCutCooldown <= 0 && m.Map.RoomAt(me.Position) != "Hallway" &&
                !m.IsDark(me.Position) && _rng.NextDouble() < 0.5)
                m.PowerCut(me.Id);
            if (!Witnessed(m, me, target))
            {
                if (me.DisguiseCooldown <= 0 && m.DisguiseTarget(me) is { } look && look.Id != target.Id && _rng.NextDouble() < 0.5)
                    m.Disguise(me.Id);
                m.Arrest(me.Id);
                if (me.PlantCooldown <= 0 && _rng.NextDouble() < 0.6) m.Plant(me.Id);  // frame someone else
                if (_rng.NextDouble() < 0.35) _wantWipe = true;
                return;
            }
        }

        if (me.ArrestCooldown <= 0 && m.AlarmLeft == null)
        {
            var prey = m.Robbers.Where(r => r.Alive && !r.Escaped && !Witnessed(m, me, r))
                                .OrderBy(r => r.Position.DistanceTo(me.Position)).FirstOrDefault();
            if (prey != null && prey.Position.DistanceTo(me.Position) < 14)
            {
                WalkTo(m, me, prey.Position, dt, use: false, repathEvery: 0.4);
                return;
            }
        }

        // Join a robber waiting at the vault: it looks helpful and slows the door down.
        if (!m.VaultOpen)
        {
            var consoles = m.Map.VaultConsoles;
            for (int i = 0; i < consoles.Length; i++)
            {
                var other = consoles[1 - i];
                bool waiting = m.Robbers.Any(r => r.Alive && r.Position.DistanceTo(consoles[i]) <= Rules.UseRange);
                bool free = !m.Players.Any(p => p.Id != me.Id && p.Alive && p.Position.DistanceTo(other) <= Rules.UseRange);
                if (waiting && free && me.Position.DistanceTo(other) < 12)
                {
                    WalkTo(m, me, other, dt, use: true);
                    return;
                }
            }
        }

        // Otherwise blend in by "working" on fake tasks.
        var fake = me.Tasks.FirstOrDefault(t => !t.Done);
        if (fake != null) WalkTo(m, me, fake.Spot.Position, dt, use: true);
        else Wander(m, me, dt);
    }

    private static bool Witnessed(Match m, Player cop, Player victim) =>
        m.Players.Any(p => p.Alive && !p.Escaped && p.Id != cop.Id && p.Id != victim.Id && p.Role == Role.Robber &&
                           p.Position.DistanceTo(victim.Position) <= Rules.WitnessRange * 0.6 && m.CanSee(p, cop));

    // ----------------------------------------------------------------- meeting

    public void UpdateMeeting(Match m, Player me, double dt)
    {
        var mt = m.Meeting!;
        if (_alibiDelay < 0) _alibiDelay = 1 + _rng.NextDouble() * 6;
        if (_voteDelay < 0) _voteDelay = 10 + _rng.NextDouble() * 14;

        _alibiDelay -= dt;
        if (_alibiDelay <= 0 && mt.Alibis.TryGetValue(me.Id, out var alibi) && alibi.Answer == null)
        {
            string answer = alibi.TrueRoom;
            if (me.Role == Role.Cop && alibi.TrueRoom == mt.CrimeRoom && _rng.NextDouble() < 0.5)
                answer = Match.AlibiRooms.Where(r => r != alibi.TrueRoom).ElementAt(_rng.Next(Match.AlibiRooms.Length - 1));
            m.AnswerAlibi(me.Id, answer);
        }
        if (me.Role == Role.Cop && !mt.RumorSent.Contains(me.Id) && _alibiDelay < -2)
        {
            int target = RandomOther(m, me, robbersOnly: true);
            if (target >= 0) m.FakeRumor(me.Id, target, mt.CrimeRoom ?? Match.AlibiRooms[_rng.Next(7)]);
        }

        string? why = null;
        int? hunch = me.Role == Role.Robber ? Hunch(m, me, out why) : null;
        if (!_spoke && _voteDelay < 14 && _alibiDelay < 0)
        {
            _spoke = true;
            if (hunch is int h && m.Find(h) is { } sus && why != null) m.Chat(me.Id, string.Format(why, sus.Name));
            else if (_rng.NextDouble() < 0.7 && Alibi(m) is string line) m.Chat(me.Id, line);
        }
        _voteDelay -= dt;
        if (_voteDelay > 0) return;

        int vote = -1;
        if (me.Role == Role.Robber)
        {
            if (hunch is int id) vote = id;
            else if (_rng.NextDouble() < 0.2) vote = RandomOther(m, me);
        }
        else if (_rng.NextDouble() < 0.5)
        {
            vote = RandomOther(m, me, robbersOnly: true);
        }
        m.CastVote(me.Id, vote);
    }

    /// <summary>Who this robber suspects, strongest evidence first, and how they'd say it.</summary>
    private int? Hunch(Match m, Player me, out string? why)
    {
        bool live(int? id) => id is int i && i != me.Id && m.Find(i) is { Alive: true };
        why = null;
        if (live(_suspect)) { why = "I saw {0} arrest someone! It's them."; return _suspect; }

        var alibis = m.Meeting!.Alibis;
        var missing = alibis.FirstOrDefault(a => a.Value.Check == "missing" && live(a.Key));
        if (missing.Value != null) { why = "The cameras can't find {0} anywhere. Where were you really?"; return missing.Key; }
        var lied = alibis.FirstOrDefault(a => a.Value.Check == "contradicted" && live(a.Key));
        if (lied.Value != null) { why = "{0} lied! The tapes show them somewhere else."; return lied.Key; }

        if (live(_heard)) { why = "I heard a police radio right next to {0}."; return _heard; }

        if (_printFamily != null)
        {
            var match = m.Players.Where(p => p.Alive && p.Id != me.Id && Rules.ColorFamily(p.Color) == _printFamily).ToList();
            if (match.Count == 1) { why = $"The prints on the cuffs were {_printFamily}. That's {{0}}."; return match[0].Id; }
        }
        return null;
    }

    /// <summary>Something a person would say in a meeting. Cops say the same things, to blend in.</summary>
    private string? Alibi(Match m)
    {
        string[] lines =
        {
            $"I was in {_lastRoom}" + (_lastTask != null ? $", trying to {_lastTask}." : "."),
            "Where was everyone? I didn't see anything.",
            "Skip unless someone has proof.",
            $"I came from {_lastRoom}, it was empty.",
            "Let's not vote randomly, we'll lose the crew.",
            "Who was near the handcuffs?",
            "Someone check the tapes in Security next round.",
        };
        // Don't repeat what someone already said in this meeting.
        var said = m.Meeting?.Chat.Select(c => c.Text).ToHashSet() ?? new HashSet<string>();
        var fresh = lines.Where(l => !said.Contains(l)).ToList();
        return fresh.Count == 0 ? null : fresh[_rng.Next(fresh.Count)];
    }

    private int RandomOther(Match m, Player me, bool robbersOnly = false)
    {
        var options = m.Players.Where(p => p.Alive && p.Id != me.Id && (!robbersOnly || p.Role == Role.Robber)).ToList();
        return options.Count == 0 ? -1 : options[_rng.Next(options.Count)].Id;
    }

    // -------------------------------------------------------------- movement

    private void WalkTo(Match m, Player me, Vec2 goal, double dt, bool use, double repathEvery = 2.0)
    {
        double dist = me.Position.DistanceTo(goal);
        if (dist <= Rules.UseRange * 0.7)
        {
            me.Input = new PlayerInput { Use = use };
            return;
        }
        _repath -= dt;
        if (_goal != goal || _path.Count == 0 || _repath <= 0)
        {
            _goal = goal;
            _path = m.Map.FindPath(me.Position, goal);
            _repath = _path.Count == 0 ? 0.5 : repathEvery;  // a locked door: try again soon
        }
        while (_path.Count > 0 && me.Position.DistanceTo(_path[0]) < 0.2) _path.RemoveAt(0);
        var next = _path.Count > 1 ? _path[0] : goal;
        me.Input = new PlayerInput { Move = next - me.Position, Use = use && dist <= Rules.UseRange };
    }

    private void Wander(Match m, Player me, double dt)
    {
        _idle -= dt;
        if (_idle <= 0 || _goal == null)
        {
            var rooms = m.Map.Rooms;
            var r = rooms[_rng.Next(rooms.Count)];
            _goal = new Vec2(r.X + r.Width / 2.0, r.Y + r.Height / 2.0);
            _path.Clear();
            _idle = 6 + _rng.NextDouble() * 6;
        }
        WalkTo(m, me, _goal.Value, dt, use: false);
    }
}

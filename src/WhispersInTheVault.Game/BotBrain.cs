namespace WhispersInTheVault.Game;

/// <summary>
/// A computer player. Robber bots do their tasks, fix the alarm and report
/// arrests they come across. Cop bots pretend to do tasks, tip off the police
/// now and then, and arrest robbers who are alone. Bots find their way around
/// the building with breadth-first search over the map grid.
/// </summary>
public sealed class BotBrain
{
    private readonly Random _rng;
    private List<Vec2> _path = new();
    private Vec2? _goal;
    private double _repath;
    private double _idle;
    private double _react = -1;
    private double _voteDelay = -1;
    private int? _suspect;
    private bool _spoke;
    private double _pause;
    private string _lastRoom = "the Lobby";
    private string? _lastTask;
    private double _strolling;

    public BotBrain(int seed) => _rng = new Random(seed);

    public void Update(Match m, Player me, double dt)
    {
        _voteDelay = -1;
        _spoke = false;
        var room = m.Map.RoomAt(me.Position);
        if (room != "Hallway") _lastRoom = room == "Lobby" ? "the Lobby" : "the " + room;
        var near = me.Tasks.FirstOrDefault(t => t.Spot.Position.DistanceTo(me.Position) <= Rules.UseRange);
        if (near != null) _lastTask = near.Spot.Name.ToLowerInvariant();
        if (me.Role == Role.Cop) UpdateCop(m, me, dt);
        else UpdateRobber(m, me, dt);
    }

    // ------------------------------------------------------------------ robber

    private void UpdateRobber(Match m, Player me, double dt)
    {
        // Remember who was seen arresting someone nearby.
        foreach (var mk in m.Markers)
            if (mk.Witnesses.Contains(me.Id)) _suspect = mk.CopId;

        if (me.Alive)
        {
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
        }
        // Like a person, pause now and then and look around between tasks.
        if (_pause > 0)
        {
            _pause -= dt;
            me.Input = default;
            return;
        }
        var task = me.Tasks.FirstOrDefault(t => !t.Done);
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

    // --------------------------------------------------------------------- cop

    private void UpdateCop(Match m, Player me, double dt)
    {
        if (!me.Alive)
        {
            me.Input = default;
            return;
        }
        if (m.CanSabotage(me) && _rng.NextDouble() < 0.06 * dt)
        {
            m.Sabotage(me.Id);
            return;
        }

        // Arrest a robber only if nobody else is close enough to see it.
        var target = m.ArrestTarget(me);
        if (target != null && !Witnessed(m, me, target))
        {
            m.Arrest(me.Id);
            return;
        }

        if (me.ArrestCooldown <= 0 && m.AlarmLeft == null)
        {
            var prey = m.Robbers.Where(r => r.Alive && !Witnessed(m, me, r))
                                .OrderBy(r => r.Position.DistanceTo(me.Position)).FirstOrDefault();
            if (prey != null && prey.Position.DistanceTo(me.Position) < 14)
            {
                WalkTo(m, me, prey.Position, dt, use: false, repathEvery: 0.4);
                return;
            }
        }

        // Otherwise blend in by "working" on fake tasks.
        var fake = me.Tasks.FirstOrDefault(t => !t.Done);
        if (fake != null) WalkTo(m, me, fake.Spot.Position, dt, use: true);
        else Wander(m, me, dt);
    }

    private static bool Witnessed(Match m, Player cop, Player victim) =>
        m.Players.Any(p => p.Alive && p.Id != cop.Id && p.Id != victim.Id && p.Role == Role.Robber &&
                           p.Position.DistanceTo(victim.Position) <= Rules.WitnessRange * 0.6);

    // ----------------------------------------------------------------- meeting

    public void UpdateMeeting(Match m, Player me, double dt)
    {
        if (_voteDelay < 0) _voteDelay = 3 + _rng.NextDouble() * 12;
        if (!_spoke && _voteDelay < 12)
        {
            _spoke = true;
            if (_suspect is int s && m.Find(s) is { Alive: true } sus && me.Role == Role.Robber)
                m.Chat(me.Id, $"I saw {sus.Name} arrest someone! It's them.");
            else if (_rng.NextDouble() < 0.7 && Alibi(m) is string line)
                m.Chat(me.Id, line);
        }
        _voteDelay -= dt;
        if (_voteDelay > 0) return;

        int vote = -1;
        if (me.Role == Role.Robber)
        {
            if (_suspect is int id && m.Find(id) is { Alive: true }) vote = id;
            else if (_rng.NextDouble() < 0.25) vote = RandomOther(m, me);
        }
        else if (_rng.NextDouble() < 0.5)
        {
            vote = RandomOther(m, me, robbersOnly: true);
        }
        m.CastVote(me.Id, vote);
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
            _repath = repathEvery;
        }
        while (_path.Count > 0 && me.Position.DistanceTo(_path[0]) < 0.2) _path.RemoveAt(0);
        var next = _path.Count > 1 ? _path[0] : goal;
        me.Input = new PlayerInput { Move = next - me.Position };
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

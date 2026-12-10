namespace WhispersInTheVault.Game;

public sealed record PlayerView(int Id, string Name, string Color, double X, double Y, bool IsBot,
                                bool Caught, bool Ejected, string? Role, bool Voted, bool Working);
public sealed record TaskView(string Id, string Name, string Room, double X, double Y, double Progress,
                              double Seconds, bool Done);
public sealed record MarkerView(int VictimId, double X, double Y);
public sealed record ChatView(int PlayerId, string Text);
public sealed record MeetingView(int CallerId, int? VictimId, double TimeLeft, IReadOnlyList<ChatView> Chat);
public sealed record VoteView(int? EjectedId, bool EjectedWasCop, IReadOnlyDictionary<string, int> Tally, int Skips);
public sealed record ActionsView(string? Use, bool Arrest, double ArrestCooldown, bool Report, bool Huddle,
                                 bool Sabotage, double SabotageCooldown);

/// <summary>Everything one player is allowed to see, sent to them every tick.</summary>
public sealed record Snapshot(
    string Phase, int You, int? Host, string? YourRole, bool YouAreAlive, string RoomName,
    double TaskProgress, double? AlarmLeft, double AlarmFix,
    IReadOnlyList<PlayerView> Players, IReadOnlyList<TaskView> Tasks, IReadOnlyList<MarkerView> Markers,
    MeetingView? Meeting, VoteView? LastVote, string? Winner, string? WinReason,
    IReadOnlyList<string> Events, ActionsView Actions);

/// <summary>The fixed parts of the map, sent once when a player joins.</summary>
public sealed record MapView(int Width, int Height, string[] Rows, IReadOnlyList<RoomArea> Rooms,
                             IReadOnlyList<TaskView> Stations, Vec2 AlarmPanel, Vec2 MeetingTable);

public static class Views
{
    public static MapView Map(GameMap map) => new(
        GameMap.Width, GameMap.Height, map.ToRows(), map.Rooms,
        map.Tasks.Select(t => new TaskView(t.Id, t.Name, t.Room, t.Position.X, t.Position.Y, 0, t.Seconds, false)).ToList(),
        map.AlarmPanel, map.MeetingTable);

    /// <summary>
    /// Builds what `viewerId` may see. This is where the secret is kept: robbers
    /// never receive anyone else's role, and only caught players see other ghosts.
    /// </summary>
    public static Snapshot For(Match m, int viewerId)
    {
        var me = m.Find(viewerId) ?? throw new ArgumentException("Unknown player", nameof(viewerId));
        bool over = m.Phase == Phase.GameOver;
        bool lobby = m.Phase == Phase.Lobby;

        string? RoleOf(Player p)
        {
            bool visible = lobby ? false
                : over || p.Id == me.Id || p.Ejected || (me.Role == Role.Cop && p.Role == Role.Cop);
            return visible ? p.Role.ToString() : null;
        }

        bool Visible(Player p) =>
            p.Alive || lobby || over || !me.Alive || m.Phase is Phase.Meeting or Phase.MeetingResult;

        var players = m.Players.Where(Visible).Select(p => new PlayerView(
            p.Id, p.Name, p.Color, Math.Round(p.Position.X, 3), Math.Round(p.Position.Y, 3), p.IsBot,
            p.Caught, p.Ejected, RoleOf(p), m.Phase == Phase.Meeting && p.HasVoted, IsWorking(m, p))).ToList();

        var tasks = me.Tasks.Select(t => new TaskView(t.Spot.Id, t.Spot.Name, t.Spot.Room,
            t.Spot.Position.X, t.Spot.Position.Y, Math.Round(t.Progress, 2), t.Spot.Seconds, t.Done)).ToList();

        var markers = m.Phase == Phase.Playing
            ? m.Markers.Select(k => new MarkerView(k.VictimId, k.Position.X, k.Position.Y)).ToList()
            : new List<MarkerView>();

        MeetingView? meeting = m.Meeting is { } mt
            ? new MeetingView(mt.CallerId, mt.VictimId, Math.Round(mt.TimeLeft, 1),
                              mt.Chat.Select(c => new ChatView(c.PlayerId, c.Text)).ToList())
            : null;

        VoteView? vote = m.LastVote is { } v && m.Phase is Phase.MeetingResult or Phase.GameOver
            ? new VoteView(v.EjectedId, v.EjectedWasCop, v.Tally.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value), v.Skips)
            : null;

        return new Snapshot(
            m.Phase.ToString(), me.Id, m.HostId, lobby ? null : me.Role.ToString(), me.Alive,
            m.Map.RoomAt(me.Position), Math.Round(m.TaskProgress, 4),
            m.AlarmLeft is double a ? Math.Round(a, 1) : null, Math.Round(m.AlarmFix, 2),
            players, tasks, markers, meeting, vote,
            m.Outcome?.Winner.ToString(), m.Outcome?.Reason, m.Events.ToList(), Actions(m, me));
    }

    /// <summary>Holding "use" at a task or the alarm panel. Shown as an animation, so cops faking tasks look busy too.</summary>
    private static bool IsWorking(Match m, Player p) =>
        m.Phase == Phase.Playing && p.Input.Use &&
        ((m.AlarmLeft != null && p.Alive && p.Position.DistanceTo(m.Map.AlarmPanel) <= Rules.UseRange) ||
         p.Tasks.Any(t => !t.Done && t.Spot.Position.DistanceTo(p.Position) <= Rules.UseRange));

    private static ActionsView Actions(Match m, Player me)
    {
        string? use = null;
        if (m.Phase == Phase.Playing)
        {
            if (m.AlarmLeft != null && me.Alive && me.Position.DistanceTo(m.Map.AlarmPanel) <= Rules.UseRange)
                use = "Fix the alarm";
            else
                use = me.Tasks.FirstOrDefault(t => !t.Done && t.Spot.Position.DistanceTo(me.Position) <= Rules.UseRange)?.Spot.Name;
        }
        bool cop = me.Role == Role.Cop && m.Phase == Phase.Playing && me.Alive;
        return new ActionsView(
            use,
            cop && m.ArrestTarget(me) != null,
            cop ? Math.Ceiling(me.ArrestCooldown) : 0,
            m.ReportableMarker(me) != null,
            m.CanHuddle(me),
            m.CanSabotage(me),
            cop ? Math.Ceiling(me.SabotageCooldown) : 0);
    }
}

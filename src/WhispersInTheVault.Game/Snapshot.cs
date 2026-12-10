namespace WhispersInTheVault.Game;

public sealed record PlayerView(int Id, string Name, string Color, double X, double Y, bool IsBot,
                                bool Caught, bool Detained, double DetainLeft, double Rescue, bool Ejected, bool Escaped,
                                string? Role, int Team, bool Voted, bool Working, bool Carrying);
public sealed record TaskView(string Id, string Name, string Room, double X, double Y, double Progress,
                              double Seconds, bool Done);
public sealed record MarkerView(int VictimId, double X, double Y, bool Scanned);
public sealed record ChatView(int PlayerId, string Text);
public sealed record AlibiView(int PlayerId, string? Answer, string? Check);
public sealed record MeetingView(int CallerId, int? VictimId, string? CrimeRoom, double TimeLeft, IReadOnlyList<ChatView> Chat,
                                 IReadOnlyList<AlibiView> Alibis, IReadOnlyList<string> Rumors, bool CanRumor);
public sealed record VoteView(int? EjectedId, bool EjectedWasCop, IReadOnlyDictionary<string, int> Tally, int Skips);
/// <summary>One button the player can press. Ready says if it would work right now.</summary>
public sealed record ActionView(string Id, string Label, string Key, bool Ready, double Cooldown);
public sealed record CrewView(int Team, string Name, double TaskProgress, int Loot, int LootTarget, bool Ready);
public sealed record HeistView(double VaultProgress, bool VaultOpen, IReadOnlyList<CrewView> Crews,
                               int? GetawayTeam, double? GetawayLeft, int? Stash);
public sealed record HazardView(IReadOnlyList<string> DarkRooms, IReadOnlyList<string> LockedDoors, string? Raid);
public sealed record InboxView(int Seq, string Text);

/// <summary>Everything one player is allowed to see, sent to them every tick.</summary>
public sealed record Snapshot(
    string Phase, int You, int? Host, bool RivalCrews, int MinPlayers, string? YourRole, int YourTeam, bool YouAreAlive,
    bool YouAreDetained, bool YouEscaped, string RoomName, bool InDark, string? DisguisedAs, double? AlarmLeft, double AlarmFix,
    HeistView Heist, HazardView Hazards,
    IReadOnlyList<PlayerView> Players, IReadOnlyList<TaskView> Tasks, IReadOnlyList<MarkerView> Markers,
    MeetingView? Meeting, VoteView? LastVote, string? Winner, string? WinReason, int? WinningTeam,
    IReadOnlyList<string> Events, IReadOnlyList<InboxView> Inbox, string? Use, IReadOnlyList<ActionView> Actions);

/// <summary>The fixed parts of the map, sent once when a player joins.</summary>
public sealed record MapView(int Width, int Height, string[] Rows, IReadOnlyList<RoomArea> Rooms,
                             IReadOnlyList<TaskView> Stations, Vec2 AlarmPanel, Vec2 MeetingTable,
                             IReadOnlyList<Door> Doors, Vec2 GoldPile, Vec2 VanDrop, Vec2[] VaultConsoles,
                             Vec2 CctvConsole, Vec2 DoorLogConsole, Vec2 Stash, IReadOnlyList<string> AlibiRooms);

public static class Views
{
    public static MapView Map(GameMap map) => new(
        GameMap.Width, GameMap.Height, map.ToRows(), map.Rooms,
        map.Tasks.Select(t => new TaskView(t.Id, t.Name, t.Room, t.Position.X, t.Position.Y, 0, t.Seconds, false)).ToList(),
        map.AlarmPanel, map.MeetingTable, map.Doors, map.GoldPile, map.VanDrop, map.VaultConsoles,
        map.CctvConsole, map.DoorLogConsole, map.Stash, Match.AlibiRooms);

    /// <summary>
    /// Builds what `viewerId` may see. This is where the secrets are kept: robbers
    /// never receive anyone else's role, a disguised cop is sent with the look they
    /// copied, nobody is sent who is hidden in a dark room, and only caught players
    /// see other ghosts.
    /// </summary>
    public static Snapshot For(Match m, int viewerId)
    {
        var me = m.Find(viewerId) ?? throw new ArgumentException("Unknown player", nameof(viewerId));
        bool over = m.Phase == Phase.GameOver;
        bool lobby = m.Phase == Phase.Lobby;
        bool playing = m.Phase == Phase.Playing;
        bool cop = me.Role == Role.Cop && !lobby;

        string? RoleOf(Player p)
        {
            bool visible = !lobby && (over || p.Id == me.Id || p.Ejected || (cop && p.Role == Role.Cop));
            return visible ? p.Role.ToString() : null;
        }

        bool Visible(Player p)
        {
            if (!playing || !me.Alive) return true;       // ghosts and meetings see everyone
            if (!p.Alive && !p.Detained) return false;   // ghosts are invisible to the living
            return m.CanSee(me, p);
        }

        var players = m.Players.Where(Visible).Select(p =>
        {
            var look = playing ? m.ShownAs(p) : p;
            return new PlayerView(
                p.Id, look.Name, look.Color, Math.Round(p.Position.X, 3), Math.Round(p.Position.Y, 3), p.IsBot,
                p.Caught, p.Detained, Math.Round(p.DetainLeft, 1), Math.Round(p.RescueProgress / Rules.RescueSeconds, 2),
                p.Ejected, p.Escaped, RoleOf(p), p.Team, m.Phase == Phase.Meeting && p.HasVoted,
                playing && p.HandTarget != null && p.Input.Use, p.Carrying);
        }).ToList();

        var tasks = me.Tasks.Select(t => new TaskView(t.Spot.Id, t.Spot.Name, t.Spot.Room,
            t.Spot.Position.X, t.Spot.Position.Y, Math.Round(t.Progress, 2), t.Spot.Seconds, t.Done)).ToList();

        var markers = playing
            ? m.Markers.Select(k => new MarkerView(k.VictimId, k.Position.X, k.Position.Y, me.Scanned.Contains(k.VictimId))).ToList()
            : new List<MarkerView>();

        MeetingView? meeting = m.Meeting is { } mt
            ? new MeetingView(mt.CallerId, mt.VictimId, mt.CrimeRoom, Math.Round(mt.TimeLeft, 1),
                              mt.Chat.Select(c => new ChatView(c.PlayerId, c.Text)).ToList(),
                              mt.Alibis.Select(kv => new AlibiView(kv.Key, kv.Value.Answer, kv.Value.Answer == null ? null : kv.Value.Check)).ToList(),
                              mt.Rumors.ToList(),
                              cop && me.Alive && !mt.RumorSent.Contains(me.Id))
            : null;

        VoteView? vote = m.LastVote is { } v && m.Phase is Phase.MeetingResult or Phase.GameOver
            ? new VoteView(v.EjectedId, v.EjectedWasCop, v.Tally.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value), v.Skips)
            : null;

        var crews = Enumerable.Range(0, m.Crews).Select(t => new CrewView(
            t, m.RivalCrews ? Rules.CrewNames[t] : "The Crew", Math.Round(m.TaskProgress(t), 4),
            m.Loot(t), m.LootTarget(t), m.HeistReady(t))).ToList();
        var heist = new HeistView(Math.Round(m.VaultProgress / Rules.VaultSeconds, 3), m.VaultOpen, crews,
            m.Getaway?.Team, m.Getaway is { } g ? Math.Round(g.Left, 1) : null, cop ? m.PoliceStash : null);
        var hazards = new HazardView(m.DarkRooms.Keys.ToList(), m.LockedDoors.Select(d => d.Name).ToList(), m.LastRaid?.Room);

        return new Snapshot(
            m.Phase.ToString(), me.Id, m.HostId, m.RivalCrews, m.RivalCrews ? Rules.MinRivalPlayers : Rules.MinPlayers,
            lobby ? null : me.Role.ToString(), me.Team, me.Alive, me.Detained, me.Escaped,
            m.Map.RoomAt(me.Position), playing && m.IsDark(me.Position),
            me.DisguiseAs is int d ? m.Find(d)?.Name : null,
            m.AlarmLeft is double a ? Math.Round(a, 1) : null, Math.Round(m.AlarmFix, 2),
            heist, hazards, players, tasks, markers, meeting, vote,
            m.Outcome?.Winner.ToString(), m.Outcome?.Reason, m.Outcome?.Team,
            m.Events.ToList(), me.Inbox.Select(i => new InboxView(i.Seq, i.Text)).ToList(),
            m.UseLabel(me), Actions(m, me));
    }

    private static List<ActionView> Actions(Match m, Player me)
    {
        var list = new List<ActionView>();
        if (m.Phase != Phase.Playing || !me.Alive || me.Escaped) return list;
        static double Cd(double s) => Math.Ceiling(s);

        list.Add(new ActionView("report", "Report", "R", m.ReportableMarker(me) != null, 0));
        if (m.ScanTarget(me) != null) list.Add(new ActionView("scan", "Dust prints", "K", true, 0));
        if (m.AtCctv(me)) list.Add(new ActionView("cctv", "Watch tapes", "C", true, 0));
        if (m.AtDoorLog(me)) list.Add(new ActionView("doorlog", "Door log", "C", true, 0));
        if (m.CanHuddle(me)) list.Add(new ActionView("huddle", "Huddle", "H", true, 0));
        if (me.Role != Role.Cop) return list;

        list.Add(new ActionView("arrest", "Arrest", "Q", m.ArrestTarget(me) != null, Cd(me.ArrestCooldown)));
        list.Add(new ActionView("sabotage", "Tip off", "F", m.CanSabotage(me), Cd(me.SabotageCooldown)));
        list.Add(new ActionView("disguise", "Disguise", "Z", me.DisguiseCooldown <= 0 && m.DisguiseTarget(me) != null, Cd(me.DisguiseCooldown)));
        list.Add(new ActionView("swipe", "Swipe gold", "G", m.SwipeTarget(me) != null, Cd(me.SwipeCooldown)));
        list.Add(new ActionView("powercut", "Power cut", "X",
            me.PowerCutCooldown <= 0 && m.Map.RoomAt(me.Position) != "Hallway" && !m.IsDark(me.Position), Cd(me.PowerCutCooldown)));
        list.Add(new ActionView("lock", "Lock door", "L", me.LockCooldown <= 0 && m.LockTarget(me) != null, Cd(me.LockCooldown)));
        list.Add(new ActionView("radio", "Radio raid", "T", me.RadioCooldown <= 0, Cd(me.RadioCooldown)));
        list.Add(new ActionView("plant", "Plant prints", "P", me.PlantCooldown <= 0 && m.PlantTarget(me) != null, Cd(me.PlantCooldown)));
        list.Add(new ActionView("wipe", "Wipe tapes", "B",
            me.WipeCooldown <= 0 && (m.AtCctv(me) || m.AtDoorLog(me)), Cd(me.WipeCooldown)));
        return list;
    }
}

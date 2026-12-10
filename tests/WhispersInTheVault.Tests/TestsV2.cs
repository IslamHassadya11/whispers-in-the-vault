using System.Text.Json;
using WhispersInTheVault.Game;

/// <summary>Tests for the Version 2 mechanics. Player 1 is always the cop (see Game()).</summary>
static partial class T
{
    static readonly Vec2 Far = new(3.5, 22.5);  // the Server Room: out of the way

    static void Hold(Match m, Player p, Vec2 at, double seconds)
    {
        p.Position = at;
        m.SetInput(p.Id, new PlayerInput { Use = true });
        Run(m, seconds);
        m.SetInput(p.Id, default);
    }

    static void ParkEveryone(Match m)
    {
        foreach (var p in m.Players) { p.Position = Far; m.SetInput(p.Id, default); }
    }

    internal static void OpenVault(Match m)
    {
        var (a, b) = (m.Players[1], m.Players[2]);
        a.Position = m.Map.VaultConsoles[0];
        b.Position = m.Map.VaultConsoles[1];
        m.SetInput(a.Id, new PlayerInput { Use = true });
        m.SetInput(b.Id, new PlayerInput { Use = true });
        Run(m, Rules.VaultSeconds + 0.2);
        m.SetInput(a.Id, default);
        m.SetInput(b.Id, default);
    }

    internal static void DropAtVan(Match m, Player p) => Hold(m, p, m.Map.VanDrop, Rules.GoldDropSeconds + 0.1);

    static Player Arrest(Match m, Player cop, Player victim, Vec2 at)
    {
        cop.ArrestCooldown = 0;
        victim.Position = at;
        cop.Position = at + new Vec2(0.8, 0);
        Check(m.Arrest(cop.Id).Ok, "arrest should work");
        return victim;
    }

    static bool Heard(Player p, string text) => p.Inbox.Any(i => i.Text.Contains(text));

    // ------------------------------------------------------------------ heist

    public static Task VaultNeedsTwo()
    {
        var m = Game();
        var (a, b) = (m.Players[1], m.Players[2]);
        Hold(m, a, m.Map.GoldPile, Rules.GoldPickupSeconds + 0.5);
        Check(!a.Carrying, "no gold before the vault is open");
        Hold(m, a, m.Map.VaultConsoles[0], Rules.VaultSeconds + 2);
        Check(!m.VaultOpen && m.VaultProgress == 0, "one person alone can't open the vault");

        a.Position = m.Map.VaultConsoles[0];
        b.Position = m.Map.VaultConsoles[1];
        m.SetInput(a.Id, new PlayerInput { Use = true });
        m.SetInput(b.Id, new PlayerInput { Use = true });
        Run(m, Rules.VaultSeconds - 0.5);
        Check(!m.VaultOpen, "opened too early");
        Run(m, 0.6);
        Check(m.VaultOpen, "two people for the full time should open it");

        // A cop at one of the consoles makes it take twice as long.
        m = Game();
        var (cop, r) = (m.Players[0], m.Players[1]);
        cop.Position = m.Map.VaultConsoles[0];
        r.Position = m.Map.VaultConsoles[1];
        m.SetInput(cop.Id, new PlayerInput { Use = true });
        m.SetInput(r.Id, new PlayerInput { Use = true });
        Run(m, Rules.VaultSeconds + 0.5);
        Check(!m.VaultOpen, "a cop helping should slow the vault door");
        Run(m, Rules.VaultSeconds);
        Check(m.VaultOpen, "the vault still opens, just slower");
        return Task.CompletedTask;
    }

    public static Task GoldCarrying()
    {
        var m = Game();
        OpenVault(m);
        var r = m.Players[3];
        Hold(m, r, m.Map.GoldPile, Rules.GoldPickupSeconds + 0.1);
        Check(r.Carrying, "should be carrying a bag");

        r.Position = new Vec2(15, 13);
        m.SetInput(r.Id, new PlayerInput { Move = new Vec2(1, 0) });
        Run(m, 1);
        Check(Math.Abs(r.Position.X - 15 - Rules.Speed * Rules.CarrySpeed) < 0.05, $"gold should slow you down (moved {r.Position.X - 15:F2})");
        m.SetInput(r.Id, default);

        DropAtVan(m, r);
        Check(!r.Carrying && m.Loot(0) == 1, "the bag should be in the van");
        Check(m.LootTarget(0) == Math.Max(3, m.Robbers.Count() + 1), "loot target follows the crew size");
        return Task.CompletedTask;
    }

    public static Task GetawayTimeout()
    {
        var m = Game();
        ParkEveryone(m);
        foreach (var t in m.Robbers.SelectMany(p => p.Tasks)) t.Progress = t.Spot.Seconds;
        OpenVault(m);
        var runner = m.Players[1];
        for (int i = 0; i < m.LootTarget(0); i++) { runner.Carrying = true; DropAtVan(m, runner); }
        ParkEveryone(m);
        Run(m, 0.1);
        Check(m.Getaway != null, "getaway should start");
        var caller = m.Players[2];
        caller.Position = m.Map.MeetingTable;
        Check(!m.Huddle(caller.Id).Ok, "no meetings during the getaway");
        caller.Position = Far;
        Run(m, Rules.GetawaySeconds + 0.2);
        Check(m.Phase == Phase.GameOver && m.Outcome!.Winner == Role.Cop, "nobody reached the van: the cop wins");
        return Task.CompletedTask;
    }

    public static Task DetentionAndRescue()
    {
        var m = Game(6);
        ParkEveryone(m);
        var cop = m.Players[0];
        var victim = Arrest(m, cop, m.Players[1], new Vec2(30, 3));
        Check(victim.Detained && !victim.Alive && victim.InPlay, "the victim should be cuffed, waiting");

        m.SetInput(victim.Id, new PlayerInput { Move = new Vec2(1, 0) });
        var at = victim.Position;
        Run(m, 0.5);
        Check(victim.Position == at, "cuffed robbers can't move");
        m.SetInput(victim.Id, default);

        Hold(m, cop, victim.Position + new Vec2(0.5, 0), Rules.RescueSeconds + 0.5);
        Check(victim.Detained, "the cop can't free anyone");
        cop.Position = Far;

        var friend = m.Players[2];
        Hold(m, friend, victim.Position + new Vec2(0.5, 0), Rules.RescueSeconds - 0.5);
        Check(victim.Detained, "freed too early");
        Run(m, 0.1);
        Check(victim.Detained && victim.RescueProgress == 0, "letting go should reset the rescue");
        Hold(m, friend, victim.Position + new Vec2(0.5, 0), Rules.RescueSeconds + 0.1);
        Check(victim.Alive && m.Markers.Count == 0, "holding for the full time frees them and clears the cuffs");

        var unlucky = Arrest(m, cop, m.Players[3], new Vec2(20, 3));
        cop.Position = Far;
        friend.Position = Far;
        Run(m, Rules.DetainSeconds + 0.1);
        Check(unlucky.Caught && !unlucky.Detained && !unlucky.InPlay, "after 30 s they are taken away");
        return Task.CompletedTask;
    }

    // --------------------------------------------------------------- evidence

    public static Task Fingerprints()
    {
        var m = Game(6);
        ParkEveryone(m);
        var cop = m.Players[0];
        var victim = Arrest(m, cop, m.Players[1], new Vec2(30, 3));
        var dusty = m.Players[2];
        dusty.Position = victim.Position + new Vec2(1, 0);
        Check(m.Scan(dusty.Id).Ok, "dusting should work next to the cuffs");
        Check(Heard(dusty, "someone " + Rules.ColorFamily(cop.Color)), "the prints should point at the cop's color family");
        Check(!m.Scan(dusty.Id).Ok, "each pair of cuffs is dusted once per player");
        Check(!m.Scan(m.Players[3].Id).Ok, "you must be next to the cuffs");

        cop.PlantCooldown = 0;
        cop.Position = victim.Position;
        Check(m.Plant(cop.Id).Ok, "the cop should be able to plant prints");
        var marker = m.Markers[0];
        var framed = m.Find(marker.PrintsOf!.Value)!;
        Check(marker.Planted && framed.Id != cop.Id && framed.Id != victim.Id && framed.Role == Role.Robber, "a robber should be framed");
        var second = m.Players[4];
        second.Position = victim.Position + new Vec2(-1, 0);
        m.Scan(second.Id);
        Check(Heard(second, "someone " + Rules.ColorFamily(framed.Color)), "after a plant, prints point at the framed robber");
        Check(!m.Plant(dusty.Id).Ok, "robbers can't plant");
        return Task.CompletedTask;
    }

    public static Task Disguise()
    {
        var m = Game(6);
        ParkEveryone(m);
        var (cop, look, watcher, victim) = (m.Players[0], m.Players[1], m.Players[2], m.Players[3]);
        cop.DisguiseCooldown = 0;
        cop.Position = new Vec2(5, 4);
        Check(!m.Disguise(cop.Id).Ok, "nobody to copy");
        look.Position = new Vec2(7.5, 4);
        watcher.Position = new Vec2(9, 4);
        Check(m.Disguise(cop.Id).Ok, "disguise should work near someone");
        Check(!m.Disguise(look.Id).Ok, "robbers can't disguise");

        var seen = Views.For(m, watcher.Id).Players.First(p => p.Id == cop.Id);
        Check(seen.Name == look.Name && seen.Color == look.Color, "the cop should look exactly like the copied player");
        Check(Views.For(m, cop.Id).DisguisedAs == look.Name, "the cop should know who they look like");

        victim.Position = new Vec2(5.8, 4);
        cop.ArrestCooldown = 0;
        Check(m.Arrest(cop.Id).Ok, "arrest while disguised");
        Check(m.Markers[0].Witnesses.Contains((watcher.Id, look.Id)), "the witness should think the copied player did it");
        Run(m, 1);
        Check(m.Frames[^1].Sightings.Any(s => s.PlayerId == cop.Id && s.ShownAs == look.Id), "cameras record the disguise");

        Run(m, Rules.DisguiseSeconds);
        Check(Views.For(m, watcher.Id).Players.First(p => p.Id == cop.Id).Name == cop.Name, "the disguise should wear off");
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------- cop tricks

    public static Task SwipeAndStash()
    {
        var m = Game();
        ParkEveryone(m);
        var (cop, r) = (m.Players[0], m.Players[1]);
        OpenVault(m);
        ParkEveryone(m);
        r.Carrying = true;
        r.Position = new Vec2(15, 13);
        cop.Position = new Vec2(16, 13);
        Check(!m.Swipe(r.Id).Ok, "robbers can't swipe");
        Check(m.Swipe(cop.Id).Ok, "the cop should swipe the bag");
        Check(!r.Carrying && cop.Carrying && Heard(r, "swiped"), "the bag changes hands and the robber notices");

        for (int bag = 1; bag <= Rules.StashTarget; bag++)
        {
            cop.Carrying = true;
            Hold(m, cop, m.Map.Stash, Rules.GoldDropSeconds + 0.1);
            if (bag < Rules.StashTarget) Check(m.PoliceStash == bag && m.Phase == Phase.Playing, $"stash should hold {bag}");
        }
        Check(m.Phase == Phase.GameOver && m.Outcome!.Winner == Role.Cop, "a full stash wins it for the cop");
        Check(Views.For(m, r.Id).Heist.Stash == null || m.Phase == Phase.GameOver, "robbers don't see the stash");
        return Task.CompletedTask;
    }

    public static Task PowerCut()
    {
        var m = Game();
        ParkEveryone(m);
        var (cop, a, b, c) = (m.Players[0], m.Players[1], m.Players[2], m.Players[3]);
        cop.PowerCutCooldown = 0;
        cop.Position = new Vec2(4, 8.5);
        Check(!m.PowerCut(cop.Id).Ok, "no power cut in the hallway");
        cop.Position = new Vec2(6, 4);
        a.Position = new Vec2(2, 2);
        b.Position = new Vec2(10.5, 5.5);
        c.Position = new Vec2(8, 9);  // hallway, outside
        Check(Views.For(m, a.Id).Players.Any(p => p.Id == b.Id), "lights on: everyone is seen");
        Check(m.PowerCut(cop.Id).Ok, "power cut in a room");
        Check(m.DarkRooms.ContainsKey("Security") && Views.For(m, a.Id).InDark, "Security should be dark");

        var aView = Views.For(m, a.Id).Players.Select(p => p.Id).ToList();
        Check(!aView.Contains(b.Id) && !aView.Contains(cop.Id), "in the dark you only see as far as your flashlight");
        Check(!Views.For(m, c.Id).Players.Any(p => p.Id == b.Id), "from outside you can't see into a dark room");
        Check(Views.For(m, cop.Id).Players.Any(p => p.Id == b.Id), "the cop sees in the dark");

        // An arrest in the dark goes unseen by anyone beyond the flashlight.
        b.Position = new Vec2(4, 4);
        cop.ArrestCooldown = 0;
        cop.Position = new Vec2(10, 3);
        a.Position = new Vec2(10.8, 3);
        b.Position = new Vec2(4.5, 3);
        Check(m.Arrest(cop.Id).Ok && m.Markers[0].Witnesses.Count == 0, "nobody should witness an arrest in the dark");

        Run(m, Rules.PowerCutSeconds + 0.1);
        Check(m.DarkRooms.Count == 0, "the lights come back on");
        return Task.CompletedTask;
    }

    public static Task DoorLock()
    {
        var m = Game();
        ParkEveryone(m);
        var (cop, r) = (m.Players[0], m.Players[1]);
        var door = m.Map.Doors.First(d => d.Name == "Vault door");
        cop.LockCooldown = 0;
        cop.Position = door.Center + new Vec2(0, 1.6);
        r.Position = door.Center;
        Check(!m.Lock(cop.Id).Ok, "never lock a door on someone standing in it");
        r.Position = new Vec2(33.5, 4);
        Check(m.Lock(cop.Id).Ok && m.LockedDoors.Contains(door), "the cop should lock the door");
        Check(m.Map.FindPath(r.Position, new Vec2(33.5, 9)).Count == 0, "no way out of the vault while locked");
        m.SetInput(r.Id, new PlayerInput { Move = new Vec2(0, 1) });
        Run(m, 2);
        Check(r.Position.Y < 7, "the locked door should stop the robber");
        Run(m, Rules.LockSeconds);
        Check(!m.LockedDoors.Any() && r.Position.Y > 7, "the door opens again and the robber walks out");
        return Task.CompletedTask;
    }

    public static Task RadioRaid()
    {
        var m = Game(6);
        ParkEveryone(m);
        var (cop, near, g1, g2, g3) = (m.Players[0], m.Players[1], m.Players[2], m.Players[3], m.Players[4]);
        cop.RadioCooldown = 0;
        cop.Position = new Vec2(20, 13);
        near.Position = new Vec2(22, 13);
        g1.Position = new Vec2(30, 21); g2.Position = new Vec2(34, 21); g3.Position = new Vec2(36, 23);
        Check(!m.Radio(cop.Id, "Moon").Ok, "only real rooms can be raided");
        Check(!m.Radio(near.Id, "Garage").Ok, "robbers have no radio");
        Check(m.Radio(cop.Id, "Garage").Ok, "the cop should call a raid");
        Check(Heard(near, $"next to {cop.Name}"), "someone nearby hears the radio");
        Check(!Heard(g1, "radio"), "far away, nobody hears it");
        Check(!m.Radio(cop.Id, "Vault").Ok, "radio is on cooldown");

        Run(m, Rules.RaidDelay - 0.5);
        Check(m.Markers.Count == 0, "the raid takes 15 seconds");
        Run(m, 0.6);
        int cuffed = new[] { g1, g2, g3 }.Count(p => p.Detained);
        Check(cuffed == 2 && m.Markers.All(k => k.Raid), $"a raid cuffs up to two robbers in the room (got {cuffed})");
        Check(m.LastRaid?.Room == "Garage", "the raid should flash for everyone");

        var marker = m.Markers[0];
        near.Position = marker.Position + new Vec2(1, 0);
        m.Scan(near.Id);
        Check(Heard(near, "police raid"), "raid cuffs have no prints");
        return Task.CompletedTask;
    }

    public static Task Tapes()
    {
        var m = Game();
        ParkEveryone(m);
        var (cop, walker, viewer) = (m.Players[0], m.Players[1], m.Players[2]);
        walker.Position = new Vec2(20, 12.5);
        m.SetInput(walker.Id, new PlayerInput { Move = new Vec2(0, -1) });
        Run(m, 2);
        m.SetInput(walker.Id, default);
        Run(m, 3);

        Check(!m.Cctv(viewer.Id, out _).Ok, "you must be at the screens");
        viewer.Position = m.Map.CctvConsole;
        Check(m.Cctv(viewer.Id, out var footage).Ok && footage.Count >= 4, $"there should be footage ({footage.Count} frames)");
        Check(footage.All(f => !f.Wiped && f.Players.Any(p => p.Id == walker.Id)), "every frame should show the walker");
        Check(footage.Select(f => f.Ago).Distinct().Count() == footage.Count, "one frame per second");

        viewer.Position = m.Map.DoorLogConsole;
        Check(m.DoorLog(viewer.Id, out var lines).Ok && lines.Any(l => l.Door == "Lobby north door" && l.Name == walker.Name),
              "the door log should show the walker leaving the lobby");

        cop.WipeCooldown = 0;
        cop.Position = m.Map.CctvConsole;
        Check(!m.Wipe(viewer.Id).Ok, "robbers can't wipe");
        Check(m.Wipe(cop.Id).Ok, "the cop wipes the tapes");
        viewer.Position = m.Map.CctvConsole;
        m.Cctv(viewer.Id, out footage);
        Check(footage.Count > 0 && footage.All(f => f.Wiped && f.Players.Count == 0), "wiped footage shows nothing");
        viewer.Position = m.Map.DoorLogConsole;
        m.DoorLog(viewer.Id, out lines);
        Check(lines.Count == 0, "the door log is wiped too");
        return Task.CompletedTask;
    }

    public static Task Interrogation()
    {
        var m = Game(6);
        m.FactCheckChance = 1;
        ParkEveryone(m);
        var (cop, a, b, look, caller) = (m.Players[0], m.Players[1], m.Players[2], m.Players[3], m.Players[4]);
        a.Position = new Vec2(33, 4);        // Vault
        b.Position = new Vec2(33, 22);       // Garage
        look.Position = new Vec2(4, 3);      // Security
        cop.Position = new Vec2(6, 3);       // Security, disguised as `look`
        cop.DisguiseCooldown = 0;
        Check(m.Disguise(cop.Id).Ok, "disguise");
        Run(m, 16);
        caller.Position = m.Map.MeetingTable;
        Check(m.Huddle(caller.Id).Ok, "huddle");

        Check(m.AnswerAlibi(a.Id, "Vault").Ok && m.Meeting!.Alibis[a.Id].Check == "confirmed", "the truth is confirmed");
        Check(m.AnswerAlibi(b.Id, "Lobby").Ok && m.Meeting!.Alibis[b.Id].Check == "contradicted", "a lie is caught");
        Check(m.AnswerAlibi(cop.Id, "Security").Ok && m.Meeting!.Alibis[cop.Id].Check == "missing",
              "a disguised cop never appears on camera as themselves");
        Check(m.AnswerAlibi(look.Id, "Security").Ok && m.Meeting!.Alibis[look.Id].Check == "confirmed", "the copied player is fine");
        Check(!m.AnswerAlibi(a.Id, "Lobby").Ok, "one answer each");
        Check(!m.AnswerAlibi(caller.Id, "Mars").Ok, "only real rooms");
        var json = JsonSerializer.Serialize(Views.For(m, a.Id));
        Check(!json.Contains("TrueRoom") && !json.Contains("trueRoom"), "the true answers are never sent");

        // After a wipe, the tapes can't check anything.
        foreach (var p in m.Players.Where(p => p.Alive)) m.CastVote(p.Id, -1);
        Run(m, Rules.ResultSeconds + 0.1);
        ParkEveryone(m);
        cop.WipeCooldown = 0;
        cop.Position = m.Map.CctvConsole;
        Run(m, 16);
        m.Wipe(cop.Id);
        a.Position = m.Map.MeetingTable;
        Check(m.Huddle(a.Id).Ok, "second huddle");
        m.AnswerAlibi(b.Id, "Server Room");
        Check(m.Meeting!.Alibis[b.Id].Check == "wiped", "wiped tapes can't confirm anything");
        return Task.CompletedTask;
    }

    public static Task Rumors()
    {
        var m = Game(6);
        ParkEveryone(m);
        var spots = new[] { new Vec2(6, 3), new Vec2(20, 3), new Vec2(33, 4), new Vec2(20, 21), new Vec2(33, 22), new Vec2(5, 21) };
        for (int i = 0; i < 6; i++) m.Players[i].Position = spots[i];
        Run(m, 25);
        var caller = m.Players[2];
        caller.Position = m.Map.MeetingTable;
        m.Huddle(caller.Id);
        var rumors = m.Meeting!.Rumors.ToList();
        Check(rumors.Count == 2, $"two rumors per meeting (got {rumors.Count})");
        foreach (var r in rumors)
        {
            var who = m.Players.First(p => r.Contains($"saw {p.Name} "));
            int i = m.Players.IndexOf(who);
            Check(r.Contains(m.Map.RoomAt(spots[i])), $"rumor should be true: {r}");
        }

        var cop = m.Players[0];
        Check(!m.FakeRumor(caller.Id, cop.Id, "Vault").Ok, "robbers can't fake rumors");
        Check(Views.For(m, cop.Id).Meeting!.CanRumor && !Views.For(m, caller.Id).Meeting!.CanRumor, "only the cop gets the rumor button");
        Check(m.FakeRumor(cop.Id, caller.Id, "Vault").Ok, "the cop spreads a rumor");
        Check(m.Meeting.Rumors.Count == 3 && m.Meeting.Rumors.Any(r => r.Contains($"saw {caller.Name} in the Vault")), "the fake joins the list");
        Check(!m.FakeRumor(cop.Id, caller.Id, "Garage").Ok, "one fake per meeting");
        return Task.CompletedTask;
    }

    public static Task RivalCrews()
    {
        var m = new Match(3);
        for (int i = 0; i < 7; i++) m.AddPlayer("P" + i);
        Check(!m.SetRivalCrews(m.Players[1].Id, true).Ok, "only the host picks the mode");
        Check(m.SetRivalCrews(m.HostId!.Value, true).Ok, "host turns on Rival Crews");
        Check(!m.Start(m.HostId.Value).Ok, "Rival Crews needs 8 players");
        m.AddPlayer("P7");
        Check(m.Start(m.HostId.Value).Ok, "start with 8");
        for (int t = 0; t < 2; t++)
            Check(m.Players.Count(p => p.Team == t && p.Role == Role.Cop) == 1 && m.CrewOf(t).Count() == 3,
                  $"crew {t} should have 3 robbers and one hidden cop");
        Check(Views.For(m, m.Players[0].Id).Heist.Crews.Count == 2, "both crews are on the scoreboard");

        ParkEveryone(m);
        var crew1 = m.CrewOf(1).ToList();
        var crew0 = m.CrewOf(0).ToList();
        crew0[0].Position = m.Map.VaultConsoles[0];
        crew1[0].Position = m.Map.VaultConsoles[1];
        m.SetInput(crew0[0].Id, new PlayerInput { Use = true });
        m.SetInput(crew1[0].Id, new PlayerInput { Use = true });
        Run(m, Rules.VaultSeconds + 0.2);
        Check(m.VaultOpen, "the crews share one vault");
        ParkEveryone(m);

        crew0[0].Carrying = true;
        DropAtVan(m, crew0[0]);
        Check(m.Loot(0) == 1 && m.Loot(1) == 0, "loot counts per crew");

        foreach (var t in crew1.SelectMany(p => p.Tasks)) t.Progress = t.Spot.Seconds;
        for (int i = 0; i < m.LootTarget(1); i++) { crew1[1].Carrying = true; DropAtVan(m, crew1[1]); }
        ParkEveryone(m);
        Run(m, 0.1);
        Check(m.Getaway?.Team == 1, "the Silver Crew starts its getaway");
        var garage = m.Map.Garage;
        foreach (var p in crew1) p.Position = new Vec2(garage.X + 4, garage.Y + 3);
        Run(m, 0.2);
        Check(m.Outcome is { Winner: Role.Robber, Team: 1 }, "the Silver Crew wins alone");
        return Task.CompletedTask;
    }
}

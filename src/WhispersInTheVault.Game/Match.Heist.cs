namespace WhispersInTheVault.Game;

/// <summary>Everything the crew does: tasks, the two-person vault door, carrying gold, rescues and the getaway.</summary>
public sealed partial class Match
{
    private readonly int[] _loot = new int[2];

    public double VaultProgress { get; private set; }
    public bool VaultOpen { get; private set; }
    public (int Team, double Left)? Getaway { get; private set; }

    public int Loot(int team) => _loot[team];
    public int LootTarget(int team) => Rules.LootTarget(CrewOf(team).Count());

    /// <summary>Share of a crew's tasks that are finished, from 0 to 1.</summary>
    public double TaskProgress(int team = 0)
    {
        var tasks = CrewOf(team).SelectMany(p => p.Tasks).ToList();
        return tasks.Count == 0 ? 0 : tasks.Count(t => t.Done) / (double)tasks.Count;
    }

    /// <summary>Tasks, loot and the vault all done: the crew is ready to run.</summary>
    public bool HeistReady(int team) => VaultOpen && TaskProgress(team) >= 1 && _loot[team] >= LootTarget(team);

    private void ResetHeist()
    {
        _loot[0] = _loot[1] = 0;
        VaultProgress = 0;
        VaultOpen = false;
        Getaway = null;
    }

    /// <summary>What holding "use" would do for this player right now, or null.</summary>
    public string? UseTarget(Player p)
    {
        if (Phase != Phase.Playing || p.Detained || p.Escaped) return null;
        bool near(Vec2 spot) => p.Position.DistanceTo(spot) <= Rules.UseRange;
        if (p.Alive)
        {
            if (AlarmLeft != null && near(Map.AlarmPanel)) return "alarm";
            var cuffed = p.Role == Role.Robber ? Players.FirstOrDefault(q => q.Detained && q.Id != p.Id && near(q.Position)) : null;
            if (cuffed != null) return "rescue:" + cuffed.Id;
            if (!VaultOpen)
                for (int i = 0; i < Map.VaultConsoles.Length; i++)
                    if (near(Map.VaultConsoles[i])) return "vault:" + i;
            if (VaultOpen && !p.Carrying && near(Map.GoldPile)) return "pickup";
            if (p.Carrying && near(Map.VanDrop)) return "drop";
            if (p.Carrying && p.Role == Role.Cop && near(Map.Stash)) return "stash";
        }
        var task = p.Tasks.FirstOrDefault(t => !t.Done && near(t.Spot.Position));
        return task != null ? "task:" + task.Spot.Id : null;
    }

    public string? UseLabel(Player p)
    {
        var target = UseTarget(p);
        if (target == null) return null;
        var parts = target.Split(':');
        return parts[0] switch
        {
            "alarm" => "Fix the alarm",
            "rescue" => "Free " + Find(int.Parse(parts[1]))!.Name,
            "vault" => "Open the vault (2 people)",
            "pickup" => "Grab gold",
            "drop" => "Load the gold",
            "stash" => "Stash the gold",
            "task" => p.Tasks.First(t => t.Spot.Id == parts[1]).Spot.Name,
            _ => null,
        };
    }

    private void TickUse(double dt)
    {
        var vaultHolders = new List<Player>[] { new(), new() };
        foreach (var p in Players)
        {
            var target = p.Input.Use ? UseTarget(p) : null;
            if (target != p.HandTarget)
            {
                p.HandTarget = target;
                p.HandProgress = 0;
            }
            if (target == null) continue;
            var parts = target.Split(':');
            switch (parts[0])
            {
                case "alarm":
                    break;  // handled by TickAlarm
                case "rescue":
                    var victim = Find(int.Parse(parts[1]))!;
                    victim.RescueProgress += dt;
                    if (victim.RescueProgress >= Rules.RescueSeconds)
                    {
                        victim.Caught = false;
                        victim.DetainLeft = victim.RescueProgress = 0;
                        Markers.RemoveAll(m => m.VictimId == victim.Id);
                        Log($"{p.Name} freed {victim.Name} from the handcuffs!");
                    }
                    break;
                case "vault":
                    vaultHolders[int.Parse(parts[1])].Add(p);
                    break;
                case "pickup":
                    if ((p.HandProgress += dt) >= Rules.GoldPickupSeconds)
                    {
                        p.Carrying = true;
                        p.HandTarget = null;
                    }
                    break;
                case "drop":
                    if ((p.HandProgress += dt) >= Rules.GoldDropSeconds)
                    {
                        p.Carrying = false;
                        p.HandTarget = null;
                        _loot[p.Team]++;
                        if (_loot[p.Team] == LootTarget(p.Team))
                            Log(RivalCrews ? $"The {Rules.CrewNames[p.Team]} has all its gold!" : "The van is full of gold!");
                    }
                    break;
                case "stash":
                    if ((p.HandProgress += dt) >= Rules.GoldDropSeconds)
                    {
                        p.Carrying = false;
                        p.HandTarget = null;
                        PoliceStash++;
                    }
                    break;
                case "task":
                    // No announcement when a task is done: it would give a cop away,
                    // because a cop's tasks never count.
                    var task = p.Tasks.First(t => t.Spot.Id == parts[1]);
                    task.Progress = Math.Min(task.Spot.Seconds, task.Progress + dt);
                    break;
            }
        }

        // The vault door needs one person at each console at the same time.
        // A cop helping secretly makes it go at half speed.
        foreach (var p in Players.Where(p => p.Detained))
            if (!Players.Any(q => q.HandTarget == "rescue:" + p.Id)) p.RescueProgress = 0;
        if (!VaultOpen && vaultHolders[0].Count > 0 && vaultHolders[1].Count > 0)
        {
            bool copHelping = vaultHolders[0].Concat(vaultHolders[1]).Any(p => p.Role == Role.Cop);
            VaultProgress += dt * (copHelping ? 0.5 : 1);
            if (VaultProgress >= Rules.VaultSeconds)
            {
                VaultOpen = true;
                Log("The vault door swung open! Carry the gold to the van.");
            }
        }
    }

    private void TickDetentions(double dt)
    {
        foreach (var p in Players.Where(p => p.Detained))
        {
            p.DetainLeft -= dt;
            if (p.DetainLeft <= 0)
            {
                p.DetainLeft = 0;
                p.RescueProgress = 0;
                Log($"{p.Name} was taken away by the police.");
            }
        }
    }

    private void TickGetaway(double dt)
    {
        if (Getaway is not { } g)
        {
            for (int t = 0; t < Crews; t++)
                if (HeistReady(t))
                {
                    Getaway = (t, Rules.GetawaySeconds);
                    Log(RivalCrews
                        ? $"The {Rules.CrewNames[t]} has everything! Getaway in 30 seconds!"
                        : "Everything is done! Everyone to the getaway van in the Garage!");
                    break;
                }
            return;
        }

        var garage = Map.Garage;
        var crew = CrewOf(g.Team).Where(p => p.InPlay).ToList();
        foreach (var p in crew.Where(p => p.Alive && !p.Escaped))
            if (p.Position.X >= garage.X && p.Position.X < garage.X + garage.Width &&
                p.Position.Y >= garage.Y && p.Position.Y < garage.Y + garage.Height)
            {
                p.Escaped = true;
                p.Input = default;
                Log($"{p.Name} jumped into the van!");
            }

        double left = g.Left - dt;
        Getaway = (g.Team, left);
        int escaped = crew.Count(p => p.Escaped);
        int needed = Math.Max(1, (int)Math.Ceiling(crew.Count / 2.0));
        bool everyoneIn = crew.Where(p => p.Alive).All(p => p.Escaped);
        if (escaped >= needed && (everyoneIn || left <= 0))
            Finish(Role.Robber, RivalCrews ? $"The {Rules.CrewNames[g.Team]} got away with the gold!" : "The crew got away with the gold!",
                   RivalCrews ? g.Team : null);
        else if (left <= 0)
            Finish(Role.Cop, "The police cornered the crew before the getaway.");
    }
}

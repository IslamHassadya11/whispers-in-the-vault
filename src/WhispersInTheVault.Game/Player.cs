namespace WhispersInTheVault.Game;

public enum Role { Robber, Cop }

/// <summary>What a player is pressing right now. Humans send it every frame; bots set it themselves.</summary>
public struct PlayerInput
{
    public Vec2 Move;  // direction, any length; it is normalized
    public bool Use;   // holding the "use" key: tasks, consoles, gold, rescues, the alarm
}

public sealed class AssignedTask
{
    public required TaskSpot Spot { get; init; }
    public double Progress { get; set; }  // seconds held so far
    public bool Done => Progress >= Spot.Seconds;
}

/// <summary>A private message only one player sees (a rumor heard, a fingerprint result...).</summary>
public sealed record InboxMessage(int Seq, string Text);

public sealed class Player
{
    public required int Id { get; init; }
    public required string Name { get; set; }
    public required string Color { get; init; }
    public bool IsBot { get; set; }
    public bool Connected { get; set; } = true;

    public Role Role { get; set; } = Role.Robber;
    public int Team { get; set; }  // crew 0 or 1 (always 0 outside Rival Crews)
    public Vec2 Position { get; set; }
    public PlayerInput Input { get; set; }
    public List<AssignedTask> Tasks { get; } = new();

    /// <summary>Arrested. For a while they sit in handcuffs and can be rescued; after that they are a ghost.</summary>
    public bool Caught { get; set; }
    public double DetainLeft { get; set; }
    public double RescueProgress { get; set; }
    public bool Detained => Caught && DetainLeft > 0;
    public bool Ejected { get; set; }
    public bool Escaped { get; set; }
    public bool Alive => !Caught && !Ejected;
    /// <summary>Still counts for their crew: free, or cuffed but not yet taken away.</summary>
    public bool InPlay => !Ejected && (!Caught || Detained);

    public bool Carrying { get; set; }
    public string? HandTarget { get; set; }  // what the "use" timer is counting for
    public double HandProgress { get; set; }

    public double ArrestCooldown { get; set; }
    public double SabotageCooldown { get; set; }
    public double SwipeCooldown { get; set; }
    public double DisguiseCooldown { get; set; }
    public double PowerCutCooldown { get; set; }
    public double LockCooldown { get; set; }
    public double RadioCooldown { get; set; }
    public double PlantCooldown { get; set; }
    public double WipeCooldown { get; set; }
    public int? DisguiseAs { get; set; }
    public double DisguiseLeft { get; set; }

    public bool HuddleUsed { get; set; }
    public int? Vote { get; set; }  // player id, or -1 for skip
    public bool HasVoted { get; set; }
    public string? CurrentDoor { get; set; }
    public HashSet<int> Scanned { get; } = new();

    public List<InboxMessage> Inbox { get; } = new();
}

/// <summary>Handcuffs left where a robber was arrested.</summary>
public sealed class CaughtMarker
{
    public required int VictimId { get; init; }
    public required Vec2 Position { get; init; }
    public int? CopId { get; init; }         // null for a police raid
    /// <summary>Who saw it, and who they think did it (a disguised cop looks like someone else).</summary>
    public required IReadOnlyList<(int Witness, int SeenAs)> Witnesses { get; init; }
    public int? PrintsOf { get; set; }       // whose fingerprints are on the cuffs
    public bool Planted { get; set; }
    public bool Raid => CopId == null;
}

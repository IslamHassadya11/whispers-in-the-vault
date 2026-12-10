namespace WhispersInTheVault.Game;

public enum Role { Robber, Cop }

/// <summary>What a player is pressing right now. Humans send it every frame; bots set it themselves.</summary>
public struct PlayerInput
{
    public Vec2 Move;  // direction, any length; it is normalized
    public bool Use;   // holding the "use" key: do a task or fix the alarm
}

public sealed class AssignedTask
{
    public required TaskSpot Spot { get; init; }
    public double Progress { get; set; }  // seconds held so far
    public bool Done => Progress >= Spot.Seconds;
}

public sealed class Player
{
    public required int Id { get; init; }
    public required string Name { get; set; }
    public required string Color { get; init; }
    public bool IsBot { get; set; }
    public bool Connected { get; set; } = true;

    public Role Role { get; set; } = Role.Robber;
    public Vec2 Position { get; set; }
    public PlayerInput Input { get; set; }
    public List<AssignedTask> Tasks { get; } = new();

    /// <summary>Caught by a cop (or voted out). Caught players keep playing as ghosts.</summary>
    public bool Caught { get; set; }
    public bool Ejected { get; set; }
    public bool Alive => !Caught && !Ejected;

    public double ArrestCooldown { get; set; }
    public double SabotageCooldown { get; set; }
    public bool HuddleUsed { get; set; }
    public int? Vote { get; set; }  // player id, or -1 for skip
    public bool HasVoted { get; set; }
}

/// <summary>Where a robber was caught. Reporting it calls a meeting.</summary>
public sealed record CaughtMarker(int VictimId, Vec2 Position, int CopId, IReadOnlyList<int> Witnesses);

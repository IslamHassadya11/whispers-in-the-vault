namespace WhispersInTheVault.Game;

/// <summary>A position on the map, in tiles. (0, 0) is the top-left corner.</summary>
public readonly record struct Vec2(double X, double Y)
{
    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2 operator *(Vec2 a, double s) => new(a.X * s, a.Y * s);
    public double Length => Math.Sqrt(X * X + Y * Y);
    public double DistanceTo(Vec2 o) => (this - o).Length;
    public Vec2 Normalized() => Length > 1e-9 ? this * (1.0 / Length) : new Vec2(0, 0);
}

public sealed record RoomArea(string Name, int X, int Y, int Width, int Height);

public sealed record TaskSpot(string Id, string Name, string Room, Vec2 Position, double Seconds);

/// <summary>A doorway the cop can slam shut. The rectangle is in tiles.</summary>
public sealed record Door(string Name, int X, int Y, int Width, int Height)
{
    public Vec2 Center => new(X + Width / 2.0, Y + Height / 2.0);
    public bool Contains(Vec2 p) => p.X >= X && p.X < X + Width && p.Y >= Y && p.Y < Y + Height;
}

/// <summary>
/// The bank building: a grid of wall and floor tiles, the named rooms, the
/// places where tasks are done, and the shared spots (alarm panel, meeting table).
/// </summary>
public sealed class GameMap
{
    public const int Width = 40;
    public const int Height = 26;

    private readonly bool[,] _floor = new bool[Width, Height];
    private readonly HashSet<(int, int)> _blocked = new();

    public IReadOnlyList<RoomArea> Rooms { get; }
    public IReadOnlyList<TaskSpot> Tasks { get; }
    public Vec2 Spawn { get; } = new(20, 13);
    public Vec2 AlarmPanel { get; } = new(14.5, 11.5);
    public Vec2 MeetingTable { get; } = new(20, 13);
    public Vec2 GoldPile { get; } = new(34.5, 4.7);
    public Vec2 VanDrop { get; } = new(33, 22.4);
    public Vec2[] VaultConsoles { get; } = { new(31.2, 2.1), new(34.8, 2.1) };
    public Vec2 CctvConsole { get; } = new(6.5, 2.8);
    public Vec2 DoorLogConsole { get; } = new(10.3, 2.6);
    public Vec2 Stash { get; } = new(24.6, 23.7);
    public IReadOnlyList<Door> Doors { get; }
    public RoomArea Garage => Rooms.First(r => r.Name == "Garage");

    public GameMap()
    {
        Rooms = new List<RoomArea>
        {
            new("Security", 1, 1, 11, 6),
            new("Manager's Office", 14, 1, 12, 6),
            new("Vault", 28, 1, 11, 6),
            new("Lobby", 13, 11, 14, 4),
            new("Server Room", 1, 19, 11, 6),
            new("Locker Room", 14, 19, 12, 6),
            new("Garage", 28, 19, 11, 6),
        };
        foreach (var r in Rooms) Carve(r.X, r.Y, r.Width, r.Height);

        Carve(1, 8, 38, 2);    // upper hallway
        Carve(1, 16, 38, 2);   // lower hallway
        Carve(1, 8, 2, 10);    // west corridor
        Carve(37, 8, 2, 10);   // east corridor
        foreach (int x in new[] { 5, 19, 32 })
        {
            Carve(x, 7, 2, 1);   // doors from the top rooms
            Carve(x, 18, 2, 1);  // doors from the bottom rooms
        }
        Carve(19, 10, 2, 1);   // lobby north door
        Carve(19, 15, 2, 1);   // lobby south door
        Doors = new List<Door>
        {
            new("Security door", 5, 7, 2, 1), new("Office door", 19, 7, 2, 1), new("Vault door", 32, 7, 2, 1),
            new("Server Room door", 5, 18, 2, 1), new("Locker Room door", 19, 18, 2, 1), new("Garage door", 32, 18, 2, 1),
            new("Lobby north door", 19, 10, 2, 1), new("Lobby south door", 19, 15, 2, 1),
        };

        Tasks = new List<TaskSpot>
        {
            new("cameras", "Cut the cameras", "Security", new(3.5, 2.5), 6),
            new("feed", "Loop the camera feed", "Security", new(9.5, 5.5), 5),
            new("code", "Find the vault code", "Manager's Office", new(16.5, 2.5), 5),
            new("keycard", "Copy the keycard", "Manager's Office", new(23.5, 5.5), 6),
            new("safe", "Crack the safe", "Vault", new(36.5, 2.5), 8),
            new("gold", "Bag the gold", "Vault", new(30.5, 5.5), 6),
            new("alarm", "Hack the alarm system", "Server Room", new(3.5, 23.5), 7),
            new("logs", "Wipe the logs", "Server Room", new(9.5, 20.5), 5),
            new("disguise", "Change into a disguise", "Locker Room", new(16.5, 23.5), 5),
            new("tools", "Grab the tools", "Locker Room", new(23.5, 20.5), 5),
            new("fuel", "Fuel the getaway van", "Garage", new(36.5, 23.5), 6),
            new("load", "Load the van", "Garage", new(30.5, 20.5), 6),
        };
    }

    private void Carve(int x, int y, int w, int h)
    {
        for (int i = x; i < x + w; i++)
            for (int j = y; j < y + h; j++)
                _floor[i, j] = true;
    }

    public bool IsFloor(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height && _floor[x, y] && !_blocked.Contains((x, y));

    /// <summary>Shuts or opens a door: its tiles stop being walkable while it is locked.</summary>
    public void SetLocked(Door door, bool locked)
    {
        for (int x = door.X; x < door.X + door.Width; x++)
            for (int y = door.Y; y < door.Y + door.Height; y++)
                if (locked) _blocked.Add((x, y));
                else _blocked.Remove((x, y));
    }

    public Door? DoorAt(Vec2 p) => Doors.FirstOrDefault(d => d.Contains(p));

    public string RoomAt(Vec2 p) =>
        Rooms.FirstOrDefault(r => p.X >= r.X && p.X < r.X + r.Width && p.Y >= r.Y && p.Y < r.Y + r.Height)?.Name
        ?? "Hallway";

    /// <summary>True if a circle of the given radius at p overlaps no wall.</summary>
    public bool Fits(Vec2 p, double radius)
    {
        for (int x = (int)Math.Floor(p.X - radius); x <= (int)Math.Floor(p.X + radius); x++)
            for (int y = (int)Math.Floor(p.Y - radius); y <= (int)Math.Floor(p.Y + radius); y++)
            {
                if (IsFloor(x, y)) continue;
                // Closest point of the wall tile to the circle's center.
                double cx = Math.Clamp(p.X, x, x + 1), cy = Math.Clamp(p.Y, y, y + 1);
                double dx = p.X - cx, dy = p.Y - cy;
                if (dx * dx + dy * dy < radius * radius) return false;
            }
        return true;
    }

    /// <summary>
    /// Shortest route between two floor tiles (breadth-first search, 4 directions).
    /// Returns the tile centers to walk through, or an empty list if there is no route.
    /// </summary>
    public List<Vec2> FindPath(Vec2 from, Vec2 to)
    {
        var start = ((int)from.X, (int)from.Y);
        var goal = ((int)to.X, (int)to.Y);
        if (!IsFloor(goal.Item1, goal.Item2) || !IsFloor(start.Item1, start.Item2)) return new();

        var cameFrom = new Dictionary<(int, int), (int, int)> { [start] = start };
        var queue = new Queue<(int, int)>();
        queue.Enqueue(start);
        (int, int)[] steps = { (1, 0), (-1, 0), (0, 1), (0, -1) };
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (cur == goal) break;
            foreach (var (dx, dy) in steps)
            {
                var next = (cur.Item1 + dx, cur.Item2 + dy);
                if (IsFloor(next.Item1, next.Item2) && cameFrom.TryAdd(next, cur)) queue.Enqueue(next);
            }
        }
        if (!cameFrom.ContainsKey(goal)) return new();

        var path = new List<Vec2>();
        for (var t = goal; t != start; t = cameFrom[t]) path.Add(new Vec2(t.Item1 + 0.5, t.Item2 + 0.5));
        path.Reverse();
        return path;
    }

    /// <summary>Rows of the map as text ('#' wall, '.' floor), sent to clients once.</summary>
    public string[] ToRows()
    {
        var rows = new string[Height];
        for (int y = 0; y < Height; y++)
        {
            var chars = new char[Width];
            for (int x = 0; x < Width; x++) chars[x] = _floor[x, y] ? '.' : '#';
            rows[y] = new string(chars);
        }
        return rows;
    }
}

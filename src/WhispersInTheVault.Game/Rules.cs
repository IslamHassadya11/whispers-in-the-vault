namespace WhispersInTheVault.Game;

/// <summary>Every tunable number of the game in one place.</summary>
public static class Rules
{
    public const int MinPlayers = 4;
    public const int MaxPlayers = 10;
    public const int TasksPerPlayer = 5;

    public const double PlayerRadius = 0.35;   // tiles
    public const double Speed = 4.0;           // tiles per second
    public const double UseRange = 1.3;        // to do a task or fix the alarm
    public const double ArrestRange = 1.4;
    public const double ReportRange = 2.0;
    public const double HuddleRange = 2.5;
    public const double WitnessRange = 6.0;

    public const double FirstArrestCooldown = 8;
    public const double ArrestCooldown = 18;
    public const double FirstSabotageCooldown = 15;
    public const double SabotageCooldown = 35;
    public const double AlarmSeconds = 40;     // police arrive if nobody fixes it in time
    public const double AlarmFixSeconds = 3;

    public const double MeetingSeconds = 45;
    public const double ResultSeconds = 5;
    public const int MaxChatLength = 140;

    public static int CopsFor(int players) => players >= 7 ? 2 : 1;

    public static readonly string[] Colors =
    {
        "#e6194b", "#3cb44b", "#4363d8", "#f58231", "#911eb4",
        "#42d4f4", "#f032e6", "#bfef45", "#fabed4", "#ffe119",
    };
}

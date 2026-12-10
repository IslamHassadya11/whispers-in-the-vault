namespace WhispersInTheVault.Game;

/// <summary>Every tunable number of the game in one place.</summary>
public static class Rules
{
    public const int MinPlayers = 4;
    public const int MinRivalPlayers = 8;
    public const int MaxPlayers = 10;
    public const int TasksPerPlayer = 5;

    public const double PlayerRadius = 0.35;   // tiles
    public const double Speed = 4.0;           // tiles per second
    public const double CarrySpeed = 0.75;     // a bag of gold slows you down to 75%
    public const double UseRange = 1.3;        // tasks, consoles, the alarm panel, gold, rescues
    public const double ArrestRange = 1.4;
    public const double ReportRange = 2.0;
    public const double HuddleRange = 2.5;
    public const double WitnessRange = 6.0;

    // Arrests and rescues.
    public const double FirstArrestCooldown = 8;
    public const double DetainSeconds = 20;    // a cuffed robber can be rescued for this long
    public const double RescueSeconds = 4;

    // The alarm.
    public const double FirstSabotageCooldown = 15;
    public const double SabotageCooldown = 35;
    public const double AlarmSeconds = 40;
    public const double AlarmFixSeconds = 3;

    // The heist: vault door, gold and the getaway.
    public const double VaultSeconds = 8;       // needs two people at once
    public const double GoldPickupSeconds = 1.5;
    public const double GoldDropSeconds = 1.5;
    public const double GetawaySeconds = 30;
    public const int StashTarget = 3;           // gold bags the cop must stash to win
    public static int LootTarget(int robbersInCrew) => Math.Max(3, robbersInCrew + 1);

    // Cop tricks.
    public const double SwipeCooldown = 20;
    public const double DisguiseSeconds = 12;
    public const double DisguiseCooldown = 40;
    public const double DisguiseRange = 4;
    public const double PowerCutSeconds = 25;
    public const double PowerCutCooldown = 45;
    public const double FlashlightRange = 3;
    public const double LockSeconds = 10;
    public const double LockCooldown = 45;
    public const double LockRange = 2.5;
    public const double RaidDelay = 15;
    public const double RadioCooldown = 60;
    public const double RadioHearRange = 5;
    public const double PlantCooldown = 30;
    public const double WipeCooldown = 40;

    // Evidence.
    public const double HistoryInterval = 0.5;
    public const double HistorySeconds = 30;
    public const double AlibiSecondsAgo = 15;
    public const double RumorSecondsAgo = 20;
    public const double FactCheckChance = 0.5;

    public const double MeetingSeconds = 50;
    public const double ResultSeconds = 5;
    public const int MaxChatLength = 140;

    public static int CopsFor(int players, bool rival) => rival || players >= 8 ? 2 : 1;
    /// <summary>
    /// Seconds between arrests, by the number of players at the start. Small crews
    /// get a slower cop; with two cops each one waits longer. Tuned with bot games.
    /// </summary>
    public static readonly double[] ArrestCooldownByPlayers = { 0, 0, 0, 0, 60, 25, 11, 7, 38, 21, 15 };

    public static readonly string[] Colors =
    {
        "#e6194b", "#3cb44b", "#4363d8", "#f58231", "#911eb4",
        "#42d4f4", "#f032e6", "#bfef45", "#fabed4", "#ffe119",
    };

    /// <summary>The rough color a fingerprint hint gives away. Some colors share a family on purpose.</summary>
    public static string ColorFamily(string color) => color switch
    {
        "#e6194b" => "red",
        "#3cb44b" or "#bfef45" => "green",
        "#4363d8" or "#42d4f4" => "blue",
        "#f58231" or "#ffe119" => "yellow or orange",
        "#911eb4" or "#f032e6" or "#fabed4" => "pink or purple",
        _ => "an unknown color",
    };

    public static readonly string[] CrewNames = { "Gold Crew", "Silver Crew" };
}

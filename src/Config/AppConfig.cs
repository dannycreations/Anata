namespace Anata.Config;

internal sealed class AppConfig
{
    public bool[] AttackTypeEnable { get; set; } = [true, false];

    public bool BuilderBase { get; set; }

    public string AttackScriptPath { get; set; } = "";

    public bool StopAtkNoLootEnable { get; set; } = true;

    public int StopAtkNoLootTime { get; set; } = 20;

    public bool StopAtkNoResources { get; set; }

    public bool StopAtkOneStar { get; set; }

    public bool StopAtkTwoStars { get; set; }

    public bool StopAtkPctHigherEnable { get; set; }

    public int StopAtkPctHigherAmt { get; set; } = 50;

    public bool StopAtkPctNoChangeEnable { get; set; }

    public int StopAtkPctNoChangeTime { get; set; } = 15;

    public int[] FilterMinGold { get; set; } = [];

    public int[] FilterMinElixir { get; set; } = [];

    public int[] FilterMinDarkElixir { get; set; } = [];

    public int[] FilterMatchType { get; set; } = [1];

    public int CollectorMatchesMin { get; set; } = 3;

    public string EmulatorPath { get; set; } = @"C:\Program Files\BlueStacks_nxt\HD-Player.exe";

    private string _emulatorInstance = "Pie64";

    public string EmulatorInstance
    {
        get => _emulatorInstance;
        set => _emulatorInstance = (value ?? string.Empty).Trim();
    }

    public string AdbPath { get; set; } = "adb.exe";

    public int LogRetentionDays { get; set; } = 7;

    public int LogMaxSizeMb { get; set; } = 10;

    public bool BattleOptionsMonitoring { get; set; } = true;
}

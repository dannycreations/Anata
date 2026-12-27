using System.Text;

namespace Anata.Core;

internal static class AppConstants
{
    public static readonly string GamePackage = Encoding.UTF8.GetString(
        Convert.FromHexString("636f6d2e737570657263656c6c2e636c6173686f66636c616e73")
    );
    public static readonly string GameActivity = Encoding.UTF8.GetString(
        Convert.FromHexString("636f6d2e737570657263656c6c2e746974616e2e47616d65417070")
    );

    public const string MinitouchRemotePath = "/data/local/tmp/minitouch";
    public const string MinitouchAssetsDirectory = "Assets/Minitouch";

    public const int DisplayFps = 23;
    public const int DisplayDpi = 160;
    public const int ScreenWidth = 860;
    public const int ScreenHeight = 732;

    public const int DelayMs = 250;
    public const int Delay2Ms = 500;
    public const int Delay3Ms = 1000;
    public const int Delay4Ms = 5_000;

    public const int TimeoutMs = 10_000;
    public const int Timeout2Ms = 20_000;
    public const int Timeout3Ms = 30_000;
    public const int Timeout4Ms = 60_000;
    public const int Timeout5Ms = 120_000;
    public const int Timeout6Ms = 180_000;
}

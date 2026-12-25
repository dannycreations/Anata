using System.Text;
using Anata.Core;

namespace Anata.Android;

internal static class AndroidConstants
{
    public static readonly string GamePackage = Encoding.UTF8.GetString(
        Convert.FromHexString("636f6d2e737570657263656c6c2e636c6173686f66636c616e73")
    );
    public static readonly string GameActivity = Encoding.UTF8.GetString(
        Convert.FromHexString("636f6d2e737570657263656c6c2e746974616e2e47616d65417070")
    );

    public const string MinitouchRemotePath = "/data/local/tmp/minitouch";

    public const string MinitouchAssetsDirectory = "Assets/Minitouch";

    public const int DisplayFps = 20;

    public const int DisplayDpi = 160;

    public const int ScreenWidth = 860;

    public const int ScreenHeight = 732;

    public const int DefaultTapDelayMs = 120;
}

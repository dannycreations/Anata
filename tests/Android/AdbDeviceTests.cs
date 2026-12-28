using Anata.Android;
using Xunit;

namespace Anata.Tests;

public sealed class AdbDeviceTests
{
    [Theory]
    [InlineData("adb.exe: device '127.0.0.1:5575' not found", "127.0.0.1:5575", true)]
    [InlineData("error: device '127.0.0.1:5575' not found", "127.0.0.1:5575", true)]
    [InlineData("error: device offline", "127.0.0.1:5575", true)]
    [InlineData("error: device not found", "127.0.0.1:5575", true)]
    [InlineData("adb.exe: no devices/emulators found", "127.0.0.1:5575", true)]
    [InlineData("error: no emulators found", "127.0.0.1:5575", true)]
    [InlineData("error: no devices found", "127.0.0.1:5575", true)]
    [InlineData("error: closed", "127.0.0.1:5575", true)]
    [InlineData("adb.exe: device '127.0.0.1:5555' not found", "127.0.0.1:5575", false)]
    [InlineData("sh: input: not found", "127.0.0.1:5575", false)]
    [InlineData(
        "cat: /data/local/tmp/minitouch: No such file or directory",
        "127.0.0.1:5575",
        false
    )]
    [InlineData("", "127.0.0.1:5575", false)]
    public void IsOfflineError_MatchesAdbTransportLossErrors(
        string stderr,
        string serial,
        bool expected
    )
    {
        Assert.Equal(expected, AdbDevice.IsOfflineError(stderr, serial));
    }
}

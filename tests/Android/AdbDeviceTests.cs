using Anata.Android;
using Xunit;

namespace Anata.Tests;

public sealed class AdbDeviceTests
{
    [Theory]
    [InlineData(0, "device\r\n", "", AdbConnectionState.Online)]
    [InlineData(0, "device", "", AdbConnectionState.Online)]
    [InlineData(0, "offline\n", "", AdbConnectionState.Offline)]
    [InlineData(1, "", "error: device offline\n", AdbConnectionState.Offline)]
    [InlineData(1, "", "adb.exe: device offline", AdbConnectionState.Offline)]
    [InlineData(1, "", "error: device '127.0.0.1:5565' offline", AdbConnectionState.Offline)]
    [InlineData(1, "", "error: device still connecting\n", AdbConnectionState.Offline)]
    [InlineData(1, "", "error: device still authorizing\n", AdbConnectionState.Offline)]
    [InlineData(
        1,
        "",
        "error: device '127.0.0.1:5565' not found\n",
        AdbConnectionState.Disconnected
    )]
    [InlineData(1, "", "adb.exe: no devices/emulators found", AdbConnectionState.Disconnected)]
    [InlineData(1, "", "error: closed", AdbConnectionState.Disconnected)]
    [InlineData(1, "", "", AdbConnectionState.Disconnected)]
    [InlineData(1, "device", "", AdbConnectionState.Disconnected)]
    public void ParseConnectionState_ClassifiesAdbGetStateOutput(
        int exitCode,
        string stdout,
        string stderr,
        AdbConnectionState expected
    )
    {
        Assert.Equal(expected, AdbDevice.ParseConnectionState(exitCode, stdout, stderr));
    }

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

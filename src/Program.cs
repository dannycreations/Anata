using System.CommandLine;
using System.Runtime.InteropServices;
using Anata.Config;
using Anata.Core;
using Anata.Gui;
using Anata.Workflow;

namespace Anata;

public static class Program
{
    private const uint AttachParentProcess = 0xFFFFFFFF;
    private const int StdOutputHandle = -11;
    private const int StdErrorHandle = -12;
    private const uint FileTypeDisk = 0x0001;
    private const uint FileTypeChar = 0x0002;
    private const uint FileTypePipe = 0x0003;
    private const uint DuplicateSameAccess = 0x00000002;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetStdHandle(int nStdHandle, IntPtr hHandle);

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(IntPtr hFile);

    [DllImport("kernel32.dll")]
    private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DuplicateHandle(
        IntPtr hSourceProcessHandle,
        IntPtr hSourceHandle,
        IntPtr hTargetProcessHandle,
        out IntPtr lpTargetHandle,
        uint dwDesiredAccess,
        bool bInheritHandle,
        uint dwOptions
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    public static async Task<int> Main(string[] args)
    {
        using CancellationTokenSource cancellation = new();
        return await RunAsync(args, cancellation).ConfigureAwait(false);
    }

    private static void AttachConsoleIfAvailable()
    {
        var stdout = GetStdHandle(StdOutputHandle);
        var stderr = GetStdHandle(StdErrorHandle);
        var stdoutRedirected = IsRedirectedHandle(stdout);
        var stderrRedirected = IsRedirectedHandle(stderr);
        if (stdoutRedirected && stderrRedirected)
        {
            return;
        }

        // AttachConsole can overwrite or close existing standard handles, so duplicate
        // any redirected handle beforehand and restore it after attaching.
        var savedStdout = stdoutRedirected ? DuplicateStdHandle(stdout) : IntPtr.Zero;
        var savedStderr = stderrRedirected ? DuplicateStdHandle(stderr) : IntPtr.Zero;

        if (!AttachConsole(AttachParentProcess))
        {
            CloseIfValid(savedStdout);
            CloseIfValid(savedStderr);
            return;
        }

        if (savedStdout != IntPtr.Zero && savedStdout != InvalidHandleValue)
        {
            SetStdHandle(StdOutputHandle, savedStdout);
        }
        else if (!stdoutRedirected)
        {
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
        }

        if (savedStderr != IntPtr.Zero && savedStderr != InvalidHandleValue)
        {
            SetStdHandle(StdErrorHandle, savedStderr);
        }
        else if (!stderrRedirected)
        {
            Console.SetError(new StreamWriter(Console.OpenStandardError()) { AutoFlush = true });
        }
    }

    private static bool IsRedirectedHandle(IntPtr handle)
    {
        if (handle == IntPtr.Zero || handle == InvalidHandleValue)
        {
            return false;
        }

        var fileType = GetFileType(handle);
        return fileType is FileTypeDisk or FileTypePipe
            || (fileType == FileTypeChar && !GetConsoleMode(handle, out _));
    }

    private static IntPtr DuplicateStdHandle(IntPtr handle)
    {
        var process = GetCurrentProcess();
        return DuplicateHandle(
            process,
            handle,
            process,
            out var duplicate,
            dwDesiredAccess: 0,
            bInheritHandle: true,
            DuplicateSameAccess
        )
            ? duplicate
            : IntPtr.Zero;
    }

    private static void CloseIfValid(IntPtr handle)
    {
        if (handle != IntPtr.Zero && handle != InvalidHandleValue)
        {
            CloseHandle(handle);
        }
    }

    private static async Task<int> RunAsync(string[] args, CancellationTokenSource cancellation)
    {
        ConsoleCancelEventHandler? cancelHandler = null;
        try
        {
            if (args.Length == 0)
            {
                return await MainForm.RunGui(cancellation.Token).ConfigureAwait(false);
            }

            // WinExe has no console by default; attach whenever CLI arguments are supplied
            // so --help, --version, parse errors, and headless logs reach the caller's console.
            AttachConsoleIfAvailable();

            var rootOptions = new HeadlessOptions();
            var headless = new Option<bool>("--headless")
            {
                Description = "Run the bot cycle without the GUI.",
            };
            var root = CreateRootCommand(rootOptions, headless, cancellation.Token);

            var parseResult = root.Parse(args);
            if (parseResult.Errors.Count > 0)
            {
                foreach (var error in parseResult.Errors)
                {
                    Console.Error.WriteLine($"Error: {error.Message}");
                }
                return 1;
            }

            if (parseResult.GetValue(headless) || rootOptions.IsProvided(parseResult))
            {
                cancelHandler = (_, eventArgs) =>
                {
                    eventArgs.Cancel = true;
                    cancellation.Cancel();
                };
                Console.CancelKeyPress += cancelHandler;
            }

            return await parseResult
                .InvokeAsync(
                    new InvocationConfiguration { EnableDefaultExceptionHandler = false },
                    cancellation.Token
                )
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
        finally
        {
            if (cancelHandler is not null)
            {
                Console.CancelKeyPress -= cancelHandler;
            }
        }
    }

    private static RootCommand CreateRootCommand(
        HeadlessOptions rootOptions,
        Option<bool> headless,
        CancellationToken cancellationToken
    )
    {
        RootCommand root = new("Anata");
        root.HelpName = "anata";
        root.Add(headless);
        rootOptions.AddTo(root);
        root.SetAction(result =>
            result.GetValue(headless) || rootOptions.IsProvided(result)
                ? rootOptions.RunAsync(result, cancellationToken)
                : MainForm.RunGui(cancellationToken)
        );

        return root;
    }
}

internal sealed class HeadlessOptions
{
    private readonly Option<string?> _profiles = new("--profiles")
    {
        Description =
            "Profile folder name under Profiles/ (default: the last used profile, or 'default'). "
            + "Configuration is read from Profiles/<name>/config.ini.",
    };

    private readonly Option<string?> _serial = new("--serial")
    {
        Description =
            "ADB device serial (default: adb_port for EmulatorInstance in bluestacks.conf).",
    };

    private readonly Option<string?> _adb = new("--adb")
    {
        Description = "Path to the adb executable (default: adb.exe or value from config).",
    };

    private readonly Option<bool> _once = new("--once")
    {
        Description =
            "Run a single attack cycle, return to the home village, then stop the game, "
            + "close the emulator instance, and exit. "
            + "Cycles that end before an attack (search restart, out of gold) do not count.",
    };

    private readonly Option<bool> _builderBase = new("--bb")
    {
        Description =
            "Run the builder base attack cycle instead of the home village attack cycle. "
            + "The bot switches to the builder base by boat, attacks, and returns to the "
            + "home village when the run ends.",
    };

    public void AddTo(Command command)
    {
        command.Add(_profiles);
        command.Add(_serial);
        command.Add(_adb);
        command.Add(_once);
        command.Add(_builderBase);
    }

    public bool IsProvided(ParseResult result) =>
        result.GetResult(_profiles) is not null
        || result.GetResult(_serial) is not null
        || result.GetResult(_adb) is not null
        || result.GetResult(_once) is not null
        || result.GetResult(_builderBase) is not null;

    public async Task<int> RunAsync(ParseResult result, CancellationToken cancellationToken)
    {
        List<string> configWarnings = [];
        var (config, profileDirectory) = ProfileManager.Load(
            result.GetValue(_profiles),
            onWarning: configWarnings.Add
        );

        using Logger logger = new(
            Path.Combine(profileDirectory, ProfileManager.LogsDirectoryName),
            config.LogRetentionDays,
            config.LogMaxSizeMb
        );

        foreach (var warning in configWarnings)
        {
            logger.Warn(warning);
        }

        return await WorkflowRunner
            .RunProfileAsync(
                logger,
                config,
                result.GetValue(_once),
                result.GetValue(_builderBase),
                cancellationToken,
                adbPathOverride: result.GetValue(_adb),
                serialOverride: result.GetValue(_serial)
            )
            .ConfigureAwait(false);
    }
}

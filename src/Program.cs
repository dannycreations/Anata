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

    internal static bool TryApplyRootDirectory(string? rawRoot, out string? error)
    {
        if (string.IsNullOrWhiteSpace(rawRoot))
        {
            error = "Option '--root' requires a non-empty directory path.";
            return false;
        }

        string fullRoot;
        try
        {
            fullRoot = Path.GetFullPath(rawRoot);
        }
        catch (Exception ex)
            when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"Invalid '--root' path '{rawRoot}': {ex.Message}";
            return false;
        }

        if (!Directory.Exists(fullRoot))
        {
            error = $"Root directory not found: '{fullRoot}'.";
            return false;
        }

        AppConfig.SetRootDirectory(fullRoot);
        error = null;
        return true;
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
            var rootDirectory = new Option<string?>("--root")
            {
                Description =
                    "Root directory containing the Assets, CSV, and Profiles folders "
                    + "(default: the current working directory).",
            };
            var root = CreateRootCommand(rootOptions, headless, rootDirectory, cancellation.Token);

            var parseResult = root.Parse(args);
            if (parseResult.Errors.Count > 0)
            {
                foreach (var error in parseResult.Errors)
                {
                    Console.Error.WriteLine($"Error: {error.Message}");
                }
                return 1;
            }

            if (parseResult.GetValue(headless))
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
        Option<string?> rootDirectory,
        CancellationToken cancellationToken
    )
    {
        RootCommand root = new("Anata");
        root.HelpName = "anata";
        root.Add(headless);
        root.Add(rootDirectory);
        rootOptions.AddTo(root);
        root.SetAction(result =>
        {
            var isHeadless = result.GetValue(headless);
            if (!isHeadless)
            {
                var headlessOnly = rootOptions.GetProvidedNames(result);
                if (headlessOnly.Count > 0)
                {
                    Console.Error.WriteLine(
                        $"Error: Option(s) {string.Join(", ", headlessOnly)} can only be used with '--headless'."
                    );
                    return Task.FromResult(1);
                }
            }

            if (
                result.GetResult(rootDirectory) is { Implicit: false }
                && !TryApplyRootDirectory(result.GetValue(rootDirectory), out var error)
            )
            {
                Console.Error.WriteLine($"Error: {error}");
                return Task.FromResult(1);
            }

            return isHeadless
                ? rootOptions.RunAsync(result, cancellationToken)
                : MainForm.RunGui(cancellationToken);
        });

        return root;
    }
}

internal sealed class HeadlessOptions
{
    private readonly Option<string?> _profiles = new("--profiles")
    {
        Description =
            "Headless only. Profile folder name under Profiles/ (default: the last used "
            + "profile, or 'default'). Configuration is read from Profiles/<name>/config.ini.",
    };

    private readonly Option<bool> _once = new("--once")
    {
        Description =
            "Headless only. Run a single attack cycle, return to the home village, then stop "
            + "the game, close the emulator instance, and exit. "
            + "Cycles that end before an attack (search restart, out of gold) do not count.",
    };

    private readonly Option<bool> _builderBase = new("--bb")
    {
        Description =
            "Headless only. Run the builder base attack cycle instead of the home village attack cycle.",
    };

    public void AddTo(Command command)
    {
        command.Add(_profiles);
        command.Add(_once);
        command.Add(_builderBase);
    }

    public List<string> GetProvidedNames(ParseResult result)
    {
        List<string> provided = [];
        if (result.GetResult(_profiles) is { Implicit: false })
        {
            provided.Add("--profiles");
        }
        if (result.GetResult(_once) is { Implicit: false })
        {
            provided.Add("--once");
        }
        if (result.GetResult(_builderBase) is { Implicit: false })
        {
            provided.Add("--bb");
        }
        return provided;
    }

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
                runOnce: result.GetValue(_once),
                builderBase: result.GetValue(_builderBase),
                cancellationToken
            )
            .ConfigureAwait(false);
    }
}

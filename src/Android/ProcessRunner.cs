using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Anata.Android;

internal static class ProcessRunner
{
    private const uint CreateNoWindow = 0x08000000;
    private const uint StartfUseShowWindow = 0x00000001;
    private const uint StartfForceOffFeedback = 0x00000080;
    private const ushort SwShowNoActivate = 4;
    private const uint WaitObject0 = 0x00000000;
    private const uint WaitTimeout = 0x00000102;

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public uint Cb;
        public IntPtr LpReserved;
        public IntPtr LpDesktop;
        public IntPtr LpTitle;
        public uint DwX;
        public uint DwY;
        public uint DwXSize;
        public uint DwYSize;
        public uint DwXCountChars;
        public uint DwYCountChars;
        public uint DwFillAttribute;
        public uint DwFlags;
        public ushort WShowWindow;
        public ushort CbReserved2;
        public IntPtr LpReserved2;
        public IntPtr HStdInput;
        public IntPtr HStdOutput;
        public IntPtr HStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr HProcess;
        public IntPtr HThread;
        public uint DwProcessId;
        public uint DwThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(
        string? lpApplicationName,
        char[] lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref StartupInfo lpStartupInfo,
        out ProcessInformation lpProcessInformation
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle hProcess, out int lpExitCode);

    internal sealed class LaunchedProcess : IDisposable
    {
        private readonly SafeProcessHandle _handle;

        public int ProcessId { get; }

        internal LaunchedProcess(IntPtr processHandle, IntPtr threadHandle, uint processId)
        {
            _handle = new SafeProcessHandle(processHandle, ownsHandle: true);
            if (threadHandle != IntPtr.Zero)
            {
                CloseHandle(threadHandle);
            }

            ProcessId = unchecked((int)processId);
        }

        public bool HasExited
        {
            get
            {
                var waitResult = WaitForSingleObject(_handle, 0);
                return waitResult switch
                {
                    WaitObject0 => true,
                    WaitTimeout => false,
                    _ => throw new Win32Exception(Marshal.GetLastWin32Error()),
                };
            }
        }

        public int ExitCode =>
            GetExitCodeProcess(_handle, out var exitCode)
                ? exitCode
                : throw new Win32Exception(Marshal.GetLastWin32Error());

        public void Dispose() => _handle.Dispose();
    }

    internal static async Task<(string Stdout, string Stderr, int ExitCode)> RunCaptureAsync(
        string executable,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using Process process = Start(executable, arguments, redirectStandardInput: false);
        using var registration = cancellationToken.Register(
            static state => KillProcess((Process)state!),
            process
        );

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return (
            await stdoutTask.ConfigureAwait(false),
            await stderrTask.ConfigureAwait(false),
            process.ExitCode
        );
    }

    internal static LaunchedProcess StartInBackground(
        string executable,
        IReadOnlyList<string> arguments
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);

        var commandLine = BuildCommandLine(executable, arguments);
        var startupInfo = new StartupInfo
        {
            Cb = (uint)Marshal.SizeOf<StartupInfo>(),
            DwFlags = StartfUseShowWindow | StartfForceOffFeedback,
            WShowWindow = SwShowNoActivate,
        };

        if (
            !CreateProcessW(
                File.Exists(executable) ? executable : null,
                commandLine,
                IntPtr.Zero,
                IntPtr.Zero,
                bInheritHandles: false,
                CreateNoWindow,
                IntPtr.Zero,
                lpCurrentDirectory: null,
                ref startupInfo,
                out var processInfo
            )
        )
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                $"Failed to start '{executable}'."
            );
        }

        return new LaunchedProcess(
            processInfo.HProcess,
            processInfo.HThread,
            processInfo.DwProcessId
        );
    }

    internal static bool TryStartPersistent(
        string executable,
        IReadOnlyList<string> arguments,
        [NotNullWhen(true)] out Process? process
    )
    {
        try
        {
            process = Start(executable, arguments, redirectStandardInput: true);
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            process = null;
            return false;
        }
    }

    private static Process Start(
        string executable,
        IReadOnlyList<string> arguments,
        bool redirectStandardInput
    )
    {
        var startInfo = CreateStartInfo(executable, arguments, redirectStandardInput);
        Process process = new() { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException($"Failed to start '{executable}'.");
            }

            return process;
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }

    internal static void KillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex)
            when (ex
                    is InvalidOperationException
                        or ObjectDisposedException
                        or Win32Exception
                        or NotSupportedException
            ) { }
    }

    private static ProcessStartInfo CreateStartInfo(
        string executable,
        IReadOnlyList<string> arguments,
        bool redirectStandardInput
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);

        ProcessStartInfo startInfo = new()
        {
            FileName = executable,
            UseShellExecute = false,
            RedirectStandardInput = redirectStandardInput,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    private static char[] BuildCommandLine(string executable, IReadOnlyList<string> arguments)
    {
        var builder = new StringBuilder();
        AppendQuotedArgument(builder, executable);
        foreach (var argument in arguments)
        {
            builder.Append(' ');
            AppendQuotedArgument(builder, argument);
        }

        // CreateProcessW needs a null-terminated buffer, and the marshaller does not add
        // one for char[] parameters.
        var commandLine = new char[builder.Length + 1];
        builder.CopyTo(0, commandLine, 0, builder.Length);
        return commandLine;
    }

    private static void AppendQuotedArgument(StringBuilder builder, string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny([' ', '\t', '\r', '\n', '\v', '"']) < 0)
        {
            builder.Append(argument);
            return;
        }

        builder.Append('"');
        var backslashCount = 0;
        foreach (var ch in argument)
        {
            if (ch == '\\')
            {
                backslashCount++;
                continue;
            }

            if (ch == '"')
            {
                builder.Append('\\', backslashCount * 2 + 1);
                builder.Append('"');
                backslashCount = 0;
                continue;
            }

            if (backslashCount > 0)
            {
                builder.Append('\\', backslashCount);
                backslashCount = 0;
            }

            builder.Append(ch);
        }

        if (backslashCount > 0)
        {
            builder.Append('\\', backslashCount * 2);
        }

        builder.Append('"');
    }
}

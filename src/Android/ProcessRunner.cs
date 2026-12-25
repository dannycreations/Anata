using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace Anata.Android;

internal static class ProcessRunner
{
    internal static async Task<(string Stdout, string Stderr, int ExitCode)> RunCaptureAsync(
        string executable,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using Process process = Start(
            executable,
            arguments,
            redirectStandardInput: false,
            redirectStreams: true
        );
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

    internal static Process StartUnredirected(string executable, IReadOnlyList<string> arguments) =>
        Start(executable, arguments, redirectStandardInput: false, redirectStreams: false);

    internal static bool TryStartPersistent(
        string executable,
        IReadOnlyList<string> arguments,
        [NotNullWhen(true)] out Process? process
    )
    {
        try
        {
            process = Start(
                executable,
                arguments,
                redirectStandardInput: true,
                redirectStreams: true
            );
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
        bool redirectStandardInput,
        bool redirectStreams
    )
    {
        var startInfo = CreateStartInfo(
            executable,
            arguments,
            redirectStandardInput,
            redirectStreams
        );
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
        bool redirectStandardInput,
        bool redirectStreams
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);

        ProcessStartInfo startInfo = new()
        {
            FileName = executable,
            UseShellExecute = false,
            RedirectStandardInput = redirectStandardInput,
            RedirectStandardOutput = redirectStreams,
            RedirectStandardError = redirectStreams,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }
}

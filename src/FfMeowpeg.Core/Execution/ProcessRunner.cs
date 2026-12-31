using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.Core.Execution;

public sealed class ProcessRunner : IProcessRunner
{
    private static readonly TimeSpan PumpDrainTimeout = TimeSpan.FromSeconds(5);
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    // A binary image pipe cannot pass through RunAsync's UTF-8 line reader. Read to EOF or the
    // size limit, whichever comes first, and never buffer diagnostic output for a preview.
    internal static async Task<byte[]?> ReadBinaryOutputAsync(
        ProcessRunRequest request, int byteLimit, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = CreateStartInfo(request) };
        if (!process.Start())
        {
            return null;
        }

        using var registration = cancellationToken.Register(() => KillTree(process));
        var buffer = ArrayPool<byte>.Shared.Rent(byteLimit);
        try
        {
            process.StandardInput.Close();
            var diagnostics = process.StandardError.BaseStream.CopyToAsync(Stream.Null, cancellationToken);
            var count = await process.StandardOutput.BaseStream
                .ReadAtLeastAsync(buffer.AsMemory(0, byteLimit), byteLimit, throwOnEndOfStream: false, cancellationToken)
                .ConfigureAwait(false);
            if (count == byteLimit)
            {
                KillTree(process);
            }

            await Task.WhenAll(diagnostics, process.WaitForExitAsync(cancellationToken)).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return process.ExitCode == 0 && count < byteLimit ? buffer[..count] : null;
        }
        finally
        {
            KillTree(process);
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public async Task<ProcessRunResult> RunAsync(
        ProcessRunRequest request,
        IProgress<ProcessOutputLine>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.FileName);

        if (cancellationToken.IsCancellationRequested)
        {
            return new ProcessRunResult(-1, string.Empty, string.Empty, TimeSpan.Zero, WasCanceled: true);
        }

        using var process = new Process { StartInfo = CreateStartInfo(request) };
        var stopwatch = Stopwatch.StartNew();
        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start process '{request.FileName}'.");
        }

        process.StandardInput.Close();

        var standardOutput = new StringBuilder();
        var standardError = new StringBuilder();
        var outputSync = new object();
        var stdoutTask = PumpAsync(process.StandardOutput, ProcessStream.StandardOutput, standardOutput, outputSync, progress);
        var stderrTask = PumpAsync(process.StandardError, ProcessStream.StandardError, standardError, outputSync, progress);

        var canceled = 0;
        using var registration = cancellationToken.Register(() =>
        {
            Interlocked.Exchange(ref canceled, 1);
            KillTree(process);
        });

        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);

        var pumps = Task.WhenAll(stdoutTask, stderrTask);
        if (Volatile.Read(ref canceled) != 0)
        {
            // A descendant that survived the tree kill can hold the inherited pipes
            // open after exit; do not let draining them hang the cancellation path.
            await Task.WhenAny(pumps, Task.Delay(PumpDrainTimeout, CancellationToken.None)).ConfigureAwait(false);
            ObserveFaults(pumps);
        }
        else
        {
            await pumps.ConfigureAwait(false);
        }

        stopwatch.Stop();

        return new ProcessRunResult(
            process.ExitCode,
            Capture(standardOutput, outputSync),
            Capture(standardError, outputSync),
            stopwatch.Elapsed,
            WasCanceled: Volatile.Read(ref canceled) != 0);
    }

    private static ProcessStartInfo CreateStartInfo(ProcessRunRequest request)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = request.FileName,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        // ffmpeg and ffprobe always write UTF-8, whatever the console code page is. Left unset,
        // .NET decodes redirected output with the console encoding on Windows (the machine's
        // code page, e.g. cp936). Decoding UTF-8 bytes as GBK can consume one of the two bytes
        // of an escaped JSON backslash and leave the other as a bare '\', so a perfectly valid
        // ffprobe document became invalid JSON and probing a file under a Chinese path failed
        // with "stdout is not one JSON object" (M41). ASCII output (ffmpeg -progress lines,
        // cmd echo) decodes identically either way.
        // Both properties throw at Start() when the matching redirect is off, so keep them tied
        // to the redirect instead of assuming it stays on.
        if (startInfo.RedirectStandardOutput)
        {
            startInfo.StandardOutputEncoding = Utf8NoBom;
        }

        if (startInfo.RedirectStandardError)
        {
            startInfo.StandardErrorEncoding = Utf8NoBom;
        }

        foreach (var argument in request.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (!string.IsNullOrWhiteSpace(request.WorkingDirectory))
        {
            startInfo.WorkingDirectory = request.WorkingDirectory;
        }

        if (request.EnvironmentVariables is not null)
        {
            foreach (var pair in request.EnvironmentVariables)
            {
                startInfo.Environment[pair.Key] = pair.Value;
            }
        }

        return startInfo;
    }

    // Reads without a cancellation token on purpose: the token kills the process,
    // which closes both pipes and lets these loops finish at EOF instead of faulting.
    private static async Task PumpAsync(
        StreamReader reader,
        ProcessStream stream,
        StringBuilder sink,
        object sync,
        IProgress<ProcessOutputLine>? progress)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            lock (sync)
            {
                sink.Append(line).Append('\n');
            }

            progress?.Report(new ProcessOutputLine(stream, line));
        }
    }

    private static string Capture(StringBuilder sink, object sync)
    {
        lock (sync)
        {
            return sink.ToString();
        }
    }

    private static void ObserveFaults(Task pumps)
    {
        _ = pumps.ContinueWith(
            static task => _ = task.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static void KillTree(Process process)
    {
        try
        {
            if (process.HasExited)
            {
                return;
            }

            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already exited or disposed.
        }
        catch (Win32Exception)
        {
        }
        catch (NotSupportedException)
        {
        }
        catch (AggregateException)
        {
            // Some descendants could not be terminated; the process itself is gone.
        }
    }
}

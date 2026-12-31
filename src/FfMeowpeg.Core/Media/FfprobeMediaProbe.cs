using System.Text.Json;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Diagnostics;
using FfMeowpeg.Core.Jobs;

namespace FfMeowpeg.Core.Media;

public sealed class MediaProbeException : Exception
{
    public MediaProbeException(
        string message,
        string standardError,
        Exception? innerException = null,
        string? logPath = null)
        : base(message, innerException)
    {
        StandardError = standardError;
        LogPath = string.IsNullOrWhiteSpace(logPath) ? null : logPath;
    }

    public string StandardError { get; }

    /// <summary>Full <c>probe-</c> log written for this failure, or <c>null</c> when logging failed.</summary>
    public string? LogPath { get; }
}

/// <summary>
/// General-purpose media probe: runs <c>ffprobe -print_format json -show_format -show_streams -show_error</c>
/// and returns whatever the document describes, including audio-only and subtitle inputs.
/// </summary>
/// <remarks>
/// <para>
/// The exit code is not used as a veto: <see cref="FfprobeOutputPolicy"/> accepts a JSON object even when
/// ffprobe exited non-zero (a truncated MP4, for example), and only empty or non-JSON stdout fails the
/// probe.
/// </para>
/// <para>
/// Failures, unusable documents and parses carrying diagnostics write a <c>probe-</c> log through
/// <see cref="JobLogSink"/>; logging never changes the probe outcome. This probe is the application-wide
/// <c>IMediaProbe</c>, so it must not demand a video stream: the audio page, the other page and the job
/// queue's prepare step probe MP3/SRT inputs with it. <see cref="VideoMediaProbe"/> adds that requirement
/// for the video page only.
/// </para>
/// </remarks>
public sealed class FfprobeMediaProbe : IMediaProbe
{
    /// <summary>Arguments used for every probe; <c>-show_error</c> keeps the error document in stdout.</summary>
    private static readonly string[] ProbeArguments =
        ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", "-show_error"];

    private readonly IProcessRunner _runner;
    private readonly string _ffprobePath;
    private readonly JobLogSink? _logSink;
    private readonly bool _requireVideoStream;

    /// <param name="requireVideoStream">
    /// When <c>true</c>, a document without a video stream (excluding cover art) fails with an explicit message. Only
    /// <see cref="VideoMediaProbe"/> sets this; the shared app-wide probe keeps accepting audio/subtitle
    /// documents.
    /// </param>
    public FfprobeMediaProbe(
        IProcessRunner runner,
        string ffprobePath = "ffprobe",
        JobLogSink? logSink = null,
        bool requireVideoStream = false)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        ArgumentException.ThrowIfNullOrWhiteSpace(ffprobePath);
        _ffprobePath = ffprobePath;
        _logSink = logSink;
        _requireVideoStream = requireVideoStream;
    }

    public async Task<MediaInfo> ProbeAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var arguments = new List<string>(ProbeArguments.Length + 2);
        arguments.AddRange(ProbeArguments);
        arguments.Add("-i");
        arguments.Add(path);

        var startedAt = DateTimeOffset.UtcNow;
        var result = await _runner
            .RunAsync(
                new ProcessRunRequest(_ffprobePath, arguments),
                progress: null,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (result.WasCanceled)
        {
            throw new OperationCanceledException($"ffprobe was canceled while probing '{path}'.", cancellationToken);
        }

        switch (FfprobeOutputPolicy.ClassifyStdout(result.StandardOutput))
        {
            case FfprobeStdoutKind.Empty:
                throw CreateFailure(
                    path,
                    arguments,
                    result,
                    startedAt,
                    $"ffprobe produced no JSON output for '{path}'.",
                    "stdout empty");
            case FfprobeStdoutKind.InvalidJson:
                throw CreateFailure(
                    path,
                    arguments,
                    result,
                    startedAt,
                    $"ffprobe returned unreadable JSON for '{path}'.",
                    "stdout is not one JSON object");
        }

        MediaInfo info;
        try
        {
            info = FfprobeMediaParser.Parse(result.StandardOutput, path);
        }
        catch (Exception exception) when (exception is JsonException or FormatException)
        {
            throw CreateFailure(
                path,
                arguments,
                result,
                startedAt,
                $"ffprobe returned unreadable JSON for '{path}'.",
                "stdout is not one JSON object",
                exception);
        }

        if (_requireVideoStream && !HasVideoStream(info))
        {
            var log = WriteProbeLog(
                path,
                arguments,
                result,
                startedAt,
                result.ExitCode == 0 ? "no video stream" : "no video stream; ffprobe exited non-zero",
                FfprobeProbeLog.FailedState);

            var detail = result.ExitCode == 0
                ? string.Empty
                : $" ffprobe 退出码 {result.ExitCode}：{FfmpegErrorTranslator.Default.Translate(result.ExitCode, result.StandardError).Title}。";
            var message = FfmpegFailureMessage.AppendLogPath(
                $"未找到视频流：这可能是音频文件或容器信息不完整。{detail}",
                log?.Path,
                LogLocalAppDataRoot);

            throw new MediaProbeException(message, result.StandardError, logPath: log?.Path);
        }

        var diagnostics = FfprobeOutputPolicy.ComposeDiagnostics([], result.ExitCode, result.StandardError);
        if (diagnostics.Count > 0)
        {
            WriteProbeLog(
                path,
                arguments,
                result,
                startedAt,
                "parsed with stderr diagnostics",
                FfprobeProbeLog.ParsedWithDiagnosticsState);
        }

        return info;
    }

    private static bool HasVideoStream(MediaInfo info) =>
        info.Streams?.Any(stream => stream.Kind == MediaStreamKind.Video) == true;

    private MediaProbeException CreateFailure(
        string path,
        IReadOnlyList<string> arguments,
        ProcessRunResult result,
        DateTimeOffset startedAt,
        string reason,
        string note,
        Exception? innerException = null)
    {
        var log = WriteProbeLog(path, arguments, result, startedAt, note, FfprobeProbeLog.FailedState);
        var message = ProbeFailureText.ComposeFailure(
            result.ExitCode,
            result.StandardError,
            reason,
            log?.Path,
            LogLocalAppDataRoot);

        return new MediaProbeException(
            message,
            result.StandardError,
            innerException,
            log?.Path);
    }

    private JobLogWriteResult? WriteProbeLog(
        string path,
        IReadOnlyList<string> arguments,
        ProcessRunResult result,
        DateTimeOffset startedAt,
        string note,
        string state) =>
        FfprobeProbeLog.TryWrite(
            _logSink,
            path,
            _ffprobePath,
            arguments,
            result,
            startedAt,
            note,
            state);

    private string LogLocalAppDataRoot => (_logSink ?? FfprobeProbeLog.SharedSink).LocalAppDataRoot;
}

/// <summary>
/// Video-page probe: the generic <see cref="FfprobeMediaProbe"/> plus the requirement that the document
/// contains a video stream other than cover art. A file that ffprobe can read but that has no video stream (an MP3, a
/// subtitle file, an unreadable container) cannot produce a video job, so it fails here with the concrete
/// reason and a <c>probe-</c> log — without affecting the shared probe used by the other pages and the job
/// queue.
/// </summary>
public sealed class VideoMediaProbe : IMediaProbe
{
    private readonly FfprobeMediaProbe _probe;

    public VideoMediaProbe(IProcessRunner runner, string ffprobePath = "ffprobe", JobLogSink? logSink = null) =>
        _probe = new FfprobeMediaProbe(runner, ffprobePath, logSink, requireVideoStream: true);

    public Task<MediaInfo> ProbeAsync(string path, CancellationToken cancellationToken = default) =>
        _probe.ProbeAsync(path, cancellationToken);
}

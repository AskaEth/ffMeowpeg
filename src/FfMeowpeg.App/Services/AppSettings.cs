using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.App.Services;

public sealed class AppSettings
{
    public int Concurrency { get; set; } = 2;

    public string OutputDirectory { get; set; } = string.Empty;

    /// <summary>ffmpeg.exe path or its folder; empty means the copy next to the application.</summary>
    public string FfmpegPath { get; set; } = string.Empty;

    public OutputConflictPolicy ConflictPolicy { get; set; } = OutputConflictPolicy.Rename;

    public AppThemeMode Theme { get; set; } = AppThemeMode.System;

    public string Language { get; set; } = "zh-CN";
}

using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using FfMeowpeg.Core.Contracts;
using Microsoft.UI.Xaml;

namespace FfMeowpeg.App.ViewModels.Pages.Video;

public sealed partial class VideoFileItem : ObservableObject
{
    public VideoFileItem(string path)
    {
        FullPath = path;
        FileName = Path.GetFileName(path);
        RelativePathText = FileName;

        try
        {
            var info = new FileInfo(path);
            if (info.Exists)
            {
                SizeText = FormatSize(info.Length);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SizeText = "—";
        }
    }

    public string FullPath { get; }

    public string FileName { get; }

    public MediaInfo? Probe { get; set; }

    [ObservableProperty]
    private string relativePathText = string.Empty;

    [ObservableProperty]
    private string durationText = "—";

    [ObservableProperty]
    private string codecText = "—";

    [ObservableProperty]
    private string resolutionText = "—";

    [ObservableProperty]
    private string sizeText = "—";

    [ObservableProperty]
    private string statusText = "待处理";

    [ObservableProperty]
    private bool isProbing;

    [ObservableProperty]
    private bool probeFailed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PercentText))]
    private double percent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CancelVisibility))]
    [NotifyPropertyChangedFor(nameof(RemoveVisibility))]
    private bool isRunning;

    [ObservableProperty]
    private Guid? jobId;

    [ObservableProperty]
    private string probeSummary = "尚未探测。";

    public string PercentText => $"{Percent:0}%";

    public Visibility CancelVisibility => IsRunning ? Visibility.Visible : Visibility.Collapsed;

    public Visibility RemoveVisibility => IsRunning ? Visibility.Collapsed : Visibility.Visible;

    internal static string FormatSize(long? bytes) => bytes switch
    {
        null => "—",
        >= 1024L * 1024 * 1024 => $"{bytes.Value / (1024d * 1024 * 1024):0.0} GB",
        >= 1024L * 1024 => $"{bytes.Value / (1024d * 1024):0.0} MB",
        >= 1024 => $"{bytes.Value / 1024d:0.0} KB",
        _ => $"{bytes.Value} B",
    };
}

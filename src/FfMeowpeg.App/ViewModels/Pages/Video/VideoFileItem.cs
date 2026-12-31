using CommunityToolkit.Mvvm.ComponentModel;
using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.App.ViewModels.Pages.Video;

public sealed partial class VideoFileItem(string path) : MediaFileRowViewModel(path)
{
    public MediaInfo? Probe { get; set; }

    [ObservableProperty]
    private bool isProbing;

    [ObservableProperty]
    private bool probeFailed;

    [ObservableProperty]
    private bool isRunning;

    [ObservableProperty]
    private Guid? jobId;

    [ObservableProperty]
    private string probeSummary = "尚未探测。";
}

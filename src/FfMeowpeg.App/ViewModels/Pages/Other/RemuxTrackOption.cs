using CommunityToolkit.Mvvm.ComponentModel;
using FfMeowpeg.Core.Contracts;

namespace FfMeowpeg.App.ViewModels.Pages.Other;

/// <summary>One selectable stream of the first imported file, shown by the remux track picker.</summary>
public sealed partial class RemuxTrackOption : ObservableObject
{
    public RemuxTrackOption(int streamIndex, MediaStreamKind kind, string codecName, string? language)
    {
        StreamIndex = streamIndex;
        Kind = kind;
        CodecName = codecName;
        Language = language;
        IsSelected = true;
    }

    public int StreamIndex { get; }

    public MediaStreamKind Kind { get; }

    public string CodecName { get; }

    public string? Language { get; }

    public bool IsSubtitle => Kind == MediaStreamKind.Subtitle;

    public string DisplayLabel
    {
        get
        {
            var language = string.IsNullOrWhiteSpace(Language) ? string.Empty : $" · {Language}";
            return $"#{StreamIndex} {KindLabel(Kind)} · {CodecName}{language}";
        }
    }

    [ObservableProperty]
    private bool isSelected;

    private static string KindLabel(MediaStreamKind kind) => kind switch
    {
        MediaStreamKind.Video => "视频",
        MediaStreamKind.Audio => "音频",
        MediaStreamKind.Subtitle => "字幕",
        _ => "流",
    };
}

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FfMeowpeg.Core.Video;
using Microsoft.UI.Xaml;

namespace FfMeowpeg.App.ViewModels.Pages.Video;

public sealed partial class VideoPageViewModel
{
    private HevcCompressionLevel compressionLevel = HevcCompressionLevel.Balanced;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CompressionOptionsVisibility))]
    private bool useHevcCompression;

    [ObservableProperty]
    private string compressionSummary = string.Empty;

    public Visibility CompressionOptionsVisibility => UseHevcCompression ? Visibility.Visible : Visibility.Collapsed;

    public int CompressionIndex
    {
        get => (int)compressionLevel;
        set
        {
            if (Enum.IsDefined((HevcCompressionLevel)value))
            {
                SetProperty(ref compressionLevel, (HevcCompressionLevel)value);
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SizeOptionsVisibility))]
    [NotifyPropertyChangedFor(nameof(CanEditQuality))]
    private bool useTargetSize;

    [ObservableProperty]
    private double targetSizeMb = 25;

    [ObservableProperty]
    private double maxLongEdge = double.NaN;

    [ObservableProperty]
    private string sizeEstimate = string.Empty;

    public Visibility SizeOptionsVisibility => UseTargetSize ? Visibility.Visible : Visibility.Collapsed;
    public bool CanEditQuality => !UseTargetSize;

    [RelayCommand]
    private void UseQuality() => UseTargetSize = false;

    private void ConfigureQuickPresets()
    {
        QuickPresets.AfterApply = RefreshPreview;
        QuickPresets.Configure(
            // A level is a sub-option like TargetSizeMb. Neither changing it nor a new GPU verdict
            // should invalidate the active preset or replace the original undo point.
            () => (SelectedBrand, SelectedEncoder, SelectedSpeed, SelectedContainer, SelectedBitDepth,
                SelectedAudio, ManualQuality: UseHevcCompression ? (double?)null : Quality,
                ScaleWidth, ScaleHeight, MaxLongEdge, UseTargetSize),
            state =>
            {
                SelectedBrand = state.SelectedBrand;
                SelectedEncoder = state.SelectedEncoder is { } encoder ? Find(EncoderOptions, encoder.Value) : null;
                SelectedSpeed = state.SelectedSpeed;
                SelectedContainer = state.SelectedContainer;
                SelectedBitDepth = state.SelectedBitDepth;
                SelectedAudio = state.SelectedAudio;
                SetPresetQuality(state.ManualQuality);
                ScaleWidth = state.ScaleWidth;
                ScaleHeight = state.ScaleHeight;
                MaxLongEdge = state.MaxLongEdge;
                UseTargetSize = state.UseTargetSize;
            },
            ("通用 MP4", "H.264 · AAC", "兼容播放，8 位 H.264，CRF 21，AAC 192 kbps",
                () => SetEncoding(VideoEncoder.LibX264, 21, VideoAudioMode.Aac192)),
            ("高效压缩", "HEVC · 三档可选", "自动选择 HEVC 编码器，可选画质优先、均衡压缩或体积优先，AAC 128 kbps",
                () => SetEncoding(VideoEncoder.Auto, null, VideoAudioMode.Aac128)),
            ("轻量分享", "最长边 1280 px", "H.264 快速编码，CRF 25，等比缩小，保留小尺寸视频",
                () => SetEncoding(VideoEncoder.LibX264, 25, VideoAudioMode.Aac128, limitEdge: true)),
            ("按大小压缩", "MP4 · 自定 MB", "按各文件时长估算视频码率，使用 H.264 单遍编码，实际大小会有偏差",
                () => SetEncoding(VideoEncoder.LibX264, 23, VideoAudioMode.Aac128, targetSize: true)));
    }

    private void SetEncoding(VideoEncoder encoder, int? quality, VideoAudioMode audio,
        bool limitEdge = false, bool targetSize = false)
    {
        SelectedBrand = BrandOptions[0];
        SelectedEncoder = Find(EncoderOptions, encoder);
        SelectedContainer = Find(ContainerOptions, VideoContainer.Mp4);
        SelectedBitDepth = Find(BitDepthOptions, encoder == VideoEncoder.Auto ? VideoBitDepthMode.Auto : VideoBitDepthMode.Eight);
        SelectedSpeed = Find(SpeedOptions, limitEdge ? VideoSpeed.Fast : VideoSpeed.Balanced);
        SelectedAudio = Find(AudioOptions, audio);
        SetPresetQuality(quality);
        ScaleWidth = ScaleHeight = double.NaN;
        MaxLongEdge = limitEdge ? 1280 : double.NaN;
        UseTargetSize = targetSize;
    }

    private void SetPresetQuality(double? manualQuality)
    {
        UseHevcCompression = manualQuality is null;
        if (manualQuality is { } value)
        {
            Quality = value;
        }
    }

    private void RefreshCompression()
    {
        if (!UseHevcCompression)
        {
            return;
        }

        var encoder = CurrentAutoSelection().Encoder;
        var target = HevcCompression.GetQuality(encoder, compressionLevel);
        // A derived target updates the number box without invoking its manual-edit setter.
        SetProperty(ref quality, (double)target, nameof(Quality));
        CompressionSummary = encoder switch
        {
            VideoEncoder.NvencHevc => $"NVENC · CQ {target}",
            VideoEncoder.QsvHevc => $"QSV · ICQ {target}",
            VideoEncoder.AmfHevc => $"AMF · CQP {target}",
            _ => $"x265 · CRF {target}",
        };
    }

    partial void OnScaleHeightChanged(double value) => ClearLimitForExplicitDimension(value);
    partial void OnScaleWidthChanged(double value) => ClearLimitForExplicitDimension(value);

    private void ClearLimitForExplicitDimension(double value)
    {
        if (value > 0)
        {
            MaxLongEdge = double.NaN;
        }
    }

    partial void OnMaxLongEdgeChanged(double value)
    {
        if (value > 0)
        {
            ScaleWidth = ScaleHeight = double.NaN;
        }
    }
}

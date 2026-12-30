using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FfMeowpeg.App.Services;
using Microsoft.UI.Xaml;

namespace FfMeowpeg.App.ViewModels.Pages;

/// <summary>
/// 共享外壳使用的媒体扩展名清单（不带点，比较时忽略大小写）。
/// 页面可覆盖 <see cref="MediaPageViewModelBase.AcceptedExtensions"/> 收窄或扩展。
/// </summary>
internal static class MediaExtensions
{
    public static IReadOnlyList<string> Video { get; } =
    [
        "mp4", "mov", "mkv", "avi", "mts", "m2ts", "mxf", "ts",
        "webm", "m4v", "mpg", "mpeg", "wmv", "flv", "3gp",
    ];

    public static IReadOnlyList<string> Audio { get; } =
    [
        "mp3", "wav", "flac", "aac", "m4a", "opus", "ogg", "wma", "aiff", "alac",
    ];

    public static IReadOnlyList<string> Image { get; } =
    [
        "jpg", "jpeg", "png", "webp", "avif", "tif", "tiff", "bmp", "gif", "jxl",
    ];

    public static IReadOnlyList<string> Subtitle { get; } = ["srt", "ass", "ssa", "vtt"];

    public static IReadOnlySet<string> All { get; } = CreateSet();

    private static IReadOnlySet<string> CreateSet()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        set.UnionWith(Video);
        set.UnionWith(Audio);
        set.UnionWith(Image);
        set.UnionWith(Subtitle);
        return set;
    }
}

public sealed partial class MediaFileRowViewModel : ObservableObject
{
    public MediaFileRowViewModel(string path)
    {
        FullPath = path;
        FileName = Path.GetFileName(path);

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

    [ObservableProperty]
    private string durationText = "—";

    [ObservableProperty]
    private string codecText = "—";

    [ObservableProperty]
    private string sizeText = "—";

    [ObservableProperty]
    private string statusText = "待处理";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PercentText))]
    private double percent;

    public string PercentText => $"{Percent:0}%";

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / (1024d * 1024 * 1024):0.0} GB",
        >= 1024L * 1024 => $"{bytes / (1024d * 1024):0.0} MB",
        >= 1024 => $"{bytes / 1024d:0.0} KB",
        _ => $"{bytes} B",
    };
}

public abstract partial class MediaPageViewModelBase : ObservableObject
{
    protected MediaPageViewModelBase(
        ISettingsService settingsService,
        string title,
        string subtitle,
        string iconGlyph,
        string emptyTitle,
        string emptyHint,
        string importButtonText)
    {
        SettingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        Title = title;
        Subtitle = subtitle;
        IconGlyph = iconGlyph;
        EmptyTitle = emptyTitle;
        EmptyHint = emptyHint;
        ImportButtonText = importButtonText;

        Files.CollectionChanged += OnFilesChanged;
        SettingsService.Changed += OnSettingsChanged;
    }

    protected ISettingsService SettingsService { get; }

    /// <summary>
    /// Session-only switch: on (the default) follows the Settings page output directory, off uses
    /// <see cref="OutputDirectory"/>. Never written to settings.json, so a restart returns to on.
    /// </summary>
    [ObservableProperty]
    private bool useGlobalOutputPath = true;

    /// <summary>
    /// Session-only page-local output directory; used only while <see cref="UseGlobalOutputPath"/> is
    /// off, and empty means the source file's folder. Never written to settings.json.
    /// </summary>
    [ObservableProperty]
    private string outputDirectory = string.Empty;

    public bool IsLocalOutputPathEnabled => !UseGlobalOutputPath;

    /// <summary>
    /// Session-only switch: on widens this page's parameter pane to fill the window and lay its
    /// sections out in responsive columns. Per page and never written to settings.json.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ParameterPaneToggleText))]
    [NotifyPropertyChangedFor(nameof(ParameterPaneToggleTooltip))]
    private bool isParameterPaneExpanded;

    public string ParameterPaneToggleText => IsParameterPaneExpanded ? "收回" : "展开";

    public string ParameterPaneToggleTooltip => IsParameterPaneExpanded
        ? "收回参数栏，恢复固定宽度"
        : "展开参数栏，铺满页面并按窗口宽度分栏";

    public string GlobalOutputPathHint
    {
        get
        {
            if (!UseGlobalOutputPath)
            {
                return "使用下方“输出目录”：留空则与源文件同目录。";
            }

            var global = SettingsService.Current.OutputDirectory;
            return string.IsNullOrWhiteSpace(global)
                ? "设置中未指定，将使用源文件目录。"
                : $"跟随设置页输出目录：{global.Trim()}";
        }
    }

    /// <summary>
    /// Applies the shared output-directory rule for <paramref name="sourceFilePath"/>; the returned
    /// warning is a ready-to-show Chinese diagnostic when a configured path had to be refused.
    /// </summary>
    protected OutputDirectoryResolution ResolveOutputDirectory(string? sourceFilePath)
    {
        string? sourceDirectory = null;
        if (!string.IsNullOrWhiteSpace(sourceFilePath))
        {
            try
            {
                sourceDirectory = Path.GetDirectoryName(sourceFilePath);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
            {
                sourceDirectory = null;
            }
        }

        return OutputPathResolver.Resolve(
            UseGlobalOutputPath,
            SettingsService.Current.OutputDirectory,
            OutputDirectory,
            sourceDirectory);
    }

    partial void OnUseGlobalOutputPathChanged(bool value)
    {
        OnPropertyChanged(nameof(IsLocalOutputPathEnabled));
        OnPropertyChanged(nameof(GlobalOutputPathHint));
        OnOutputPathModeChanged();
    }

    partial void OnOutputDirectoryChanged(string value) => OnLocalOutputPathChanged();

    /// <summary>Pages refresh the mirror plan and preview when the output mode changes.</summary>
    protected virtual void OnOutputPathModeChanged()
    {
    }

    /// <summary>Pages refresh the mirror plan and preview when the local path text changes.</summary>
    protected virtual void OnLocalOutputPathChanged()
    {
    }

    /// <summary>Pages re-resolve paths when the Settings page saves a new global directory.</summary>
    protected virtual void OnGlobalOutputPathChanged()
    {
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(GlobalOutputPathHint));
        OnGlobalOutputPathChanged();
    }

    public string Title { get; }

    public string Subtitle { get; }

    public string IconGlyph { get; }

    public string EmptyTitle { get; }

    public string EmptyHint { get; }

    public string ImportButtonText { get; }

    public ObservableCollection<MediaFileRowViewModel> Files { get; } = [];

    public virtual IReadOnlySet<string> AcceptedExtensions => MediaExtensions.All;

    private readonly HashSet<string> knownPaths = new(StringComparer.OrdinalIgnoreCase);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DropOverlayVisibility))]
    private bool isDropActive;

    [ObservableProperty]
    private string statusMessage = "就绪";

    public bool HasFiles => Files.Count > 0;

    public bool CanStart => HasFiles;

    public string FileCountText => $"{Files.Count} 个文件";

    public string ParameterPaneHint => "参数面板（由后续页面任务填充）";

    public string DropZoneTitle => HasFiles ? "继续添加文件" : EmptyTitle;

    public string DropZoneHint => HasFiles ? "拖放更多文件到这里，或从本地选择。" : EmptyHint;

    public Visibility EmptyStateVisibility => HasFiles ? Visibility.Collapsed : Visibility.Visible;

    public Visibility DropOverlayVisibility => IsDropActive ? Visibility.Visible : Visibility.Collapsed;

    public int AddFiles(IEnumerable<string> paths)
    {
        var added = 0;
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            if (!knownPaths.Add(path))
            {
                continue;
            }

            Files.Add(new MediaFileRowViewModel(path));
            added++;
        }

        if (added > 0)
        {
            StatusMessage = $"已添加 {added} 个文件，时长与编码待探测。";
        }

        return added;
    }

    public void SetDropActive(bool active) => IsDropActive = active;

    public void ReportError(string message) => StatusMessage = message;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private void Start()
    {
        StatusMessage = "外壳预览：参数和任务队列将在页面任务中接入。";
    }

    [RelayCommand]
    private void Clear()
    {
        Files.Clear();
        StatusMessage = "就绪";
    }

    [RelayCommand]
    private void ToggleParameterPane() => IsParameterPaneExpanded = !IsParameterPaneExpanded;

    private void OnFilesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            knownPaths.Clear();
        }
        else if (e.OldItems is not null)
        {
            foreach (var item in e.OldItems.OfType<MediaFileRowViewModel>())
            {
                knownPaths.Remove(item.FullPath);
            }
        }

        OnPropertyChanged(nameof(HasFiles));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(FileCountText));
        OnPropertyChanged(nameof(EmptyStateVisibility));
        OnPropertyChanged(nameof(DropZoneTitle));
        OnPropertyChanged(nameof(DropZoneHint));
        StartCommand.NotifyCanExecuteChanged();
    }
}

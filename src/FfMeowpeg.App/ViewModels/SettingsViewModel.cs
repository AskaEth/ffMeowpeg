using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FfMeowpeg.App.Composition;
using FfMeowpeg.App.Services;
using FfMeowpeg.Core.Contracts;
using Microsoft.UI.Xaml;

namespace FfMeowpeg.App.ViewModels;

public sealed record ConflictPolicyOption(OutputConflictPolicy Value, string Label);

public sealed record ThemeOption(AppThemeMode Value, string Label);

public sealed record LanguageOption(string Code, string Label);

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsService settingsService;
    private readonly ThemeService themeService;
    private readonly MainWindowViewModel shellViewModel;
    private readonly MediaToolchain toolchain;
    private readonly IProgressDemo? demo;

    public SettingsViewModel(
        ISettingsService settingsService,
        ThemeService themeService,
        MainWindowViewModel shellViewModel,
        MediaToolchain toolchain,
        IEnumerable<IProgressDemo> demos)
    {
        this.settingsService = settingsService;
        this.themeService = themeService;
        this.shellViewModel = shellViewModel;
        this.toolchain = toolchain;
        demo = demos.FirstOrDefault();

        ConflictPolicies =
        [
            new ConflictPolicyOption(OutputConflictPolicy.Fail, "同名时失败"),
            new ConflictPolicyOption(OutputConflictPolicy.Overwrite, "覆盖"),
            new ConflictPolicyOption(OutputConflictPolicy.Rename, "重命名"),
            new ConflictPolicyOption(OutputConflictPolicy.Skip, "跳过"),
        ];
        ThemeOptions =
        [
            new ThemeOption(AppThemeMode.System, "跟随系统"),
            new ThemeOption(AppThemeMode.Light, "浅色"),
            new ThemeOption(AppThemeMode.Dark, "深色"),
        ];
        Languages =
        [
            new LanguageOption("zh-CN", "简体中文"),
            new LanguageOption("en-US", "English（占位）"),
        ];

        var current = settingsService.Current;
        concurrency = Math.Clamp(current.Concurrency, 1, 16);
        outputDirectory = current.OutputDirectory;
        ffmpegPath = current.FfmpegPath;
        selectedConflictPolicy = ConflictPolicies.FirstOrDefault(option => option.Value == current.ConflictPolicy)
            ?? ConflictPolicies[0];
        selectedTheme = ThemeOptions.FirstOrDefault(option => option.Value == current.Theme)
            ?? ThemeOptions[0];
        selectedLanguage = Languages.FirstOrDefault(option => option.Code == current.Language)
            ?? Languages[0];
    }

    public IReadOnlyList<ConflictPolicyOption> ConflictPolicies { get; }

    public IReadOnlyList<ThemeOption> ThemeOptions { get; }

    public IReadOnlyList<LanguageOption> Languages { get; }

    public string SettingsFilePath => settingsService.SettingsFilePath;

    public bool IsDemoAvailable => demo is not null;

    public Visibility DemoVisibility => demo is null ? Visibility.Collapsed : Visibility.Visible;

    public Visibility LanguageNoticeVisibility =>
        SelectedLanguage?.Code == "zh-CN" ? Visibility.Collapsed : Visibility.Visible;

    public string ResolvedFfmpegPath => toolchain.FfmpegExecutable;

    public string ResolvedFfprobePath => toolchain.FfprobeExecutable;

    public string? ToolchainProblem => toolchain.GetFfmpegProblem() ?? toolchain.GetFfprobeProblem();

    public Visibility ToolchainWarningVisibility =>
        ToolchainProblem is null ? Visibility.Collapsed : Visibility.Visible;

    public string AppVersion { get; } = ResolveAppVersion();

    public double ConcurrencyValue
    {
        get => Concurrency;
        set
        {
            var rounded = Math.Clamp((int)Math.Round(value), 1, 16);
            if (Concurrency != rounded)
            {
                Concurrency = rounded;
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConcurrencyValue))]
    private int concurrency;

    [ObservableProperty]
    private string outputDirectory;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResolvedFfmpegPath))]
    [NotifyPropertyChangedFor(nameof(ResolvedFfprobePath))]
    [NotifyPropertyChangedFor(nameof(ToolchainProblem))]
    [NotifyPropertyChangedFor(nameof(ToolchainWarningVisibility))]
    private string ffmpegPath;

    private bool ffmpegPathDirty;

    [ObservableProperty]
    private ConflictPolicyOption? selectedConflictPolicy;

    [ObservableProperty]
    private ThemeOption? selectedTheme;

    [ObservableProperty]
    private LanguageOption? selectedLanguage;

    [ObservableProperty]
    private string statusText = "设置会自动保存到配置文件。";

    public void ReportError(string message) => StatusText = message;

    partial void OnConcurrencyChanged(int value)
    {
        var clamped = Math.Clamp(value, 1, 16);
        if (clamped != value)
        {
            Concurrency = clamped;
            return;
        }

        settingsService.Current.Concurrency = clamped;
        Persist();
    }

    partial void OnOutputDirectoryChanged(string value)
    {
        settingsService.Current.OutputDirectory = value ?? string.Empty;
        Persist();
    }

    partial void OnFfmpegPathChanged(string value)
    {
        settingsService.Current.FfmpegPath = value ?? string.Empty;
        ffmpegPathDirty = true;

        // Typing a path must not rewrite settings.json (and rebuild the queue) on every keystroke.
        // The page commits on focus loss and MainWindow commits when the window closes.
    }

    /// <summary>Persists a pending ffmpeg path edit; a no-op when nothing changed.</summary>
    public void CommitFfmpegPath()
    {
        if (!ffmpegPathDirty)
        {
            return;
        }

        ffmpegPathDirty = false;
        Persist();
    }

    partial void OnSelectedConflictPolicyChanged(ConflictPolicyOption? value)
    {
        if (value is null)
        {
            return;
        }

        settingsService.Current.ConflictPolicy = value.Value;
        Persist();
    }

    partial void OnSelectedThemeChanged(ThemeOption? value)
    {
        if (value is null)
        {
            return;
        }

        settingsService.Current.Theme = value.Value;
        themeService.SetMode(value.Value);
        Persist();
    }

    partial void OnSelectedLanguageChanged(LanguageOption? value)
    {
        if (value is null)
        {
            return;
        }

        settingsService.Current.Language = value.Code;
        OnPropertyChanged(nameof(LanguageNoticeVisibility));
        Persist();
    }

    [RelayCommand]
    private void StartDemo()
    {
        if (demo is null)
        {
            return;
        }

        shellViewModel.IsProgressExpanded = true;
        demo.Start(Concurrency);
        StatusText = $"演示任务已启动（{Concurrency} 路并发），由真实进度聚合器驱动底部进度栏。";
    }

    private static string ResolveAppVersion()
    {
        var assembly = typeof(SettingsViewModel).Assembly;

        var informationalVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (!string.IsNullOrWhiteSpace(informationalVersion))
        {
            // Source revision is appended as "+<commit>"; the card shows the plain version.
            var version = informationalVersion.Split('+')[0].Trim();
            if (version.Length > 0)
            {
                return version;
            }
        }

        var assemblyVersion = assembly.GetName().Version;
        return assemblyVersion is null
            ? "未知"
            : $"{assemblyVersion.Major}.{assemblyVersion.Minor}.{Math.Max(assemblyVersion.Build, 0)}";
    }

    private void Persist()
    {
        try
        {
            settingsService.Save();
            StatusText = $"已自动保存 · {DateTime.Now:HH:mm:ss}";
        }
        catch (Exception exception)
        {
            StatusText = $"保存失败：{exception.Message}";
        }
    }
}

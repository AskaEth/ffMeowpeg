using System.Collections.Generic;
using FfMeowpeg.App.Services;
using FfMeowpeg.App.ViewModels;
using FfMeowpeg.App.ViewModels.Pages.Audio;
using FfMeowpeg.App.ViewModels.Pages.Image;
using FfMeowpeg.App.ViewModels.Pages.Inspector;
using FfMeowpeg.App.ViewModels.Pages.Other;
using FfMeowpeg.App.ViewModels.Pages.Video;
using FfMeowpeg.App.Views;
using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Jobs;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Graphics;

namespace FfMeowpeg.App;

public sealed partial class MainWindow : Window
{
    private const int MinWindowWidth = 1024;
    private const int MinWindowHeight = 700;
    private static readonly TimeSpan AbortTimeout = TimeSpan.FromSeconds(5);

    private readonly MainWindowViewModel viewModel;
    private readonly SettingsViewModel settingsViewModel;
    private readonly ThemeService themeService;
    private readonly IJobQueue jobQueue;
    private readonly IReadOnlyDictionary<string, (Type PageType, object ViewModel)> pageTargets;
    private bool resizing;
    private bool closeDialogOpen;
    private bool awaitingAbort;
    private bool closeConfirmed;

    public MainWindow(
        MainWindowViewModel viewModel,
        VideoPageViewModel videoPageViewModel,
        AudioPageViewModel audioPageViewModel,
        ImagePageViewModel imagePageViewModel,
        OtherPageViewModel otherPageViewModel,
        InspectorPageViewModel inspectorPageViewModel,
        SettingsViewModel settingsViewModel,
        ISettingsService settingsService,
        ThemeService themeService,
        IJobQueue jobQueue)
    {
        InitializeComponent();

        this.viewModel = viewModel;
        this.settingsViewModel = settingsViewModel;
        this.themeService = themeService;
        this.jobQueue = jobQueue;

        pageTargets = new Dictionary<string, (Type PageType, object ViewModel)>(StringComparer.OrdinalIgnoreCase)
        {
            ["video"] = (typeof(VideoPage), videoPageViewModel),
            ["audio"] = (typeof(AudioPage), audioPageViewModel),
            ["image"] = (typeof(ImagePage), imagePageViewModel),
            ["other"] = (typeof(OtherPage), otherPageViewModel),
            ["inspector"] = (typeof(InspectorPage), inspectorPageViewModel),
        };

        RootLayout.DataContext = viewModel;
        Title = "ffMeowpeg";

        TryApplyBrandIcon();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop();
        }
        else if (DesktopAcrylicController.IsSupported())
        {
            SystemBackdrop = new DesktopAcrylicBackdrop();
        }

        themeService.SetMode(settingsService.Current.Theme);
        themeService.ModeChanged += OnThemeModeChanged;
        ApplyTheme();

        AppWindow.Resize(new SizeInt32(1280, 800));
        AppWindow.Changed += OnAppWindowChanged;
        AppWindow.Closing += OnAppWindowClosing;
        RootLayout.Loaded += OnRootLoaded;

        Closed += OnClosed;

        if (Navigation.MenuItems.FirstOrDefault() is NavigationViewItem firstItem)
        {
            Navigation.SelectedItem = firstItem;
        }

        Navigate(typeof(VideoPage), videoPageViewModel);
    }

    public MainWindowViewModel ViewModel => viewModel;

    private void OnNavigationSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.IsSettingsSelected)
        {
            Navigate(typeof(SettingsPage), settingsViewModel);
            return;
        }

        if (args.SelectedItem is NavigationViewItem { Tag: string tag }
            && pageTargets.TryGetValue(tag, out var target))
        {
            Navigate(target.PageType, target.ViewModel);
        }
    }

    private void Navigate(Type pageType, object pageViewModel)
    {
        if (ContentFrame.CurrentSourcePageType == pageType)
        {
            return;
        }

        ContentFrame.Navigate(pageType, pageViewModel, new EntranceNavigationTransitionInfo());
    }

    private void OnThemeModeChanged(object? sender, EventArgs e) => ApplyTheme();

    // Unpackaged windows get a generic icon at runtime; the exe-adjacent ico fixes
    // the taskbar and Alt-Tab. Icons are cosmetic, so failure never blocks startup.
    private void TryApplyBrandIcon()
    {
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Branding", "app.ico");
        if (!File.Exists(iconPath))
        {
            return;
        }

        try
        {
            AppWindow.SetIcon(iconPath);
        }
        catch (Exception)
        {
            // Missing, locked or malformed icon: keep the default window icon.
        }
    }

    private void ApplyTheme()
    {
        RootLayout.RequestedTheme = ThemeService.ToElementTheme(themeService.Mode);

        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            AppWindow.TitleBar.PreferredTheme = themeService.Mode switch
            {
                AppThemeMode.Light => TitleBarTheme.Light,
                AppThemeMode.Dark => TitleBarTheme.Dark,
                _ => TitleBarTheme.UseDefaultAppMode,
            };
        }
    }

    private void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        var scale = RootLayout.XamlRoot?.RasterizationScale ?? 1.0;
        var minWidth = ToPixels(MinWindowWidth, scale);
        var minHeight = ToPixels(MinWindowHeight, scale);

        var size = AppWindow.Size;
        if (size.Width < minWidth || size.Height < minHeight)
        {
            ResizeWindow(Math.Max(size.Width, minWidth), Math.Max(size.Height, minHeight));
        }
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!args.DidSizeChange || resizing)
        {
            return;
        }

        var scale = RootLayout.XamlRoot?.RasterizationScale ?? 1.0;
        var minWidth = ToPixels(MinWindowWidth, scale);
        var minHeight = ToPixels(MinWindowHeight, scale);
        var size = sender.Size;
        var width = Math.Max(size.Width, minWidth);
        var height = Math.Max(size.Height, minHeight);
        if (width == size.Width && height == size.Height)
        {
            return;
        }

        ResizeWindow(width, height);
    }

    private void ResizeWindow(int width, int height)
    {
        resizing = true;
        try
        {
            AppWindow.Resize(new SizeInt32(width, height));
        }
        finally
        {
            resizing = false;
        }
    }

    private static int ToPixels(int dip, double scale) => (int)Math.Ceiling(dip * scale);

    // AppWindow.Closing is raised for a system close affordance (title bar, Alt+F4, taskbar) and can be
    // cancelled, which is exactly the interception point this WinAppSDK version offers. It is not raised
    // for AppWindow.Destroy, and a Windows shutdown tears the process down instead of asking each window,
    // so neither path can trap the user in the prompt.
    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (closeConfirmed || Environment.HasShutdownStarted)
        {
            return;
        }

        if (closeDialogOpen || awaitingAbort)
        {
            // One prompt per close attempt; the window stays open until the pending flow finishes.
            args.Cancel = true;
            return;
        }

        var activeJobs = ActiveJobCount;
        if (activeJobs == 0)
        {
            return;
        }

        args.Cancel = true;
        closeDialogOpen = true;
        _ = PromptBeforeCloseAsync(activeJobs);
    }

    private async Task PromptBeforeCloseAsync(int activeJobs)
    {
        ContentDialogResult result;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = RootLayout.XamlRoot,
                Title = "还有任务在运行",
                Content = $"{activeJobs} 个任务正在运行。关闭会中止它们并删除未完成的临时输出。",
                PrimaryButtonText = "中止任务并退出",
                CloseButtonText = "返回",
                DefaultButton = ContentDialogButton.Close,
            };
            result = await dialog.ShowAsync();
        }
        catch (Exception)
        {
            // A prompt that cannot be shown leaves the window open; the user can retry or stop the jobs.
            closeDialogOpen = false;
            return;
        }

        closeDialogOpen = false;
        if (result != ContentDialogResult.Primary)
        {
            return;
        }

        await AbortAndCloseAsync();
    }

    private async Task AbortAndCloseAsync()
    {
        awaitingAbort = true;
        try
        {
            // Jobs may have finished while the prompt was open; then there is nothing left to cancel.
            if (ActiveJobCount > 0)
            {
                CancelAllJobs();
                await ShowAbortingAsync();
            }
        }
        finally
        {
            closeConfirmed = true;
            AppWindow.Closing -= OnAppWindowClosing;
            Close();
        }
    }

    private async Task ShowAbortingAsync()
    {
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = RootLayout.XamlRoot,
                Title = "正在中止…",
                Content = "正在停止任务并清理未完成的临时输出。",
            };

            var show = dialog.ShowAsync();
            try
            {
                using var timeout = new CancellationTokenSource(AbortTimeout);
                await WaitForIdleAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                // The cap keeps one stuck job from blocking the exit; the close continues anyway.
            }
            finally
            {
                try
                {
                    dialog.Hide();
                }
                catch (Exception)
                {
                }
            }

            try
            {
                await show;
            }
            catch (Exception)
            {
            }
        }
        catch (Exception)
        {
            // The close must proceed even if the progress prompt cannot be shown.
        }
    }

    private Task WaitForIdleAsync(CancellationToken cancellationToken)
        => jobQueue is JobQueueCoordinator coordinator
            ? coordinator.WaitForIdleAsync(cancellationToken)
            : jobQueue.WhenIdleAsync(cancellationToken);

    // CancelAll and the combined active count live on the concrete coordinator because IJobQueue is a
    // frozen contract; the composition root always supplies that implementation.
    private int ActiveJobCount
        => jobQueue is JobQueueCoordinator coordinator
            ? coordinator.ActiveJobCount
            : jobQueue.QueuedJobIds.Count;

    private int CancelAllJobs()
    {
        if (jobQueue is JobQueueCoordinator coordinator)
        {
            return coordinator.CancelAll();
        }

        var cancelled = 0;
        foreach (var jobId in jobQueue.QueuedJobIds)
        {
            if (jobQueue.TryCancel(jobId))
            {
                cancelled++;
            }
        }

        return cancelled;
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        AppWindow.Closing -= OnAppWindowClosing;
        settingsViewModel.CommitFfmpegPath();
        themeService.ModeChanged -= OnThemeModeChanged;
        AppWindow.Changed -= OnAppWindowChanged;
        RootLayout.Loaded -= OnRootLoaded;
        viewModel.Dispose();
    }
}

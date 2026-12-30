using System.Runtime.InteropServices;
using FfMeowpeg.App.Composition;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;

namespace FfMeowpeg.App;

public partial class App : Application
{
    private const string AppUserModelId = "YeiJ.ffMeowpeg";

    private readonly IServiceProvider services;

    public App()
    {
        TrySetAppUserModelId();
        InitializeComponent();
        services = AppServices.Build();
    }

    public static Window? MainWindowInstance { get; private set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var window = services.GetRequiredService<MainWindow>();
        MainWindowInstance = window;
        window.Activate();
    }

    private static void TrySetAppUserModelId()
    {
        try
        {
            SetCurrentProcessExplicitAppUserModelID(AppUserModelId);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            // Taskbar grouping is cosmetic; a missing shell entry point must not block startup.
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appUserModelId);
}

namespace MeshCoreTracker;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var page = new MainPage();
        var window = new Window(page)
        {
            Title = "MeshCore Tracker"
        };

#if WINDOWS
        Microsoft.UI.Windowing.AppWindow? appWindow = null;
        var closeSequenceRunning = false;
        var allowFinalDestroy = false;

        void TryHookNativeClosing()
        {
            if (appWindow is not null)
                return;

            if (window.Handler?.PlatformView is not Microsoft.Maui.MauiWinUIWindow nativeWindow)
                return;

            appWindow = nativeWindow.AppWindow;

            appWindow.Closing += async (sender, args) =>
            {
                if (allowFinalDestroy)
                    return;

                // La X / Alt+F4 viene temporaneamente annullata:
                // la finestra deve restare viva finché seriale e polling non sono chiusi.
                args.Cancel = true;

                if (closeSequenceRunning)
                    return;

                closeSequenceRunning = true;
                try
                {
                    var canClose = await page.PrepareForCloseAsync();
                    if (!canClose)
                    {
                        closeSequenceRunning = false;
                        return;
                    }

                    // AppWindow.Destroy() non rilancia AppWindow.Closing.
                    allowFinalDestroy = true;
                    sender.Destroy();
                }
                catch (Exception ex)
                {
                    closeSequenceRunning = false;
                    await page.ReportCloseFailureAsync(ex.Message);
                }
            };
        }

        window.HandlerChanged += (_, _) => TryHookNativeClosing();
        window.Created += (_, _) => TryHookNativeClosing();
#endif

        // Fallback: copre distruzioni non originate dalla normale X di Windows.
        window.Destroying += (_, _) => page.ShutdownForExit();
        return window;
    }
}

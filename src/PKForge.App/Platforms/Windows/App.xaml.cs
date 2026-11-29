namespace PKForge.App.WinUI;

/// <summary>The WinUI application PKForge runs in on Windows: MAUI builds everything else.</summary>
public partial class App : MauiWinUIApplication
{
    public App()
    {
        InitializeComponent();
    }

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}

namespace PKForge.App.Services;

/// <summary>
/// What the platform PKForge runs on offers, for the menus that would otherwise point at it.
/// Android has home-screen widgets and launcher shortcuts; Windows has neither, and a desktop
/// has a keyboard and a mouse beside the pad.
/// </summary>
public static class PlatformFeatures
{
#if ANDROID
    public static bool HomeWidgets => true;
    public static bool IsDesktop => false;
#else
    public static bool HomeWidgets => false;
    public static bool IsDesktop => true;
#endif
}

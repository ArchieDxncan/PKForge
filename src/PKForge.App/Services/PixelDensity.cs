namespace PKForge.App.Services;

/// <summary>
/// Canvas pixels per layout unit, for painters that size their drawing in layout units. On
/// Android that is the display's density; on Windows PKForge scales its windows up to the
/// handheld's proportions and its canvases draw at that scale too (see WindowsScaler).
/// </summary>
public static class PixelDensity
{
    public static float PixelsPerDip =>
#if WINDOWS
        Platforms.Windows.WindowsScaler.PixelsPerDip;
#else
        (float)DeviceDisplay.MainDisplayInfo.Density;
#endif
}

using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using SkiaSharp.Views.Windows;

namespace PKForge.App.Platforms.Windows;

/// <summary>
/// Makes a PC window look like the handheld PKForge was drawn for. The native screens (Home's
/// shelf and tiles, the menus) are sized in the Thor's units: its 1920×1080 panel is 960×540 of
/// them. A full-screen PC window has 1280 to 2560 such units across, so everything came out small
/// in a sea of space. Each window's content is therefore laid out at the Thor's 960×540 (wider or
/// taller as the window's shape asks) and scaled up to fill the window, times the UI scale setting,
/// as Android scales its density for that setting.
///
/// Text and vector shapes stay sharp under the scale; the Skia canvases would not (they draw at
/// the screen's DPI, then would be stretched), so each one is told to draw at the scaled DPI.
/// </summary>
internal static class WindowsScaler
{
    // The Thor's 1920×1080 panel at density 2.
    private const double ThorWidth = 960, ThorHeight = 540;

    private sealed class Box { public double Scale = 1; }

    private static readonly ConditionalWeakTable<XamlRoot, Box> Scales = new();
    private static readonly List<WeakReference<SKXamlCanvas>> Canvases = [];
    private static readonly List<WeakReference<Microsoft.UI.Xaml.Window>> OpenWindows = [];

    /// <summary>Canvas pixels per layout unit in the main window: the DPI scale times PKForge's own scale.</summary>
    public static float PixelsPerDip { get; private set; } = 1;

    /// <summary>Reads every Skia canvas as it is made (from MauiProgram, before any is).</summary>
    public static void Register()
    {
        SkiaSharp.Views.Maui.Handlers.SKCanvasViewHandler.SKCanvasViewMapper.AppendToMapping("PKForgeWindowsScale", (handler, _) =>
        {
            if (handler.PlatformView is SKXamlCanvas canvas) Track(canvas);
        });
        Services.UiScaleSetting.Changed += () =>
        {
            foreach (var reference in OpenWindows.ToArray())
                if (reference.TryGetTarget(out var window)) Apply(window);
        };
    }

    /// <summary>Scales <paramref name="window"/>'s content now and whenever the window changes size.</summary>
    public static void Attach(Microsoft.UI.Xaml.Window window)
    {
        OpenWindows.RemoveAll(reference => !reference.TryGetTarget(out _));
        OpenWindows.Add(new WeakReference<Microsoft.UI.Xaml.Window>(window));
        window.SizeChanged += (_, _) => Apply(window);
        window.Activated += (_, _) => Apply(window); // MAUI sets the content after the window is made
        Apply(window);
    }

    private static void Apply(Microsoft.UI.Xaml.Window window)
    {
        try { ApplyCore(window); }
        catch (System.Runtime.InteropServices.COMException)
        {
            // The window already closed (the app closing to apply an update): nothing left to scale.
        }
    }

    private static void ApplyCore(Microsoft.UI.Xaml.Window window)
    {
        if (window.Content is not FrameworkElement root) return;
        var bounds = window.Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        // The Thor's units across the window's tighter side, times the UI scale setting.
        var factor = Services.UiScaleSetting.LayoutFactor;
        var scale = Math.Max(0.5, Math.Min(bounds.Width / ThorWidth, bounds.Height / ThorHeight) * factor);
        Services.UiScaleSetting.AppliedLayoutFactor = factor; // applied live: nothing waits for a restart

        root.HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Left;
        root.VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Top;
        root.Width = bounds.Width / scale;
        root.Height = bounds.Height / scale;
        if (root.RenderTransform is ScaleTransform current) { current.ScaleX = scale; current.ScaleY = scale; }
        else root.RenderTransform = new ScaleTransform { ScaleX = scale, ScaleY = scale };

        if (root.XamlRoot is { } xamlRoot)
        {
            var box = Scales.GetOrCreateValue(xamlRoot);
            var changed = Math.Abs(box.Scale - scale) > 1e-3;
            box.Scale = scale;
            if (window == WindowsWindows.Main) PixelsPerDip = (float)(xamlRoot.RasterizationScale * scale);
            if (changed) RefreshCanvases();
        }
    }

    // ── Skia canvases ────────────────────────────────────────────────────────
    // SKXamlCanvas draws a bitmap of its size times its Dpi, which it reads from the XamlRoot (the
    // monitor's scale) when loaded and whenever the root changes. Its setter is private: the scaled
    // value is put back right after each of those. Should a SkiaSharp update rename it, the canvas
    // keeps drawing at the monitor's scale, a little soft but correct.

    private static readonly PropertyInfo? DpiProperty =
        typeof(SKXamlCanvas).GetProperty("Dpi", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
    private static readonly MethodInfo? UpdateBrushScale =
        typeof(SKXamlCanvas).GetMethod("UpdateBrushScale", BindingFlags.Instance | BindingFlags.NonPublic);

    private static void Track(SKXamlCanvas canvas)
    {
        if (Canvases.Any(reference => reference.TryGetTarget(out var known) && known == canvas)) return;
        Canvases.RemoveAll(reference => !reference.TryGetTarget(out _));
        Canvases.Add(new WeakReference<SKXamlCanvas>(canvas));
        XamlRoot? watched = null;
        void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => ApplyDpi(canvas);
        // Added after the canvas's own handlers, so these run after it has read the monitor's scale.
        canvas.Loaded += (_, _) =>
        {
            if (watched is not null) watched.Changed -= RootChanged;
            watched = canvas.XamlRoot;
            if (watched is not null) watched.Changed += RootChanged;
            ApplyDpi(canvas);
        };
        canvas.Unloaded += (_, _) =>
        {
            if (watched is not null) watched.Changed -= RootChanged;
            watched = null;
        };
        ApplyDpi(canvas);
    }

    private static void ApplyDpi(SKXamlCanvas canvas)
    {
        if (DpiProperty is null || canvas.XamlRoot is not { } root) return;
        var scale = Scales.TryGetValue(root, out var box) ? box.Scale : 1;
        var dpi = root.RasterizationScale * scale;
        if (Math.Abs(canvas.Dpi - dpi) < 1e-3) return;
        try
        {
            DpiProperty.SetValue(canvas, dpi);
            UpdateBrushScale?.Invoke(canvas, null);
            canvas.Invalidate();
        }
        catch (Exception error) when (error is TargetInvocationException or ArgumentException or MethodAccessException)
        {
            Services.AppLog.Warn("scale", $"A canvas keeps the monitor's scale: {error.Message}");
        }
    }

    private static void RefreshCanvases()
    {
        Canvases.RemoveAll(reference => !reference.TryGetTarget(out _));
        foreach (var reference in Canvases.ToArray())
            if (reference.TryGetTarget(out var canvas)) ApplyDpi(canvas);
    }
}

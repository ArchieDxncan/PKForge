using PKForge.Infrastructure;

namespace PKForge.App.Services;

/// <summary>The active bank's box names and wallpapers, stored beside its index: each bank has its own.</summary>
public static class BankBoxDecor
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, BankBoxNames> NamesByBank = new(StringComparer.Ordinal);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, BankBoxWallpapers> WallpapersByBank = new(StringComparer.Ordinal);

    private static string Root =>
        IPlatformApplication.Current?.Services.GetService<BankShelf>()?.ActiveRoot ?? Path.Combine(FileSystem.AppDataDirectory, BankShelf.MainFolder);

    public static BankBoxNames Names => NamesByBank.GetOrAdd(Root, root => new BankBoxNames(root));

    public static BankBoxWallpapers Wallpapers => WallpapersByBank.GetOrAdd(Root, root => new BankBoxWallpapers(root));

    /// <summary>The box's name, or "Box 07" when it has none.</summary>
    public static string Label(int box) => Names.Get(box) ?? $"Box {box + 1:00}";
}

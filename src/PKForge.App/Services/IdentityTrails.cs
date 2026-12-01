using PKForge.Infrastructure;

namespace PKForge.App.Services;

/// <summary>The app's one identity trail (<see cref="Domain.IIdentityTrail"/>): the engine notes
/// conversions into it, the HOME tracker follows it.</summary>
public static class IdentityTrails
{
    private static readonly Lazy<FileIdentityTrail> Trail = new(() =>
        new FileIdentityTrail(Path.Combine(FileSystem.AppDataDirectory, FileIdentityTrail.FileName)));

    public static FileIdentityTrail Shared => Trail.Value;
}

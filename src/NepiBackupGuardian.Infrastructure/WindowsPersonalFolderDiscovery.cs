using NepiBackupGuardian.Core.Engine;

namespace NepiBackupGuardian.Infrastructure;

public sealed class WindowsPersonalFolderDiscovery : IPersonalFolderDiscovery
{
    public IReadOnlyList<DiscoveredFolder> DiscoverStandardFolders()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var entries = new List<DiscoveredFolder>
        {
            Build("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
            Build("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            Build("Downloads", Path.Combine(userProfile, "Downloads")),
            Build("Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
            Build("Videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)),
            Build("Music", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic))
        };

        return entries;
    }

    public DiscoveredFolder CreateCustomFolderSelection(string path, string? displayName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        var name = string.IsNullOrWhiteSpace(displayName)
            ? Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            : displayName;

        return new DiscoveredFolder(
            string.IsNullOrEmpty(name) ? fullPath : name,
            fullPath,
            Directory.Exists(fullPath),
            IsCustom: true);
    }

    private static DiscoveredFolder Build(string displayName, string path)
    {
        var exists = !string.IsNullOrWhiteSpace(path) && Directory.Exists(path);
        return new DiscoveredFolder(displayName, path, exists, IsCustom: false);
    }
}

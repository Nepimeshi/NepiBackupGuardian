using System.Runtime.InteropServices;
using System.Text;
using NepiBackupGuardian.Core.Abstractions;

namespace NepiBackupGuardian.Infrastructure;

public sealed class WindowsVolumeIdentityProvider : IVolumeIdentityProvider
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(
        string lpszVolumeMountPoint,
        StringBuilder lpszVolumeName,
        uint cchBufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformationW(
        string lpRootPathName,
        StringBuilder? lpVolumeNameBuffer,
        int nVolumeNameSize,
        out uint lpVolumeSerialNumber,
        out uint lpMaximumComponentLength,
        out uint lpFileSystemFlags,
        StringBuilder? lpFileSystemNameBuffer,
        int nFileSystemNameSize);

    public VolumeIdentity GetVolumeIdentity(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new VolumeIdentity(null, null, null);
        }

        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrWhiteSpace(root))
            {
                return new VolumeIdentity(null, null, null);
            }

            if (!root.EndsWith('\\'))
            {
                root += "\\";
            }

            string? guidPath = null;
            var guidBuffer = new StringBuilder(128);
            if (GetVolumeNameForVolumeMountPointW(root, guidBuffer, (uint)guidBuffer.Capacity))
            {
                guidPath = guidBuffer.ToString();
            }

            string? serial = null;
            string? fsFormat = null;
            var fsBuffer = new StringBuilder(64);
            if (GetVolumeInformationW(root, null, 0, out var serialNum, out _, out _, fsBuffer, fsBuffer.Capacity))
            {
                serial = serialNum.ToString("X8");
                fsFormat = fsBuffer.Length > 0 ? fsBuffer.ToString() : null;
            }

            return new VolumeIdentity(guidPath, serial, fsFormat);
        }
        catch
        {
            return new VolumeIdentity(null, null, null);
        }
    }
}

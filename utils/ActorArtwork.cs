using System.Runtime.InteropServices;

namespace dy.net.utils;

public static class ActorArtwork
{
    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int Link(string source, string destination);
    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string destination, string source, IntPtr reserved);

    // Keep .actors compatible with media servers without storing another copy on the same volume.
    public static void EnsureLocalImage(string source, string destination)
    {
        if (File.Exists(destination)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(destination));
        try
        {
            bool linked = OperatingSystem.IsWindows()
                ? CreateHardLink(destination, source, IntPtr.Zero)
                : Link(source, destination) == 0;
            if (linked || File.Exists(destination)) return;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException)
        { /* Unsupported filesystem/runtime: retain the existing copy behavior. */ }
        try { File.Copy(source, destination, overwrite: false); }
        catch (IOException) when (File.Exists(destination)) { }
    }
}

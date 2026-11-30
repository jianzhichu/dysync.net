using System.Text;

namespace dy.net.utils;

public static class AudioExportFileName
{
    public static string Create(string customName, string sourcePath, string title, string format)
    {
        var name = string.IsNullOrWhiteSpace(customName)
            ? Path.GetFileNameWithoutExtension((sourcePath ?? "").Replace('\\', '/')) : customName.Trim();
        if (string.IsNullOrWhiteSpace(name)) name = title;
        if (string.IsNullOrWhiteSpace(name)) name = "音频";
        foreach (var extension in new[] { ".mp3", ".m4a", ".mp4", ".mkv", ".mov", ".aac", ".wav" })
        {
            if (!name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) continue;
            name = name[..^extension.Length];
            break;
        }
        name = string.Concat(name.Select(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c) ? '_' : c)).Trim().Trim('.');
        // Leave room for the extension and temporary suffix on filesystems with 255-byte names.
        var builder = new StringBuilder();
        var bytes = 0;
        foreach (var rune in name.EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > 180) break;
            builder.Append(rune.ToString());
            bytes += rune.Utf8SequenceLength;
        }
        name = builder.ToString().TrimEnd(' ', '.');
        if (string.IsNullOrWhiteSpace(name)) name = "音频";
        var stem = name.Split('.')[0].ToUpperInvariant();
        if (new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }.Contains(stem)) name = "_" + name;
        return name + "." + format;
    }
}

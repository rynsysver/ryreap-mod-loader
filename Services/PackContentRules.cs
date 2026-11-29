namespace Ryreap.ModLoader.Services;

/// <summary>
/// Packs are data-only. These rules are shared by the installer (every install path: local file, folder, or repository)
/// and by the RyreapPackBuilder tool, so nothing executable can get into an installed pack.
/// </summary>
public static class PackContentRules
{
    /// <summary>Program, script, and installer types that are never allowed in a pack.</summary>
    public static readonly IReadOnlySet<string> BlockedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".com", ".scr", ".pif", ".cpl", ".msi", ".msp", ".msix", ".appx", ".sys", ".drv", ".ocx",
        ".bat", ".cmd", ".ps1", ".psm1", ".psd1", ".ps1xml", ".vbs", ".vbe", ".js", ".jse", ".mjs", ".cjs", ".wsf", ".wsh",
        ".hta", ".jar", ".py", ".pyw", ".sh", ".lnk", ".url", ".reg", ".inf", ".scf", ".application", ".gadget",
        ".so", ".dylib", ".apk", ".class", ".wasm"
    };

    public static bool HasBlockedExtension(string path) => BlockedExtensions.Contains(Path.GetExtension(path));

    /// <summary>
    /// Returns a reason if the file starts like a program (Windows "MZ" or Linux "ELF" header), whatever its name; otherwise null.
    /// Reads at most 4 bytes.
    /// </summary>
    public static string? DetectProgramHeader(string fullPath)
    {
        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> header = stackalloc byte[4];
        var read = stream.ReadAtLeast(header, 4, throwOnEndOfStream: false);
        if (read >= 2 && header[0] == (byte)'M' && header[1] == (byte)'Z') return "this file is a Windows program even though its name doesn't say so";
        if (read >= 4 && header[0] == 0x7F && header[1] == (byte)'E' && header[2] == (byte)'L' && header[3] == (byte)'F') return "this file is a program";
        return null;
    }

    /// <summary>Throws if the file is not allowed in a pack. <paramref name="relativePath"/> is used in the message.</summary>
    public static void EnsureDataOnly(string fullPath, string relativePath, Func<string, Exception> createError)
    {
        if (HasBlockedExtension(relativePath))
            throw createError($"Packs are data-only; executable or script files are not allowed: {relativePath}");
        if (DetectProgramHeader(fullPath) is string reason)
            throw createError($"Packs are data-only; {reason}: {relativePath}");
    }
}

namespace Bob1.Modules.Media.Application;

/// <summary>
/// Identifies an upload by its first bytes. Only these formats are accepted, so nothing the browser could run (HTML, SVG, scripts)
/// is ever served from the API's own address.
/// </summary>
internal static class MediaSniffer
{
    public const long MaxImageBytes = 15L * 1024 * 1024;
    public const long MaxVideoBytes = 60L * 1024 * 1024;
    public const long MaxFileBytes = 20L * 1024 * 1024;

    public static (MediaKind Kind, string ContentType)? Detect(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return (MediaKind.Image, "image/jpeg");
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A)
            return (MediaKind.Image, "image/png");
        if (b.Length >= 6 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F' && b[3] == '8' && (b[4] == '7' || b[4] == '9') && b[5] == 'a')
            return (MediaKind.Image, "image/gif");
        if (b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P')
            return (MediaKind.Image, "image/webp");
        if (b.Length >= 12 && b[4] == 'f' && b[5] == 't' && b[6] == 'y' && b[7] == 'p')
        {
            // ISO base media: a QuickTime brand is a .mov, the others are MP4 (HEIC/AVIF pictures share the box, they are refused).
            var brand = System.Text.Encoding.ASCII.GetString(b.Slice(8, 4));
            if (brand == "qt  ") return (MediaKind.Video, "video/quicktime");
            if (brand is "heic" or "heix" or "mif1" or "msf1" or "avif" or "avis") return null;
            return (MediaKind.Video, "video/mp4");
        }
        if (b.Length >= 4 && b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3) return (MediaKind.Video, "video/webm");
        if (b.Length >= 5 && b[0] == '%' && b[1] == 'P' && b[2] == 'D' && b[3] == 'F' && b[4] == '-') return (MediaKind.File, "application/pdf");
        return null;
    }

    /// <summary>Programs, scripts and web pages: refused, whatever they are called inside the app (they could run, or spread malware).</summary>
    private static readonly HashSet<string> BlockedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".bat", ".cmd", ".com", ".scr", ".pif", ".ps1", ".psm1", ".vbs", ".vbe", ".wsf", ".js", ".mjs", ".jse", ".jar", ".apk", ".aab",
        ".dll", ".sh", ".bash", ".app", ".dmg", ".pkg", ".deb", ".rpm", ".iso", ".lnk", ".reg", ".hta", ".cpl", ".html", ".htm", ".xhtml", ".shtml", ".svg", ".xml", ".xsl"
    };

    /// <summary>Ordinary documents get their real type; anything else is an opaque download.</summary>
    private static readonly Dictionary<string, string> FileTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf", [".txt"] = "text/plain", [".csv"] = "text/csv", [".md"] = "text/plain", [".rtf"] = "application/rtf", [".json"] = "application/json",
        [".doc"] = "application/msword", [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xls"] = "application/vnd.ms-excel", [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".ppt"] = "application/vnd.ms-powerpoint", [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".odt"] = "application/vnd.oasis.opendocument.text", [".ods"] = "application/vnd.oasis.opendocument.spreadsheet", [".odp"] = "application/vnd.oasis.opendocument.presentation",
        [".zip"] = "application/zip", [".gpx"] = "application/gpx+xml", [".mp3"] = "audio/mpeg", [".m4a"] = "audio/mp4", [".wav"] = "audio/wav", [".ogg"] = "audio/ogg"
    };

    public static bool IsBlockedFileName(string? name) => !string.IsNullOrWhiteSpace(name) && BlockedExtensions.Contains(Path.GetExtension(name.Trim()));

    /// <summary>Decided from the extension of a file we cannot identify by content; unknown extensions are opaque downloads.</summary>
    public static string ContentTypeForFileName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && FileTypes.TryGetValue(Path.GetExtension(name.Trim()), out var type) ? type : "application/octet-stream";

    public static long LimitFor(MediaKind kind) => kind switch { MediaKind.Image => MaxImageBytes, MediaKind.Video => MaxVideoBytes, _ => MaxFileBytes };

    /// <summary>A file name that is safe to store and to put in a header: no path, no control characters, at most 100 characters.</summary>
    public static string CleanFileName(string? name, string contentType)
    {
        var fallback = "fichier" + contentType switch
        {
            "image/jpeg" => ".jpg", "image/png" => ".png", "image/gif" => ".gif", "image/webp" => ".webp",
            "video/mp4" => ".mp4", "video/quicktime" => ".mov", "video/webm" => ".webm", "application/pdf" => ".pdf", "text/plain" => ".txt", _ => ""
        };
        if (string.IsNullOrWhiteSpace(name)) return fallback;
        var leaf = name.Replace('\\', '/').Split('/')[^1];
        var clean = new string(leaf.Where(c => !char.IsControl(c) && c != '"' && c != ';').ToArray()).Trim();
        if (clean.Length == 0) return fallback;
        return clean.Length > 100 ? clean[^100..] : clean;
    }
}

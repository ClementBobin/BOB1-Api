using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Bob1.Modules.Messaging.Application;

internal sealed record LinkPreviewData(string Url, string? Title, string? Description, string? ImageUrl, string? SiteName);

/// <summary>
/// Reads the Open Graph tags of the first link of a message. The server fetches URLs written by users, so every
/// connection goes through <see cref="SafeConnect"/>: a name that resolves to a private address is refused (SSRF).
/// </summary>
internal sealed partial class LinkPreviewFetcher(IHttpClientFactory http, ILogger<LinkPreviewFetcher> log)
{
    public const string ClientName = "link-preview";
    private const int MaxBytes = 512 * 1024;

    [GeneratedRegex(@"https?://[^\s<>""']+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlPattern();

    [GeneratedRegex(@"<meta\s+[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex MetaTag();

    [GeneratedRegex(@"(?<k>property|name)\s*=\s*[""'](?<v>[^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex KeyAttr();

    [GeneratedRegex(@"content\s*=\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)')", RegexOptions.IgnoreCase)]
    private static partial Regex ContentAttr();

    [GeneratedRegex(@"<title[^>]*>(?<t>.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitleTag();

    public static string? FirstUrl(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var m = UrlPattern().Match(text);
        if (!m.Success) return null;
        var url = m.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']');
        return Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && url.Length <= 2000 ? url : null;
    }

    public async Task<LinkPreviewData?> FetchAsync(string url, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(6));
            var client = http.CreateClient(ClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("Bob1LinkPreview/1.0");
            request.Headers.Accept.ParseAdd("text/html");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType is not "text/html" and not "application/xhtml+xml")
                return null;

            // Only the head matters: read at most 512 KB.
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            var buffer = new byte[MaxBytes];
            var read = 0;
            while (read < buffer.Length)
            {
                var n = await stream.ReadAsync(buffer.AsMemory(read), timeout.Token);
                if (n == 0) break;
                read += n;
            }
            var html = System.Text.Encoding.UTF8.GetString(buffer, 0, read);
            var final = response.RequestMessage?.RequestUri ?? new Uri(url);
            return Parse(html, final, url);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogDebug(ex, "No link preview for {Url}", url);
            return null;
        }
    }

    internal static LinkPreviewData? Parse(string html, Uri pageUri, string originalUrl)
    {
        var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match tag in MetaTag().Matches(html))
        {
            var key = KeyAttr().Match(tag.Value);
            var content = ContentAttr().Match(tag.Value);
            if (key.Success && content.Success) meta.TryAdd(key.Groups["v"].Value, WebUtility.HtmlDecode(content.Groups["v"].Value).Trim());
        }

        string? Pick(params string[] keys) => keys.Select(k => meta.GetValueOrDefault(k)).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        var title = Pick("og:title", "twitter:title")
                    ?? (TitleTag().Match(html) is { Success: true } t ? WebUtility.HtmlDecode(t.Groups["t"].Value).Trim() : null);
        var description = Pick("og:description", "twitter:description", "description");
        var image = Pick("og:image", "twitter:image");
        if (image is not null)
            image = Uri.TryCreate(pageUri, image, out var abs) && abs.Scheme is "http" or "https" && abs.AbsoluteUri.Length <= 2000 ? abs.AbsoluteUri : null;
        var site = Pick("og:site_name") ?? pageUri.Host;

        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(description) && image is null) return null;
        return new LinkPreviewData(originalUrl, Cut(title, 300), Cut(description, 600), image, Cut(site, 100));
    }

    private static string? Cut(string? s, int max) => s is null ? null : s.Length > max ? s[..max] : s;
}

internal static class SafeConnect
{
    public static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addresses = (await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct)).Where(IsPublic).ToArray();
        if (addresses.Length == 0) throw new HttpRequestException("Refused: the address is not public.");

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }

    internal static bool IsPublic(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return false;

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return !(b[0] is 0 or 10 or 127 || b[0] >= 224
                     || (b[0] == 100 && b[1] is >= 64 and <= 127)       // carrier-grade NAT
                     || (b[0] == 169 && b[1] == 254)                    // link-local, cloud metadata
                     || (b[0] == 172 && b[1] is >= 16 and <= 31)
                     || (b[0] == 192 && b[1] == 168));
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return !(ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || (ip.GetAddressBytes()[0] & 0xFE) == 0xFC);   // fc00::/7
        return false;
    }
}

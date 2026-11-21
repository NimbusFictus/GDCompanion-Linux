using System.Net;
using System.Text.RegularExpressions;

namespace GrimDawnCompanion.Core;

/// <summary>What the client got for a link: the build as Grim Tools ids and the item database to translate them.</summary>
public sealed record GtFetched(GtBuild Build, GtDatabase Database);

/// <summary>
/// Loads a Grim Tools build the way the Grim Tools page does itself: the calculator page (it carries the data token and the version of the
/// item database), then the build data with that token, then the item database and the English texts (cached on disk per version).
/// Identifies itself honestly as GDCompanion. Only for the link the user entered; nothing is sent about the user.
/// </summary>
public static partial class GrimToolsClient
{
    private const string Site = "https://www.grimtools.com";

    public static async Task<GtFetched> FetchAsync(string linkOrCode, string cacheDirectory, string userAgent, HttpMessageHandler? handler = null, CancellationToken cancellationToken = default)
    {
        var code = GtLink.ExtractCode(linkOrCode) ?? throw new GrimToolsException("That is not a Grim Tools build link. It looks like https://www.grimtools.com/calc/V9n5epaZ");
        using var http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        http.Timeout = TimeSpan.FromSeconds(90);
        http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);

        var pageUrl = GtLink.PageUrl(code);
        var html = await GetTextAsync(http, pageUrl, null, "the build page", cancellationToken);
        var token = TokenRegex().Match(html);
        if (!token.Success) throw new GrimToolsException("The Grim Tools page has no build data token. The link may be wrong or the site changed its page.");
        var title = TitleRegex().Match(html) is { Success: true } t ? WebUtility.HtmlDecode(t.Groups[1].Value).Replace(" - Grim Dawn Build Calculator", "").Trim() : "";
        var version = VersionRegex().Match(html) is { Success: true } v ? v.Groups[1].Value : "0";

        var json = await GetTextAsync(http, $"{Site}/load_calc_data.php?t={token.Groups[1].Value}", pageUrl, "the build data", cancellationToken);
        var build = GtBuildParser.Parse(json, code, title);

        Directory.CreateDirectory(cacheDirectory);
        var dbText = await CachedAsync(http, cacheDirectory, "itemdb", version, $"{Site}/db/itemdb/itemdb.js?{version}", pageUrl, "the item database", cancellationToken);
        var textText = await CachedAsync(http, cacheDirectory, "texts-en", version, $"{Site}/db/itemdb/l10n/en.js?{version}", pageUrl, "the item names", cancellationToken);
        var calcText = await CachedAsync(http, cacheDirectory, "calc", version, $"{Site}/calc/calc.js?{version}", pageUrl, "the skill data", cancellationToken);
        return new GtFetched(build, new GtDatabase(dbText, textText, calcText));
    }

    private static async Task<string> CachedAsync(HttpClient http, string dir, string kind, string version, string url, string referer, string what, CancellationToken ct)
    {
        var path = Path.Combine(dir, $"grimtools-{kind}-{version}.js");
        // older versions of the same file are no longer needed
        foreach (var old in Directory.EnumerateFiles(dir, $"grimtools-{kind}-*.js"))
            if (!string.Equals(old, path, StringComparison.Ordinal)) { try { File.Delete(old); } catch (IOException) { } }
        if (File.Exists(path) && new FileInfo(path).Length > 1000)
        {
            try { return await File.ReadAllTextAsync(path, ct); } catch (IOException) { /* fall through and download again */ }
        }
        var text = await GetTextAsync(http, url, referer, what, ct);
        var temporary = path + ".new";
        await File.WriteAllTextAsync(temporary, text, ct);
        File.Move(temporary, path, true);
        return text;
    }

    private static async Task<string> GetTextAsync(HttpClient http, string url, string? referer, string what, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (referer is not null) request.Headers.Referrer = new Uri(referer);
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.NotFound) throw new GrimToolsException($"Grim Tools does not know {what} (404). Check the link.");
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                throw new GrimToolsException($"Grim Tools refused {what} ({(int)response.StatusCode}). Try again later; if it keeps happening the site may block automatic requests.");
            if (!response.IsSuccessStatusCode) throw new GrimToolsException($"Grim Tools answered {(int)response.StatusCode} for {what}.");
            return await response.Content.ReadAsStringAsync(ct);
        }
        catch (HttpRequestException ex) { throw new GrimToolsException($"Could not reach Grim Tools for {what}: {ex.Message}", ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new GrimToolsException($"Grim Tools took too long to answer for {what}.", ex); }
    }

    [GeneratedRegex(@"_calcDataToken'\]\s*=\s*""([A-Za-z0-9_.\-]{20,})""", RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();

    [GeneratedRegex(@"<title>([^<]*)</title>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TitleRegex();

    [GeneratedRegex(@"itemdb\.js\?(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex VersionRegex();
}

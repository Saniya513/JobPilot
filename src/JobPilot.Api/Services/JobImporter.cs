using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JobPilot.Api.Services;

/// <summary>What could be read from a job posting page. Any field can be missing.</summary>
public record ImportedJob(string? Company, string? Position, string? Location, string? JobDescription,
    decimal? SalaryMin, decimal? SalaryMax, string JobUrl, string Source);

public class JobImportException(string message) : Exception(message);

/// <summary>
/// Downloads a job posting page and reads the job details out of it: first from structured data (JSON-LD),
/// and if the page has none, by asking Claude to read the page's text (when an API key is set), else from meta tags.
/// </summary>
public class JobImporter(HttpClient http, ILogger<JobImporter> logger, IJobPageExtractor extractor)
{
    /// <summary>Enough for any real job description, while keeping the Claude call small.</summary>
    private const int MaxPageTextChars = 30_000;

    public const string HttpClientName = "job-import";
    private const int MaxBytes = 3 * 1024 * 1024;

    public async Task<ImportedJob> ImportAsync(string url, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new JobImportException("Enter a full http:// or https:// link to the job posting.");

        string html;
        try
        {
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
                throw new JobImportException($"The site answered {(int)response.StatusCode}. Some job sites (LinkedIn, Indeed) block automatic reading; paste the description instead.");
            if (response.Content.Headers.ContentLength > MaxBytes)
                throw new JobImportException("That page is too large to read.");
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream);
            var buffer = new char[MaxBytes];
            var read = await reader.ReadBlockAsync(buffer.AsMemory(), ct);
            html = new string(buffer, 0, read);
        }
        catch (HttpRequestException ex)
        {
            logger.LogInformation(ex, "Job import failed for {Url}", uri);
            throw new JobImportException("Couldn't reach that page. Check the link, or paste the description instead.");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new JobImportException("The page took too long to answer.");
        }

        var job = JobPostingParser.Parse(html, uri.ToString());
        if (job.Source == "json-ld" && job.Company is not null && job.Position is not null) return job;

        // No usable structured data (meta tags usually give only a title), so let Claude read the page itself.
        var text = JobPostingParser.PageText(html);
        if (text.Length < 200) return job;
        if (text.Length > MaxPageTextChars) text = text[..MaxPageTextChars];
        var ai = await extractor.ExtractAsync(text, uri.ToString(), ct);
        if (ai is null) return job;

        var fromClaude = JobPostingParser.Tidy(new ImportedJob(ai.Company, ai.Position, ai.Location, ai.JobDescription,
            ai.SalaryMin, ai.SalaryMax, job.JobUrl, "claude"));
        return fromClaude with
        {
            Company = fromClaude.Company ?? job.Company, Position = fromClaude.Position ?? job.Position, Location = fromClaude.Location ?? job.Location,
            JobDescription = fromClaude.JobDescription ?? job.JobDescription,
            SalaryMin = fromClaude.SalaryMin ?? job.SalaryMin, SalaryMax = fromClaude.SalaryMax ?? job.SalaryMax,
        };
    }

    /// <summary>
    /// Stops the importer from being used to reach the server's own network (SSRF).
    /// It runs when the connection is opened, after DNS lookup, so a hostname that resolves to 127.0.0.1 is blocked too.
    /// </summary>
    public static async ValueTask<Stream> ConnectToPublicAddressOnly(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
        var target = addresses.FirstOrDefault(IsPublic)
            ?? throw new HttpRequestException($"{context.DnsEndPoint.Host} is not a public address.");
        var socket = new Socket(target.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(target, context.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public static bool IsPublic(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return false;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return !(b[0] == 10 || b[0] == 0 || b[0] >= 224
                     || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                     || (b[0] == 192 && b[1] == 168)
                     || (b[0] == 169 && b[1] == 254)      // link-local, incl. cloud metadata 169.254.169.254
                     || (b[0] == 100 && b[1] >= 64 && b[1] <= 127));
        }
        return !(ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || ip.Equals(IPAddress.IPv6Any)
                 || (ip.GetAddressBytes()[0] & 0xFE) == 0xFC); // unique local fc00::/7
    }
}

/// <summary>
/// Reads job details from a posting's HTML. Most job boards embed a schema.org "JobPosting" as JSON-LD
/// for Google Jobs, so that's tried first; page meta tags are the fallback.
/// </summary>
public static partial class JobPostingParser
{
    public static ImportedJob Parse(string html, string url) => Tidy(ParseRaw(html, url));

    /// <summary>
    /// Clears values that aren't a real company or role, so the form leaves the field empty for the person to fill in.
    /// Seen on real sites: the page URL as the company, "Job Details" as the title, and an internal code in front of
    /// the company name ("08763 Citi Canada Technology Services ULC").
    /// </summary>
    public static ImportedJob Tidy(ImportedJob job)
    {
        var company = Clean(job.Company);
        if (company is not null)
        {
            company = LeadingCodeRegex().Replace(company, "");
            if (LooksLikeUrl(company)) company = null;
        }
        var position = Clean(job.Position);
        if (position is not null)
        {
            var place = TrailingPlaceRegex().Match(position);
            if (place.Success && IsPlace(place.Groups[1].Value)) position = position[..place.Index].TrimEnd(' ', '-', ',');
        }
        if (position is not null && (LooksLikeUrl(position) || GenericTitles.Contains(position.TrimEnd('.', ':')))) position = null;
        var location = Clean(job.Location);
        if (location is not null) location = Regex.Replace(location, @"\s*,\s*", ", ");
        return job with { Company = company, Position = position, Location = location };
    }

    // Some sites append the location to the title: "Junior Developer in Toronto, Ontario, CA, M2N 7E6".
    // The tail is cut only when it has a postal code, a province or state, or a country, so "Engineer in Test" stays whole.
    private static bool IsPlace(string tail) =>
        PostalCodeRegex().IsMatch(tail)
        || tail.Split(',').Skip(1).Select(p => p.Trim()).Any(p => Regions.Contains(p));

    private static readonly HashSet<string> Regions = new(StringComparer.OrdinalIgnoreCase)
    {
        "CA", "Canada", "US", "USA", "United States", "ON", "Ontario", "QC", "Quebec", "Québec", "BC", "British Columbia",
        "AB", "Alberta", "MB", "Manitoba", "SK", "Saskatchewan", "NS", "Nova Scotia", "NB", "New Brunswick",
        "NL", "Newfoundland and Labrador", "PE", "Prince Edward Island", "YT", "Yukon", "NT", "Northwest Territories", "NU", "Nunavut",
    };

    /// <summary>A company name without an internal code in front ("08763 Citi Canada" becomes "Citi Canada").</summary>
    public static string CleanCompany(string company)
    {
        var cleaned = LeadingCodeRegex().Replace(company.Trim(), "");
        return cleaned.Length > 0 ? cleaned : company.Trim();
    }

    private static bool LooksLikeUrl(string s) =>
        s.Contains("://") || s.StartsWith("www.", StringComparison.OrdinalIgnoreCase) || DomainRegex().IsMatch(s);

    private static readonly HashSet<string> GenericTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Job Details", "Job Detail", "Job Description", "Job Posting", "Job", "Jobs", "Careers", "Career Opportunities",
        "Job Opportunities", "Current Openings", "Apply", "Apply Now", "Search Jobs", "Job Search", "Home", "Candidate Portal",
    };

    private static ImportedJob ParseRaw(string html, string url)
    {
        foreach (Match m in JsonLdRegex().Matches(html))
        {
            try
            {
                using var doc = JsonDocument.Parse(WebUtility.HtmlDecode(m.Groups[1].Value).Trim(), new JsonDocumentOptions { AllowTrailingCommas = true });
                if (FindJobPosting(doc.RootElement) is { } posting) return FromJsonLd(posting, url);
            }
            catch (JsonException)
            {
                // Broken JSON-LD on the page: try the next block, then the meta tags.
            }
        }
        return FromMetaTags(html, url);
    }

    private static JsonElement? FindJobPosting(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in e.EnumerateArray())
                    if (FindJobPosting(item) is { } found) return found;
                break;
            case JsonValueKind.Object:
                if (e.TryGetProperty("@type", out var type) && TypeIs(type, "JobPosting")) return e;
                if (e.TryGetProperty("@graph", out var graph)) return FindJobPosting(graph);
                break;
        }
        return null;
    }

    private static bool TypeIs(JsonElement type, string name) => type.ValueKind switch
    {
        JsonValueKind.String => type.GetString() == name,
        JsonValueKind.Array => type.EnumerateArray().Any(t => t.ValueKind == JsonValueKind.String && t.GetString() == name),
        _ => false,
    };

    private static ImportedJob FromJsonLd(JsonElement p, string url)
    {
        var company = Str(p, "hiringOrganization", "name") ?? Str(p, "hiringOrganization");
        var description = HtmlToText(Str(p, "description"));
        var location = Location(p, description);
        decimal? min = null, max = null;
        if (p.TryGetProperty("baseSalary", out var salary) && salary.ValueKind == JsonValueKind.Object
            && salary.TryGetProperty("value", out var value))
        {
            if (value.ValueKind == JsonValueKind.Object)
            {
                min = Num(value, "minValue") ?? Num(value, "value");
                max = Num(value, "maxValue") ?? Num(value, "value");
            }
            else if (TryNum(value, out var single)) min = max = single;
        }

        return new ImportedJob(Clean(company), Clean(Str(p, "title")), location, description, min, max, url, "json-ld");
    }

    private static string? Location(JsonElement p, string? description)
    {
        if (p.TryGetProperty("jobLocationType", out var lt) && lt.ToString().Contains("TELECOMMUTE", StringComparison.OrdinalIgnoreCase))
            return "Remote";
        if (!p.TryGetProperty("jobLocation", out var loc)) return null;
        if (loc.ValueKind == JsonValueKind.Array) loc = loc.EnumerateArray().FirstOrDefault();
        if (loc.ValueKind != JsonValueKind.Object || !loc.TryGetProperty("address", out var addr)) return null;
        if (addr.ValueKind == JsonValueKind.String) return Clean(addr.GetString());
        var parts = new[] { City(Str(addr, "addressLocality"), description), Str(addr, "addressRegion") }.Where(s => !string.IsNullOrWhiteSpace(s));
        var text = string.Join(", ", parts);
        return text.Length > 0 ? text : Clean(Str(addr, "addressCountry"));
    }

    // Some career sites (Workday, for one) put an internal office code like "BMOPLACE" in addressLocality.
    // An all-caps single word is kept only when the description also uses it as a word (so "TORONTO" becomes "Toronto").
    private static string? City(string? locality, string? description)
    {
        locality = Clean(locality);
        if (locality is null || !OfficeCodeRegex().IsMatch(locality)) return locality;
        var asWord = new Regex($@"\b{Regex.Escape(locality)}\b", RegexOptions.IgnoreCase);
        if (description is null || !asWord.IsMatch(description)) return null;
        return char.ToUpperInvariant(locality[0]) + locality[1..].ToLowerInvariant();
    }

    private static ImportedJob FromMetaTags(string html, string url)
    {
        var title = Meta(html, "og:title") ?? Clean(WebUtility.HtmlDecode(TitleRegex().Match(html).Groups[1].Value));
        var site = Meta(html, "og:site_name");
        var description = Meta(html, "og:description") ?? Meta(html, "description");

        // Titles often look like "Backend Developer - Acme" or "Backend Developer at Acme | Careers".
        string? position = title, company = site;
        if (title is not null)
        {
            var noSuffix = title.Split(" | ")[0];
            var split = AtOrDashRegex().Match(noSuffix);
            if (split.Success)
            {
                position = split.Groups[1].Value.Trim();
                company ??= split.Groups[2].Value.Trim();
            }
            else position = noSuffix.Trim();
        }

        return new ImportedJob(Clean(company), Clean(position), null, Clean(description), null, null, url, "meta");
    }

    private static string? Meta(string html, string name)
    {
        foreach (Match m in MetaRegex().Matches(html))
        {
            var tag = m.Value;
            var key = Attr(tag, "property") ?? Attr(tag, "name");
            if (!name.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            if (Attr(tag, "content") is { } content) return Clean(WebUtility.HtmlDecode(content));
        }
        return null;
    }

    private static string? Attr(string tag, string attr)
    {
        var m = Regex.Match(tag, $@"\b{attr}\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase);
        return !m.Success ? null : m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
    }

    /// <summary>The visible text of a whole page: scripts, styles and other non-content parts removed.</summary>
    public static string PageText(string html)
    {
        var body = Regex.Replace(html, @"<(script|style|noscript|svg|template|head)\b.*?</\1\s*>", " ", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        body = Regex.Replace(body, @"<!--.*?-->", " ", RegexOptions.Singleline);
        return HtmlToText(body) ?? "";
    }

    /// <summary>Turns HTML description into readable plain text with line breaks and bullets.</summary>
    public static string? HtmlToText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return null;
        var text = WebUtility.HtmlDecode(html); // some sites double-encode the HTML
        text = Regex.Replace(text, @"<\s*li[^>]*>", "\n• ", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"<\s*(br|/p|/div|/h\d|/ul|/ol)[^>]*>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "<[^>]+>", "");
        text = WebUtility.HtmlDecode(text);
        text = Regex.Replace(text, @"[ \t ]+", " ");
        text = Regex.Replace(text, @" *\n *", "\n");
        text = Regex.Replace(text, @"\n{3,}", "\n\n");
        return text.Trim();
    }

    private static string? Str(JsonElement e, params string[] path)
    {
        foreach (var key in path)
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(key, out e)) return null;
        }
        return e.ValueKind == JsonValueKind.String ? e.GetString() : null;
    }

    private static decimal? Num(JsonElement e, string key) => e.TryGetProperty(key, out var v) && TryNum(v, out var n) ? n : null;

    private static bool TryNum(JsonElement v, out decimal n)
    {
        n = 0;
        return v.ValueKind switch
        {
            JsonValueKind.Number => v.TryGetDecimal(out n),
            JsonValueKind.String => decimal.TryParse(v.GetString(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out n),
            _ => false,
        };
    }

    private static string? Clean(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    [GeneratedRegex(@"<script[^>]*type\s*=\s*[""']application/ld\+json[""'][^>]*>(.*?)</script>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex JsonLdRegex();

    [GeneratedRegex(@"\s+in\s+([^,]+(?:,[^,]+){1,4})$")]
    private static partial Regex TrailingPlaceRegex();

    [GeneratedRegex(@"\b[A-Za-z]\d[A-Za-z]\s?\d[A-Za-z]\d\b|\b\d{5}(?:-\d{4})?\b")]
    private static partial Regex PostalCodeRegex();

    [GeneratedRegex(@"^\d{3,}\s*[-–:]?\s+(?=\p{L})")]
    private static partial Regex LeadingCodeRegex();

    [GeneratedRegex(@"^[\w-]+(\.[\w-]+)+/\S*$")]
    private static partial Regex DomainRegex();

    [GeneratedRegex(@"^[A-Z0-9_-]{4,}$")]
    private static partial Regex OfficeCodeRegex();

    [GeneratedRegex(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitleRegex();

    [GeneratedRegex(@"<meta\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex MetaRegex();

    [GeneratedRegex(@"^(.+?)\s+(?:at|-|–|—|@)\s+(.+)$")]
    private static partial Regex AtOrDashRegex();
}

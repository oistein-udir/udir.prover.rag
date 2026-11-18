using System.Net;
using System.Text.RegularExpressions;
using MimeKit;
using Udir.Chatbot.Core;
using UglyToad.PdfPig;

namespace Udir.Chatbot.Ingestion.Helpers;

public static partial class CrawlingHelper
{
    private static readonly HttpClient Client = new();

    public static async Task<IReadOnlyList<IngestDocument>> CrawlAsync(IEnumerable<string> seedUrls,
                                                                       string allowedHost,
                                                                       bool toplevelOnly = false,
                                                                       int maxPages = 250)
    {
        var queue = new Queue<Uri>(seedUrls.Select(url => new Uri(url)));
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var documents = new List<IngestDocument>();

        while ((queue.Count > 0) && (visited.Count < maxPages))
        {
            var uri = queue.Dequeue();

            if (
                !uri.Host.Equals(allowedHost, StringComparison.OrdinalIgnoreCase)
                && !uri.Host.EndsWith("." + allowedHost, StringComparison.OrdinalIgnoreCase)
            )
            {
                continue;
            }

            if (!visited.Add(uri.AbsoluteUri))
            {
                continue;
            }

            try
            {
                var html = await Client.GetStringAsync(uri);

                var title = MyRegex1().Match(html).Groups[1].Value;

                var text = WebUtility.HtmlDecode(MyRegex2().Replace(MyRegex3().Replace(html, " "), " "));

                documents.Add(new IngestDocument(text,
                                                 string.IsNullOrWhiteSpace(title) ? uri.Host : title.Trim(),
                                                 uri.AbsoluteUri,
                                                 Path: null,
                                                 "nb",
                                                 "web"));

                if (!toplevelOnly)
                {
                    foreach (Match link in MyRegex().Matches(html))
                    {
                        if (
                            !Uri.TryCreate(uri,
                                           WebUtility.HtmlDecode(link.Groups[1].Value),
                                           out var next)
                            || (
                                !next.Host.Equals(allowedHost, StringComparison.OrdinalIgnoreCase)
                                && !next.Host.EndsWith("." + allowedHost,
                                                       StringComparison.OrdinalIgnoreCase)
                            )
                        )
                        {
                            continue;
                        }

                        if (next.AbsolutePath.EndsWith(".css"))
                        {
                            continue;
                        }

                        queue.Enqueue(next);
                    }
                }
            }
            catch (HttpRequestException) { }
        }

        return documents;
    }

    public static async Task<IReadOnlyList<IngestDocument>> ReadFilesAsync(string path,
                                                                           IPiiScrubber scrubber)
    {
        var files = Directory.Exists(path)
            ? Directory.GetFiles(path, "*", SearchOption.AllDirectories)
            : [path];

        var documents = new List<IngestDocument>();

        foreach (var file in files)
        {
            var extension = Path.GetExtension(file).ToLowerInvariant();
            string text;
            string type;

            switch (extension)
            {
                case ".pdf":
                {
                    using var pdf = PdfDocument.Open(file);
                    text = string.Join("\n", pdf.GetPages().Select(page => page.Text));
                    type = "pdf";

                    break;
                }

                case ".eml":
                {
                    var message = await MimeMessage.LoadAsync(file);

                    text =
                        message.TextBody
                        ?? WebUtility.HtmlDecode(MyRegex5().Replace(message.HtmlBody ?? "", " "));

                    text = MyRegex4().Replace(text, "");
                    type = "email";

                    break;
                }

                case ".txt"
                    or ".md":
                    text = await File.ReadAllTextAsync(file);
                    type = extension[1..];

                    break;

                default:
                    continue;
            }

            documents.Add(new IngestDocument(scrubber.Scrub(text),
                                             Path.GetFileNameWithoutExtension(file),
                                             Url: null,
                                             Path.GetFullPath(file),
                                             Language: null,
                                             type));
        }

        return documents;
    }

    [GeneratedRegex("href=[\"']([^\"'#]+)[\"']", RegexOptions.IgnoreCase, "nb-NO")]
    private static partial Regex MyRegex();

    [GeneratedRegex(@"<title[^>]*>(.*?)</title>",
                    RegexOptions.IgnoreCase | RegexOptions.Singleline,
                    "nb-NO")]
    private static partial Regex MyRegex1();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex MyRegex2();

    [GeneratedRegex(@"<script\b[^>]*>.*?</script>|<style\b[^>]*>.*?</style>",
                    RegexOptions.IgnoreCase | RegexOptions.Singleline,
                    "nb-NO")]
    private static partial Regex MyRegex3();

    [GeneratedRegex(@"(?im)^--\s*$[\s\S]*$", RegexOptions.None, "nb-NO")]
    private static partial Regex MyRegex4();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex MyRegex5();
}

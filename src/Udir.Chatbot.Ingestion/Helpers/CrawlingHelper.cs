using System.Net;
using System.Text.RegularExpressions;
using MimeKit;
using Udir.Chatbot.Core;
using UglyToad.PdfPig;

namespace Udir.Chatbot.Ingestion.Helpers;

public static class CrawlingHelper
{
    public static async Task<IReadOnlyList<IngestDocument>> CrawlAsync(IEnumerable<string> seedUrls, string allowedHost)
    {
        using var client = new HttpClient();
        var queue = new Queue<Uri>(seedUrls.Select(url => new Uri(url)));
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var documents = new List<IngestDocument>();

        while ((queue.Count > 0) && (visited.Count < 250))
        {
            var uri = queue.Dequeue();

            if (!uri.Host.Equals(allowedHost, StringComparison.OrdinalIgnoreCase) &&
                !uri.Host.EndsWith("." + allowedHost, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!visited.Add(uri.AbsoluteUri))
            {
                continue;
            }

            try
            {
                var html = await client.GetStringAsync(uri);

                var title = Regex
                    .Match(html, @"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline).Groups[1]
                    .Value;

                var text = WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html, @"<script\b[^>]*>.*?</script>|<style\b[^>]*>.*?</style>", " ",
                                                                             RegexOptions.IgnoreCase | RegexOptions.Singleline), "<[^>]+>", " "));

                documents.Add(new IngestDocument(text, string.IsNullOrWhiteSpace(title) ? uri.Host : title.Trim(),
                                                 uri.AbsoluteUri, Path: null, "nb", "web"));

                foreach (Match link in Regex.Matches(html, "href=[\"']([^\"'#]+)[\"']", RegexOptions.IgnoreCase))
                {
                    if (Uri.TryCreate(uri, WebUtility.HtmlDecode(link.Groups[1].Value), out var next) &&
                        (next.Host.Equals(allowedHost, StringComparison.OrdinalIgnoreCase) ||
                         next.Host.EndsWith("." + allowedHost, StringComparison.OrdinalIgnoreCase)))
                    {
                        queue.Enqueue(next);
                    }
                }
            }
            catch (HttpRequestException) { }
        }

        return documents;
    }

    public static async Task<IReadOnlyList<IngestDocument>> ReadFilesAsync(string path, IPiiScrubber scrubber)
    {
        var files = Directory.Exists(path) ? Directory.GetFiles(path, "*", SearchOption.AllDirectories) : [path];
        var documents = new List<IngestDocument>();

        foreach (var file in files)
        {
            var extension = Path.GetExtension(file).ToLowerInvariant();
            string text;
            string type;

            if (extension == ".pdf")
            {
                using var pdf = PdfDocument.Open(file);
                text = string.Join("\n", pdf.GetPages().Select(page => page.Text));
                type = "pdf";
            }
            else if (extension == ".eml")
            {
                var message = await MimeMessage.LoadAsync(file);
                text = message.TextBody ?? WebUtility.HtmlDecode(Regex.Replace(message.HtmlBody ?? "", "<[^>]+>", " "));
                text = Regex.Replace(text, @"(?im)^--\s*$[\s\S]*$", "");
                type = "email";
            }
            else if (extension is ".txt" or ".md")
            {
                text = await File.ReadAllTextAsync(file);
                type = extension[1..];
            }
            else
            {
                continue;
            }

            documents.Add(new IngestDocument(scrubber.Scrub(text), Path.GetFileNameWithoutExtension(file), Url: null,
                                             Path.GetFullPath(file), Language: null, type));
        }

        return documents;
    }
}

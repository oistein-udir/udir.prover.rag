extern alias Ingestion;

using System.Net;
using System.Net.Sockets;
using System.Text;
using Ingestion::Udir.Chatbot.Ingestion.Helpers;
using Xunit;

namespace Udir.Chatbot.Tests;

public sealed class CrawlingHelperTests
{
    [Theory]
    [InlineData(true, 10)]
    [InlineData(false, 1)]
    public async Task CrawlAsync_TopLevelOnlyOrMaximumOne_DoesNotFetchLinkedPage(bool topLevelOnly, int maxPages)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = ServeAsync(listener, port);
        var seed = $"http://127.0.0.1:{port}/seed";

        try
        {
            var documents = await CrawlingHelper.CrawlAsync([seed], toplevelOnly: topLevelOnly, maxPages: maxPages);

            Assert.Equal(seed, Assert.Single(documents).Url);
        }
        finally
        {
            listener.Stop();
            await server;
        }
    }

    [Fact]
    public async Task CrawlAsync_FollowsCrossHostHttpLinks_AndSkipsNonHttpSchemes()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = ServeAsync(listener, port);

        var seed = $"http://127.0.0.1:{port}/seed";
        var crossHost = $"http://localhost:{port}/other";

        try
        {
            var documents = await CrawlingHelper.CrawlAsync([seed], toplevelOnly: false, maxPages: 10);

            var urls = documents.Select(d => d.Url).ToList();
            Assert.Contains(seed, urls);
            Assert.Contains(crossHost, urls);
            Assert.Equal(2, urls.Count);
        }
        finally
        {
            listener.Stop();
            await server;
        }
    }

    private static async Task ServeAsync(TcpListener listener, int port)
    {
        var seedHtml = "<html><head><title>Seed</title></head><body>" +
                       "<a href=\"mailto:someone@example.com\">mail</a>" +
                       "<a href=\"tel:+4712345678\">tel</a>" +
                       "<a href=\"javascript:void(0)\">js</a>" +
                       $"<a href=\"http://localhost:{port}/other\">other</a>" +
                       "</body></html>";
        var otherHtml = "<html><head><title>Other</title></head><body>Other page</body></html>";

        try
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync();
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);

                var requestLine = await reader.ReadLineAsync() ?? string.Empty;
                string line;
                do
                {
                    line = await reader.ReadLineAsync() ?? string.Empty;
                } while (line.Length > 0);

                var path = requestLine.Split(' ')[1];
                var (status, body) = path switch
                {
                    "/seed" => ("200 OK", seedHtml),
                    "/other" => ("200 OK", otherHtml),
                    _ => ("404 Not Found", string.Empty),
                };

                var response = $"HTTP/1.1 {status}\r\nContent-Type: text/html\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";
                var bytes = Encoding.UTF8.GetBytes(response);
                await stream.WriteAsync(bytes);
            }
        }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
    }
}

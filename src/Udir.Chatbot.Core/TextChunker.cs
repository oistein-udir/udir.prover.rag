using System.Text.RegularExpressions;

namespace Udir.Chatbot.Core;

public sealed class TextChunker : ITextChunker
{
    private readonly int _chunkSize;
    private readonly int _overlap;

    public TextChunker(int chunkSize = 3_200, int overlap = 400)
    {
        if ((chunkSize <= 0) || (overlap < 0) || (overlap >= chunkSize))
        {
            throw new ArgumentOutOfRangeException(nameof(chunkSize));
        }

        _chunkSize = chunkSize;
        _overlap = overlap;
    }

    public IReadOnlyList<string> Chunk(string text)
    {
        var normalized = Regex.Replace(text, @"\s+", " ").Trim();
        var chunks = new List<string>();

        for (var start = 0; start < normalized.Length;)
        {
            var end = Math.Min(start + _chunkSize, normalized.Length);

            if (end < normalized.Length)
            {
                var boundary = normalized.LastIndexOf(value: ' ', end - 1, end - start);

                if (boundary > start + _chunkSize / 2)
                {
                    end = boundary;
                }
            }

            var chunk = normalized[start..end].Trim();

            if (chunk.Length > 0)
            {
                chunks.Add(chunk);
            }

            if (end >= normalized.Length)
            {
                break;
            }

            start = Math.Max(start + 1, end - _overlap);
        }

        return chunks;
    }
}

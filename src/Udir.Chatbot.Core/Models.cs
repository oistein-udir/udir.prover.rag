namespace Udir.Chatbot.Core;

public sealed record SourceRef(string Id, string Title, string? Url, string? Path, string? Language, string Type);

public sealed record DocumentChunk(string Id, string Text, SourceRef Source, int Index);

public sealed record ChatRequest(string Message, string Language = "nb");

public sealed record ChatResponse(string Answer, IReadOnlyList<SourceRef> Sources);

public sealed record RetrievedChunk(DocumentChunk Chunk, float Score);

public sealed record IngestDocument(string Text, string Title, string? Url, string? Path, string? Language, string Type);

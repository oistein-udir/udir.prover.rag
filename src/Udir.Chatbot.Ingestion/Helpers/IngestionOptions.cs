namespace Udir.Chatbot.Ingestion.Helpers;

/// <summary>
///     Command-line keys and default values understood by the ingestion tool.
/// </summary>
internal static class IngestionOptions
{
    public static class Keys
    {
        public const string Ollama = "ollama";
        public const string ChatModel = "chat-model";
        public const string EmbeddingModel = "embedding-model";
        public const string Qdrant = "qdrant";
        public const string Collection = "collection";
        public const string Urls = "urls";
        public const string AllowedHost = "allowed-host";
        public const string Path = "path";
        public const string PullMissing = "pull-missing";
    }

    public static class Defaults
    {
        public const string Ollama = "http://localhost:11434";
        public const string ChatModel = "llama3.1:8b";
        public const string EmbeddingModel = "bge-m3";
        public const string Qdrant = "http://localhost:6333";
        public const string Collection = "udir-praver";
        public const string AllowedHost = "udir.no";
    }
}

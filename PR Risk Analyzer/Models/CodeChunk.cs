namespace PR_Risk_Analyzer.Models;

/// <summary>
/// Represents a chunk of code stored in Qdrant for RAG retrieval.
/// Not persisted in SQLite — lives in the vector store.
/// </summary>
public class CodeChunk
{
    public string FilePath { get; set; } = string.Empty;
    public int StartLine { get; set; }
    public int EndLine { get; set; }
    public string Language { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
}

namespace PR_Risk_Analyzer.Services;

public interface ILlmService
{
    /// <summary>
    /// Sends <paramref name="prompt"/> to the configured Ollama LLM and returns
    /// a cleaned, valid JSON string.  Retries once with a stricter prompt if
    /// the first response cannot be parsed as JSON.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the model produces invalid JSON even after the retry.
    /// </exception>
    Task<string> GenerateJsonAsync(string prompt, CancellationToken cancellationToken = default);
}

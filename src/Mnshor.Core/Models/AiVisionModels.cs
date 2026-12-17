namespace Mnshor.Models;

public enum AiVisionProvider
{
    OllamaLocal = 0,
    Gemini = 1,
    OpenAi = 2,
    Anthropic = 3,
    CustomOpenAiCompatible = 4
}

public sealed class AiVisionConfig
{
    public bool Enabled { get; set; }

    public AiVisionProvider Provider { get; set; } = AiVisionProvider.Gemini;

    public string ApiKey { get; set; } = string.Empty;

    public string EndpointUrl { get; set; } = "http://localhost:11434/v1";

    public string ModelName { get; set; } = "gemini-2.5-flash";

    /// <summary>
    /// When false (default), API key is kept in browser sessionStorage only and wiped when the tab closes.
    /// When true, saved in localStorage on this device only.
    /// </summary>
    public bool PersistInLocalStorage { get; set; }

    public bool IsLocalOnly =>
        Provider == AiVisionProvider.OllamaLocal ||
        (Provider == AiVisionProvider.CustomOpenAiCompatible &&
         (EndpointUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase) ||
          EndpointUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase)));

    public bool RequiresApiKey => Provider is AiVisionProvider.Gemini or AiVisionProvider.OpenAi or AiVisionProvider.Anthropic;

    public static IReadOnlyList<string> GetPresetModels(AiVisionProvider provider) => provider switch
    {
        AiVisionProvider.Gemini => new[]
        {
            "gemini-2.5-flash",
            "gemini-2.5-pro",
            "gemini-2.5-flash-lite",
            "gemini-2.0-flash"
        },
        AiVisionProvider.OpenAi => new[]
        {
            "gpt-4o-mini",
            "gpt-4o",
            "gpt-4.1-mini",
            "gpt-4.1"
        },
        AiVisionProvider.Anthropic => new[]
        {
            "claude-sonnet-4-5",
            "claude-opus-4-1",
            "claude-3-7-sonnet-latest",
            "claude-3-5-haiku-latest"
        },
        AiVisionProvider.OllamaLocal => new[]
        {
            "qwen2.5vl:latest",
            "qwen2.5vl:7b",
            "llama3.2-vision",
            "gemma3:12b",
            "minicpm-v"
        },
        _ => Array.Empty<string>()
    };

    public void ApplyProviderDefaults(AiVisionProvider newProvider)
    {
        Provider = newProvider;
        switch (newProvider)
        {
            case AiVisionProvider.OllamaLocal:
                EndpointUrl = "http://localhost:11434/v1";
                ModelName = "qwen2.5vl:latest";
                break;
            case AiVisionProvider.Gemini:
                EndpointUrl = "https://generativelanguage.googleapis.com/v1beta";
                ModelName = "gemini-2.5-flash";
                break;
            case AiVisionProvider.OpenAi:
                EndpointUrl = "https://api.openai.com/v1";
                ModelName = "gpt-4o-mini";
                break;
            case AiVisionProvider.Anthropic:
                EndpointUrl = "https://api.anthropic.com/v1";
                ModelName = "claude-sonnet-4-5";
                break;
            case AiVisionProvider.CustomOpenAiCompatible:
                if (string.IsNullOrWhiteSpace(EndpointUrl) || EndpointUrl.Contains("googleapis.com") || EndpointUrl.Contains("anthropic.com"))
                    EndpointUrl = "http://localhost:1234/v1";
                if (string.IsNullOrWhiteSpace(ModelName) || ModelName.StartsWith("gemini-") || ModelName.StartsWith("claude-"))
                    ModelName = "qwen2.5-vl-7b-instruct";
                break;
        }
    }
}

public sealed class AiConnectionTestResult
{
    public bool Success { get; init; }
    public string Message { get; init; } = string.Empty;
}

public sealed class AiStructuredPage
{
    public int PageNumber { get; set; }
    public double PageWidthPt { get; set; } = 595.28;
    public double PageHeightPt { get; set; } = 841.89;
    public string Direction { get; set; } = "rtl";
    public List<AiDocumentElement> Elements { get; set; } = new();
}

public sealed class AiDocumentElement
{
    /// <summary>
    /// One of: "banner", "heading", "paragraph", "list", "table"
    /// </summary>
    public string Type { get; set; } = "paragraph";
    public string Text { get; set; } = string.Empty;
    public int Level { get; set; } = 1;
    public bool Bold { get; set; }
    public string Align { get; set; } = "start";
    public string? FillHex { get; set; }
    public string? TextHex { get; set; }
    public bool Ordered { get; set; }
    public List<string> Items { get; set; } = new();
    public bool Bordered { get; set; } = true;
    public string? Direction { get; set; }
    public List<List<AiTableCell>> Rows { get; set; } = new();
}

public sealed class AiTableCell
{
    public string Text { get; set; } = string.Empty;
    public bool Bold { get; set; }
    public string? FillHex { get; set; }
    public string? TextHex { get; set; }
    public string Align { get; set; } = "start";
    public int ColSpan { get; set; } = 1;
    public int RowSpan { get; set; } = 1;
}

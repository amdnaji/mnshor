using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Mnshor.Models;

namespace Mnshor.Engines;

/// <summary>
/// Browser-direct Vision LLM client supporting 100% Local LLMs (Ollama / LM Studio)
/// and BYOK cloud providers (Google Gemini, OpenAI, Anthropic Claude, OpenAI-compatible).
/// Zero intermediate Mnshor servers — all requests go directly from the user's browser.
/// </summary>
public sealed class LocalAiVisionClient : IAiVisionClient
{
    private readonly HttpClient _http;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    public LocalAiVisionClient(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient();
    }

    public async Task<AiConnectionTestResult> TestConnectionAsync(
        AiVisionConfig config,
        CancellationToken cancellationToken = default)
    {
        if (config == null)
            return new AiConnectionTestResult { Success = false, Message = "Missing AI configuration." };

        if (config.RequiresApiKey && string.IsNullOrWhiteSpace(config.ApiKey))
            return new AiConnectionTestResult { Success = false, Message = "API key is required for the selected provider." };

        if (string.IsNullOrWhiteSpace(config.ModelName))
            return new AiConnectionTestResult { Success = false, Message = "Model name is required." };

        try
        {
            switch (config.Provider)
            {
                case AiVisionProvider.OllamaLocal:
                case AiVisionProvider.CustomOpenAiCompatible:
                {
                    string baseEp = NormalizeBaseUrl(config.EndpointUrl, "http://localhost:11434/v1");
                    using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseEp}/models");
                    if (!string.IsNullOrWhiteSpace(config.ApiKey))
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey.Trim());

                    using var resp = await _http.SendAsync(req, cancellationToken);
                    if (resp.IsSuccessStatusCode)
                    {
                        return new AiConnectionTestResult
                        {
                            Success = true,
                            Message = $"Connected successfully ({config.ModelName})."
                        };
                    }

                    string err = await SafeReadBodyAsync(resp, cancellationToken);
                    return new AiConnectionTestResult
                    {
                        Success = false,
                        Message = $"HTTP {(int)resp.StatusCode}: {Truncate(err, 180)}"
                    };
                }

                case AiVisionProvider.Gemini:
                {
                    string model = Uri.EscapeDataString(config.ModelName.Trim());
                    string key = Uri.EscapeDataString(config.ApiKey.Trim());
                    string url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}?key={key}";
                    using var resp = await _http.GetAsync(url, cancellationToken);
                    if (resp.IsSuccessStatusCode)
                    {
                        return new AiConnectionTestResult
                        {
                            Success = true,
                            Message = $"Gemini API ready ({config.ModelName})."
                        };
                    }

                    string err = await SafeReadBodyAsync(resp, cancellationToken);
                    return new AiConnectionTestResult
                    {
                        Success = false,
                        Message = $"Gemini HTTP {(int)resp.StatusCode}: {Truncate(err, 180)}"
                    };
                }

                case AiVisionProvider.OpenAi:
                {
                    string baseEp = NormalizeBaseUrl(config.EndpointUrl, "https://api.openai.com/v1");
                    using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseEp}/models/{Uri.EscapeDataString(config.ModelName.Trim())}");
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey.Trim());
                    using var resp = await _http.SendAsync(req, cancellationToken);
                    if (resp.IsSuccessStatusCode)
                    {
                        return new AiConnectionTestResult
                        {
                            Success = true,
                            Message = $"OpenAI API ready ({config.ModelName})."
                        };
                    }

                    string err = await SafeReadBodyAsync(resp, cancellationToken);
                    return new AiConnectionTestResult
                    {
                        Success = false,
                        Message = $"OpenAI HTTP {(int)resp.StatusCode}: {Truncate(err, 180)}"
                    };
                }

                case AiVisionProvider.Anthropic:
                {
                    var payload = new
                    {
                        model = config.ModelName.Trim(),
                        max_tokens = 8,
                        messages = new[] { new { role = "user", content = "Reply OK" } }
                    };
                    using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
                    req.Headers.Add("x-api-key", config.ApiKey.Trim());
                    req.Headers.Add("anthropic-version", "2023-06-01");
                    req.Headers.Add("anthropic-dangerous-direct-browser-access", "true");
                    req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                    using var resp = await _http.SendAsync(req, cancellationToken);
                    if (resp.IsSuccessStatusCode)
                    {
                        return new AiConnectionTestResult
                        {
                            Success = true,
                            Message = $"Claude API ready ({config.ModelName})."
                        };
                    }

                    string err = await SafeReadBodyAsync(resp, cancellationToken);
                    return new AiConnectionTestResult
                    {
                        Success = false,
                        Message = $"Claude HTTP {(int)resp.StatusCode}: {Truncate(err, 180)}"
                    };
                }

                default:
                    return new AiConnectionTestResult { Success = false, Message = "Unsupported AI provider." };
            }
        }
        catch (Exception ex)
        {
            string hint = config.Provider == AiVisionProvider.OllamaLocal
                ? " (Ensure Ollama is running with OLLAMA_ORIGINS=*)"
                : string.Empty;
            return new AiConnectionTestResult
            {
                Success = false,
                Message = $"{ex.Message}{hint}"
            };
        }
    }

    public async Task<AiStructuredPage> ExtractStructuredPageAsync(
        byte[] pageImageBytes,
        string mimeType,
        int pageNumber,
        double pageWidthPt,
        double pageHeightPt,
        AiVisionConfig config,
        PdfToWordDirectionMode directionMode = PdfToWordDirectionMode.Auto,
        CancellationToken cancellationToken = default)
    {
        if (pageImageBytes == null || pageImageBytes.Length == 0)
            throw new ArgumentException("Page image bytes cannot be empty.", nameof(pageImageBytes));

        if (config.RequiresApiKey && string.IsNullOrWhiteSpace(config.ApiKey))
            throw new InvalidOperationException("Please enter your API key before running Advanced AI Vision mode.");

        string base64 = Convert.ToBase64String(pageImageBytes);
        string safeMime = string.IsNullOrWhiteSpace(mimeType) ? "image/jpeg" : mimeType;
        string prompt = BuildExtractionPrompt(directionMode);

        string rawText = config.Provider switch
        {
            AiVisionProvider.Gemini => await CallGeminiVisionAsync(base64, safeMime, prompt, config, cancellationToken),
            AiVisionProvider.Anthropic => await CallAnthropicVisionAsync(base64, safeMime, prompt, config, cancellationToken),
            _ => await CallOpenAiCompatibleVisionAsync(base64, safeMime, prompt, config, cancellationToken)
        };

        return ParseStructuredPageJson(rawText, pageNumber, pageWidthPt, pageHeightPt);
    }

    private static string BuildExtractionPrompt(PdfToWordDirectionMode directionMode)
    {
        string dirHint = directionMode switch
        {
            PdfToWordDirectionMode.Rtl => "The document primary direction is RTL (Arabic).",
            PdfToWordDirectionMode.Ltr => "The document primary direction is LTR.",
            _ => "Detect primary direction automatically (\"rtl\" for Arabic/Hebrew, \"ltr\" otherwise)."
        };

        return $$"""
You are an expert document layout & verbatim transcription engine converting a PDF page image into structured JSON for Microsoft Word (.docx) reconstruction.

CRITICAL RULES:
1. Transcribe ALL visible text 100% VERBATIM in its original language (Arabic, English, numbers, dates, codes, punctuation). NEVER summarize, translate, omit, or paraphrase any word.
2. Preserve exact reading order from top to bottom. For Arabic RTL tables, order cells in each row from RIGHTMOST column (index 0) to LEFTMOST column.
3. Preserve visual hierarchy:
   - Colored/shaded section title bars -> type "banner" with fillHex (6-char uppercase RGB like "7F7F7F" or "1E3A8A") and textHex (like "FFFFFF").
   - Titles/section headings -> type "heading" with level 1, 2, or 3.
   - Regular text -> type "paragraph".
   - Bulleted/numbered lists -> type "list" with ordered (true/false) and items array.
   - ANY grid, form fields, key-value shaded rows, or bordered tables -> type "table" with rows of cell objects {text, bold, fillHex, textHex, align, colSpan, rowSpan}.
4. {{dirHint}}
5. Return ONLY valid raw JSON matching this exact schema (no markdown fences, no commentary):
{
  "direction": "rtl",
  "elements": [
    { "type": "banner", "text": "الموضوع", "fillHex": "7F7F7F", "textHex": "FFFFFF", "align": "start" },
    { "type": "heading", "level": 1, "text": "Title", "align": "center" },
    { "type": "paragraph", "text": "Body text...", "bold": false, "align": "start", "fillHex": null, "textHex": null },
    { "type": "list", "ordered": false, "items": ["item 1", "item 2"] },
    { "type": "table", "direction": "rtl", "bordered": true, "rows": [
      [
        { "text": "Header 1", "bold": true, "fillHex": "D9D9D9", "textHex": "000000", "align": "center", "colSpan": 1, "rowSpan": 1 },
        { "text": "Value 1", "bold": false, "fillHex": null, "textHex": null, "align": "start", "colSpan": 1, "rowSpan": 1 }
      ]
    ]}
  ]
}
""";
    }

    private async Task<string> CallGeminiVisionAsync(
        string base64Image,
        string mimeType,
        string prompt,
        AiVisionConfig config,
        CancellationToken ct)
    {
        string model = Uri.EscapeDataString(config.ModelName.Trim());
        string key = Uri.EscapeDataString(config.ApiKey.Trim());
        string url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent?key={key}";

        var body = new
        {
            contents = new[]
            {
                new
                {
                    parts = new object[]
                    {
                        new { text = prompt },
                        new { inline_data = new { mime_type = mimeType, data = base64Image } }
                    }
                }
            },
            generationConfig = new
            {
                temperature = 0.0,
                responseMimeType = "application/json"
            }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var resp = await _http.SendAsync(req, ct);
        string raw = await resp.Content.ReadAsStringAsync(ct);

        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Gemini API error ({(int)resp.StatusCode}): {Truncate(raw, 240)}");

        using var doc = JsonDocument.Parse(raw);
        if (doc.RootElement.TryGetProperty("candidates", out var candidates) &&
            candidates.GetArrayLength() > 0 &&
            candidates[0].TryGetProperty("content", out var content) &&
            content.TryGetProperty("parts", out var parts) &&
            parts.GetArrayLength() > 0 &&
            parts[0].TryGetProperty("text", out var textEl))
        {
            return textEl.GetString() ?? string.Empty;
        }

        throw new InvalidOperationException("Gemini returned an empty response.");
    }

    private async Task<string> CallAnthropicVisionAsync(
        string base64Image,
        string mimeType,
        string prompt,
        AiVisionConfig config,
        CancellationToken ct)
    {
        var body = new
        {
            model = config.ModelName.Trim(),
            max_tokens = 8192,
            temperature = 0.0,
            messages = new[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new
                        {
                            type = "image",
                            source = new
                            {
                                type = "base64",
                                media_type = mimeType,
                                data = base64Image
                            }
                        },
                        new { type = "text", text = prompt }
                    }
                }
            }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
        req.Headers.Add("x-api-key", config.ApiKey.Trim());
        req.Headers.Add("anthropic-version", "2023-06-01");
        req.Headers.Add("anthropic-dangerous-direct-browser-access", "true");
        req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

        using var resp = await _http.SendAsync(req, ct);
        string raw = await resp.Content.ReadAsStringAsync(ct);

        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Claude API error ({(int)resp.StatusCode}): {Truncate(raw, 240)}");

        using var doc = JsonDocument.Parse(raw);
        if (doc.RootElement.TryGetProperty("content", out var contentArr) && contentArr.GetArrayLength() > 0)
        {
            foreach (var block in contentArr.EnumerateArray())
            {
                if (block.TryGetProperty("text", out var txt))
                    return txt.GetString() ?? string.Empty;
            }
        }

        throw new InvalidOperationException("Claude returned an empty response.");
    }

    private async Task<string> CallOpenAiCompatibleVisionAsync(
        string base64Image,
        string mimeType,
        string prompt,
        AiVisionConfig config,
        CancellationToken ct)
    {
        string defaultBase = config.Provider == AiVisionProvider.OpenAi
            ? "https://api.openai.com/v1"
            : "http://localhost:11434/v1";
        string baseEp = NormalizeBaseUrl(config.EndpointUrl, defaultBase);
        string url = baseEp.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? baseEp
            : $"{baseEp}/chat/completions";

        string dataUrl = $"data:{mimeType};base64,{base64Image}";

        var payload = new Dictionary<string, object>
        {
            ["model"] = config.ModelName.Trim(),
            ["temperature"] = 0.0,
            ["messages"] = new object[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "text", text = prompt },
                        new { type = "image_url", image_url = new { url = dataUrl } }
                    }
                }
            }
        };

        if (config.Provider == AiVisionProvider.OpenAi)
        {
            payload["response_format"] = new { type = "json_object" };
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        if (!string.IsNullOrWhiteSpace(config.ApiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey.Trim());
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var resp = await _http.SendAsync(req, ct);
        string raw = await resp.Content.ReadAsStringAsync(ct);

        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Vision API error ({(int)resp.StatusCode}): {Truncate(raw, 240)}");

        using var doc = JsonDocument.Parse(raw);
        if (doc.RootElement.TryGetProperty("choices", out var choices) &&
            choices.GetArrayLength() > 0 &&
            choices[0].TryGetProperty("message", out var msg) &&
            msg.TryGetProperty("content", out var contentEl))
        {
            return contentEl.GetString() ?? string.Empty;
        }

        throw new InvalidOperationException("Vision model returned an empty response.");
    }

    /// <summary>
    /// Extracts and normalizes an AiStructuredPage from raw LLM output (resilient to markdown code fences
    /// and leading/trailing explanatory prose).
    /// </summary>
    public static AiStructuredPage ParseStructuredPageJson(
        string rawResponse,
        int pageNumber,
        double pageWidthPt,
        double pageHeightPt)
    {
        if (string.IsNullOrWhiteSpace(rawResponse))
            throw new InvalidOperationException("Empty AI response.");

        string json = ExtractJsonObject(rawResponse);
        var parsed = JsonSerializer.Deserialize<AiStructuredPage>(json, JsonOptions)
            ?? throw new InvalidOperationException("Failed to deserialize AI structured document JSON.");

        parsed.PageNumber = pageNumber;
        parsed.PageWidthPt = pageWidthPt > 36 ? pageWidthPt : 595.28;
        parsed.PageHeightPt = pageHeightPt > 36 ? pageHeightPt : 841.89;
        parsed.Direction = string.Equals(parsed.Direction, "ltr", StringComparison.OrdinalIgnoreCase) ? "ltr" : "rtl";
        parsed.Elements ??= new List<AiDocumentElement>();

        foreach (var el in parsed.Elements)
        {
            el.Type = (el.Type ?? "paragraph").Trim().ToLowerInvariant();
            el.Text = ArabicPdfTextNormalizer.StripInvalidXmlChars(el.Text ?? string.Empty);
            el.FillHex = NormalizeHexOrNull(el.FillHex);
            el.TextHex = NormalizeHexOrNull(el.TextHex);
            el.Align = (el.Align ?? "start").Trim().ToLowerInvariant();
            el.Items ??= new List<string>();
            for (int i = 0; i < el.Items.Count; i++)
                el.Items[i] = ArabicPdfTextNormalizer.StripInvalidXmlChars(el.Items[i] ?? string.Empty);

            el.Rows ??= new List<List<AiTableCell>>();
            foreach (var row in el.Rows)
            {
                if (row == null) continue;
                foreach (var cell in row)
                {
                    if (cell == null) continue;
                    cell.Text = ArabicPdfTextNormalizer.StripInvalidXmlChars(cell.Text ?? string.Empty);
                    cell.FillHex = NormalizeHexOrNull(cell.FillHex);
                    cell.TextHex = NormalizeHexOrNull(cell.TextHex);
                    cell.Align = (cell.Align ?? "start").Trim().ToLowerInvariant();
                    cell.ColSpan = Math.Clamp(cell.ColSpan <= 0 ? 1 : cell.ColSpan, 1, 20);
                    cell.RowSpan = Math.Clamp(cell.RowSpan <= 0 ? 1 : cell.RowSpan, 1, 50);
                }
            }
        }

        return parsed;
    }

    private static string ExtractJsonObject(string text)
    {
        string trimmed = text.Trim();

        // Strip markdown ```json ... ``` fences if present
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            int firstNewline = trimmed.IndexOf('\n');
            if (firstNewline > 0)
                trimmed = trimmed[(firstNewline + 1)..];
            int lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (lastFence >= 0)
                trimmed = trimmed[..lastFence];
            trimmed = trimmed.Trim();
        }

        int start = trimmed.IndexOf('{');
        int end = trimmed.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            return trimmed[start..(end + 1)];
        }

        throw new InvalidOperationException("AI response did not contain a valid JSON object.");
    }

    private static string? NormalizeHexOrNull(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string clean = raw.Trim().TrimStart('#').ToUpperInvariant();
        if (clean.Length == 3)
            clean = $"{clean[0]}{clean[0]}{clean[1]}{clean[1]}{clean[2]}{clean[2]}";
        if (clean.Length != 6) return null;
        foreach (char c in clean)
        {
            if (!Uri.IsHexDigit(c)) return null;
        }
        return clean;
    }

    private static string NormalizeBaseUrl(string? url, string fallback)
    {
        string u = string.IsNullOrWhiteSpace(url) ? fallback : url.Trim();
        return u.TrimEnd('/');
    }

    private static async Task<string> SafeReadBodyAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        try { return await resp.Content.ReadAsStringAsync(ct); }
        catch { return resp.ReasonPhrase ?? string.Empty; }
    }

    private static string Truncate(string s, int max)
    {
        if (string.IsNullOrEmpty(s) || s.Length <= max) return s;
        return s[..max] + "...";
    }
}

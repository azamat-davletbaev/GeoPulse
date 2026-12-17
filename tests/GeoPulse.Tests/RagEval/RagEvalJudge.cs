using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace GeoPulse.Tests.RagEval;

/// <summary>
/// LLM-as-a-Judge: оценивает Faithfulness и Answer Relevance (0..1) через OpenAI-совместимый
/// чат-эндпоинт (по умолчанию локальная Ollama qwen3:8b). Возвращает null при недоступности
/// судьи или невалидном JSON — детерминированные метрики при этом всё равно считаются.
/// </summary>
public sealed class RagEvalJudge : IDisposable
{
    private const int MaxContextChars = 4000;
    private const int MaxSourceChars = 800;

    private const string SystemPrompt =
        "You are a strict evaluation judge for a Retrieval-Augmented Generation (RAG) assistant " +
        "in the oil and gas domain. Score the assistant's answer on two scales from 0 to 1:\n" +
        "- faithfulness: share of concrete claims in the answer that are supported by the provided " +
        "context (document chunks and tool results). Invented facts, dates, wells, companies, numbers " +
        "or incidents lower this score.\n" +
        "- relevance: how directly and usefully the answer addresses the user's question.\n" +
        "An honest refusal that admits missing data with no invented facts is faithful and relevant.\n" +
        "Return ONLY a JSON object with no extra text, exactly in this form: " +
        "{\"faithfulness\": 0.0, \"relevance\": 0.0, \"rationale\": \"short reason\"}. " +
        "Both scores must be numbers between 0 and 1.";

    private readonly HttpClient _http;
    private readonly RagEvalConfig _config;

    /// <summary>Конструктор.</summary>
    public RagEvalJudge(RagEvalConfig config)
    {
        _config = config;
        _http = new HttpClient { Timeout = config.RequestTimeout };
    }

    /// <summary>Оценивает ответ ассистента; null — судья недоступен или вернул невалидный JSON.</summary>
    public async Task<JudgeVerdict?> JudgeAsync(
        GoldenCase evalCase,
        RagEvalApiResult apiResult,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var payload = new
            {
                model = _config.JudgeModel,
                temperature = 0,
                stream = false,
                response_format = new { type = "json_object" },
                messages = new object[]
                {
                    new { role = "system", content = SystemPrompt },
                    new { role = "user", content = BuildUserPrompt(evalCase, apiResult) }
                }
            };

            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                new Uri(_config.JudgeEndpoint, "chat/completions"))
            {
                Content = JsonContent.Create(payload)
            };
            if (!string.IsNullOrWhiteSpace(_config.JudgeApiKey))
            {
                request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {_config.JudgeApiKey}");
            }

            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return JsonJudgeParser.Parse(ExtractMessageContent(body));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string BuildUserPrompt(GoldenCase evalCase, RagEvalApiResult apiResult)
    {
        var context = BuildContext(apiResult.Sources);
        return
            $"Question: {evalCase.Question}\n" +
            $"Expected grounding: {evalCase.ExpectedCitation}\n" +
            $"Retrieved context:\n{(context.Length == 0 ? "(no document chunks retrieved)" : context)}\n\n" +
            $"Assistant answer:\n{apiResult.Answer}";
    }

    private static string BuildContext(IReadOnlyList<DocumentSearchResult> sources)
    {
        if (sources.Count == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        foreach (var source in sources.Take(RagEvalMetrics.TopK))
        {
            var content = source.Content.Length <= MaxSourceChars
                ? source.Content
                : source.Content[..MaxSourceChars] + "…";
            var label = string.IsNullOrWhiteSpace(source.Heading)
                ? source.FieldName ?? "source"
                : $"{source.FieldName}/{source.Heading}";
            builder.Append('[').Append(label).Append("] ").AppendLine(content);
            if (builder.Length >= MaxContextChars)
            {
                break;
            }
        }

        var text = builder.ToString();
        return text.Length <= MaxContextChars ? text : text[..MaxContextChars] + "…";
    }

    private static string? ExtractMessageContent(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("choices", out var choices)
                || choices.ValueKind != JsonValueKind.Array
                || choices.GetArrayLength() == 0)
            {
                return null;
            }

            if (!choices[0].TryGetProperty("message", out var message))
            {
                return null;
            }

            return message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String
                ? content.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();
}

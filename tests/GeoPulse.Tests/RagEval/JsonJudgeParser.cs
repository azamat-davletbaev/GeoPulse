using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GeoPulse.Tests.RagEval;

/// <summary>
/// Разбор структурированного JSON-вердикта LLM-судьи: снимает блок размышлений &lt;think&gt;,
/// вырезает JSON из code-fence и лишней прозы, зажимает оценки в диапазон 0..1.
/// </summary>
public static class JsonJudgeParser
{
    private static readonly Regex ThinkBlock = new(
        @"<think>.*?</think>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex CodeFence = new(
        @"```(?:json)?\s*(?<body>.*?)```",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Удаляет блок размышлений &lt;think&gt;…&lt;/think&gt; и обрезает пробелы по краям.</summary>
    public static string StripThink(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var text = ThinkBlock.Replace(raw, string.Empty);

        // Незакрытый/оборванный <think> без закрывающего тега — отбрасываем всё до конца.
        var open = text.IndexOf("<think>", StringComparison.OrdinalIgnoreCase);
        if (open >= 0)
        {
            text = text[..open];
        }

        var close = text.IndexOf("</think>", StringComparison.OrdinalIgnoreCase);
        if (close >= 0)
        {
            text = text[(close + "</think>".Length)..];
        }

        return text.Trim();
    }

    /// <summary>Парсит вердикт судьи; null — если валидный JSON с обеими оценками не найден.</summary>
    public static JudgeVerdict? Parse(string? raw)
    {
        var text = StripThink(raw);
        if (text.Length == 0)
        {
            return null;
        }

        var json = ExtractJsonObject(text);
        if (json is null)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!TryReadScore(root, "faithfulness", out var faithfulness))
            {
                return null;
            }

            var hasRelevance = TryReadScore(root, "relevance", out var relevance)
                || TryReadScore(root, "answer_relevance", out relevance)
                || TryReadScore(root, "answerRelevance", out relevance);
            if (!hasRelevance)
            {
                return null;
            }

            var rationale = TryReadString(root, "rationale")
                ?? TryReadString(root, "reason")
                ?? TryReadString(root, "explanation");

            return new JudgeVerdict(Clamp01(faithfulness), Clamp01(relevance), rationale);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ExtractJsonObject(string text)
    {
        var fenced = CodeFence.Match(text);
        if (fenced.Success)
        {
            text = fenced.Groups["body"].Value.Trim();
        }

        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return null;
        }

        return text[start..(end + 1)];
    }

    private static bool TryReadScore(JsonElement root, string name, out double score)
    {
        score = 0;
        if (!TryGetProperty(root, name, out var value))
        {
            return false;
        }

        switch (value.ValueKind)
        {
            case JsonValueKind.Number when value.TryGetDouble(out var number):
                score = number;
                return true;
            case JsonValueKind.String when double.TryParse(
                value.GetString(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var parsed):
                score = parsed;
                return true;
            default:
                return false;
        }
    }

    private static string? TryReadString(JsonElement root, string name) =>
        TryGetProperty(root, name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool TryGetProperty(JsonElement root, string name, out JsonElement value)
    {
        if (root.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static double Clamp01(double value)
    {
        if (double.IsNaN(value))
        {
            return 0;
        }

        return Math.Clamp(value, 0, 1);
    }
}

using System.Text.Json;
using System.Text.Json.Serialization;

namespace GeoPulse.Tests.RagEval;

/// <summary>Загрузка и валидация golden_dataset.json для бенчмарка RagEval.</summary>
public static class RagEvalDataset
{
    public const int ExpectedCaseCount = 25;
    public const int ExpectedCategoryCount = 5;
    public const int ExpectedCasesPerCategory = 5;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>Путь к скопированному в выходной каталог датасету.</summary>
    public static string DatasetPath => Path.Combine(AppContext.BaseDirectory, "RagEval", "golden_dataset.json");

    /// <summary>Загружает датасет из выходного каталога тестов.</summary>
    public static GoldenDataset Load() => LoadFrom(DatasetPath);

    /// <summary>Загружает датасет из указанного файла.</summary>
    public static GoldenDataset LoadFrom(string path)
    {
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<GoldenDataset>(json, JsonOptions)
            ?? throw new InvalidOperationException($"Не удалось прочитать датасет RagEval: {path}");
    }

    /// <summary>
    /// Проверяет структуру датасета: 25 кейсов, по 5 на категорию, уникальные id, непустые
    /// вопросы, корректные ожидаемые ссылки. Бросает исключение со списком всех нарушений.
    /// </summary>
    public static void Validate(GoldenDataset dataset)
    {
        var errors = new List<string>();

        if (dataset.Cases.Count != ExpectedCaseCount)
        {
            errors.Add($"Ожидается {ExpectedCaseCount} кейсов, найдено {dataset.Cases.Count}.");
        }

        var categories = Enum.GetValues<RagEvalCategory>();
        if (categories.Length != ExpectedCategoryCount)
        {
            errors.Add($"Ожидается {ExpectedCategoryCount} категорий, объявлено {categories.Length}.");
        }

        foreach (var category in categories)
        {
            var count = dataset.Cases.Count(evalCase => evalCase.Category == category);
            if (count != ExpectedCasesPerCategory)
            {
                errors.Add($"Категория {category}: ожидается {ExpectedCasesPerCategory} кейсов, найдено {count}.");
            }
        }

        var duplicateIds = dataset.Cases
            .GroupBy(evalCase => evalCase.Id, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToList();
        if (duplicateIds.Count > 0)
        {
            errors.Add($"Повторяющиеся id: {string.Join(", ", duplicateIds)}.");
        }

        foreach (var evalCase in dataset.Cases)
        {
            if (string.IsNullOrWhiteSpace(evalCase.Id))
            {
                errors.Add("Найден кейс с пустым id.");
            }

            if (string.IsNullOrWhiteSpace(evalCase.Question))
            {
                errors.Add($"Кейс {evalCase.Id}: пустой вопрос.");
            }

            if (evalCase.ExpectedCitation == ExpectedCitation.FieldHeading && evalCase.ExpectedSources.Count == 0)
            {
                errors.Add($"Кейс {evalCase.Id}: для FieldHeading нужен хотя бы один expectedSources.");
            }

            if (evalCase.ExpectedCitation == ExpectedCitation.Refusal && string.IsNullOrWhiteSpace(evalCase.RefusalPhrase))
            {
                errors.Add($"Кейс {evalCase.Id}: для Refusal нужен refusalPhrase.");
            }
        }

        if (errors.Count > 0)
        {
            throw new InvalidOperationException("Некорректный golden_dataset.json:\n- " + string.Join("\n- ", errors));
        }
    }
}

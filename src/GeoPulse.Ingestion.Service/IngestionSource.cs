using Microsoft.Extensions.Configuration;

namespace GeoPulse.Ingestion.Service
{
    /// <summary>Контур импорта, выбираемый флагом <c>--source</c>.</summary>
    public enum IngestionSource
    {
        /// <summary>Датасет Volve (Excel + траектории) → Kafka production-daily. Значение по умолчанию.</summary>
        Volve,

        /// <summary>Открытые CSV SODIR → Kafka sodir-ingest.</summary>
        Sodir,

        /// <summary>Текстовые отчёты Volve (PDF/TXT) → Kafka sodir-ingest (RAG-чанки report.document).</summary>
        Reports,

        /// <summary>Сначала Volve, затем SODIR.</summary>
        All
    }

    /// <summary>
    /// Разбор источника импорта: CLI-флаг <c>--source &lt;volve|sodir|all&gt;</c> или
    /// env-переменная <c>INGESTION_SOURCE</c>. Без флага запускается Volve — так
    /// существующие команды и CI остаются совместимыми.
    /// </summary>
    public static class IngestionSourceSelector
    {
        /// <summary>Имя CLI-флага.</summary>
        public const string FlagName = "--source";

        /// <summary>Имя env-переменной (через IConfiguration: <c>INGESTION_SOURCE</c>).</summary>
        public const string EnvironmentVariable = "INGESTION_SOURCE";

        /// <summary>
        /// Определяет источник: аргументы командной строки имеют приоритет над
        /// переменной окружения; если не задано ни то, ни другое — <see cref="IngestionSource.Volve"/>.
        /// </summary>
        /// <exception cref="ArgumentException">Неизвестное или пустое значение источника.</exception>
        public static IngestionSource Resolve(IReadOnlyList<string> args, IConfiguration configuration)
        {
            var raw = FindInArgs(args) ?? configuration[EnvironmentVariable];
            return Parse(raw);
        }

        /// <summary>Нормализует значение источника (null/пусто → Volve).</summary>
        public static IngestionSource Parse(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return IngestionSource.Volve;
            }

            return value.Trim().ToLowerInvariant() switch
            {
                "volve" => IngestionSource.Volve,
                "sodir" => IngestionSource.Sodir,
                "reports" => IngestionSource.Reports,
                "all" => IngestionSource.All,
                _ => throw new ArgumentException(
                    $"Неизвестный источник импорта '{value}'. Допустимые значения: volve, sodir, reports, all.",
                    nameof(value))
            };
        }

        /// <summary>Ищет <c>--source value</c> или <c>--source=value</c> среди аргументов.</summary>
        private static string? FindInArgs(IReadOnlyList<string> args)
        {
            for (var i = 0; i < args.Count; i++)
            {
                var arg = args[i];

                if (arg.Equals(FlagName, StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    {
                        throw new ArgumentException($"Флаг {FlagName} требует значение: volve, sodir, reports или all.");
                    }

                    return args[i + 1];
                }

                var prefix = FlagName + "=";
                if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return arg[prefix.Length..];
                }
            }

            return null;
        }
    }
}

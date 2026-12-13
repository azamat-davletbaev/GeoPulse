using System.Globalization;
using System.Text;

namespace GeoPulse.Ingestion.Service.Sodir
{
    /// <summary>
    /// Минимальный потоковый CSV-парсер (RFC 4180): поддерживает кавычки, экранированные
    /// кавычки ("") и переводы строк внутри значения. Нужен, потому что field_description.csv
    /// содержит многострочные тексты в кавычках (например, описание BALDER).
    /// </summary>
    public static class CsvReader
    {
        /// <summary>Читает строки CSV; каждая строка — массив полей.</summary>
        public static IEnumerable<string[]> ReadRows(TextReader reader)
        {
            var fields = new List<string>();
            var field = new StringBuilder();
            var inQuotes = false;

            int read;
            while ((read = reader.Read()) != -1)
            {
                var ch = (char)read;

                if (inQuotes)
                {
                    if (ch == '"')
                    {
                        if (reader.Peek() == '"')
                        {
                            reader.Read();
                            field.Append('"');
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        field.Append(ch);
                    }

                    continue;
                }

                switch (ch)
                {
                    case '"':
                        inQuotes = true;
                        break;

                    case ',':
                        fields.Add(field.ToString());
                        field.Clear();
                        break;

                    case '\r':
                        if (reader.Peek() == '\n')
                        {
                            reader.Read();
                        }

                        fields.Add(field.ToString());
                        field.Clear();
                        yield return fields.ToArray();
                        fields.Clear();
                        break;

                    case '\n':
                        fields.Add(field.ToString());
                        field.Clear();
                        yield return fields.ToArray();
                        fields.Clear();
                        break;

                    default:
                        field.Append(ch);
                        break;
                }
            }

            if (field.Length > 0 || fields.Count > 0)
            {
                fields.Add(field.ToString());
                yield return fields.ToArray();
            }
        }
    }

    /// <summary>Загруженная CSV-таблица с доступом по имени колонки.</summary>
    public sealed class CsvTable
    {
        private readonly Dictionary<string, int> _index;

        private CsvTable(string[] header, IReadOnlyList<string[]> rows)
        {
            Header = header;
            Rows = rows;
            _index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < header.Length; i++)
            {
                _index[header[i]] = i;
            }
        }

        /// <summary>Заголовки колонок.</summary>
        public string[] Header { get; }

        /// <summary>Строки данных (без заголовка).</summary>
        public IReadOnlyList<string[]> Rows { get; }

        /// <summary>Загружает файл целиком (файлы небольшие — до нескольких МБ).</summary>
        public static CsvTable Load(string path)
        {
            // detectEncodingFromByteOrderMarks: true — StreamReader снимает BOM (файлы SODIR c BOM).
            using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var all = CsvReader.ReadRows(reader).ToList();
            if (all.Count == 0)
            {
                return new CsvTable(Array.Empty<string>(), Array.Empty<string[]>());
            }

            var header = all[0].Select(h => h.Trim().TrimStart('\uFEFF')).ToArray();
            var rows = all.Skip(1).Where(r => r.Length > 1 || (r.Length == 1 && !string.IsNullOrWhiteSpace(r[0]))).ToList();
            return new CsvTable(header, rows);
        }

        /// <summary>Значение колонки по имени (обрезанное), либо null.</summary>
        public string? Get(string[] row, string column)
        {
            if (!_index.TryGetValue(column, out var index) || index >= row.Length)
            {
                return null;
            }

            var value = row[index].Trim();
            return value.Length == 0 ? null : value;
        }
    }

    /// <summary>Разбор значений CSV SODIR в типы (пустые значения → null).</summary>
    public static class CsvValue
    {
        /// <summary>double? (десятичный разделитель — точка).</summary>
        public static double? ToDouble(string? value) =>
            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) ? result : null;

        /// <summary>int?.</summary>
        public static int? ToInt(string? value)
        {
            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result))
            {
                return (int)Math.Round(result, MidpointRounding.AwayFromZero);
            }

            return null;
        }

        /// <summary>DateOnly? в формате DD.MM.YYYY.</summary>
        public static DateOnly? ToDate(string? value) =>
            DateOnly.TryParseExact(value, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? date
                : null;

        /// <summary>Строка как есть (null/пробелы → null).</summary>
        public static string? ToText(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}

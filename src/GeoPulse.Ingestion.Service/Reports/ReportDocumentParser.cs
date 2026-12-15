using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;

namespace GeoPulse.Ingestion.Service.Reports
{
    /// <summary>
    /// Извлечение текста из повествовательных отчётов Volve: PDF (PdfPig) и плоский текст.
    /// Текстовые survey-файлы приходят в Windows-1252 (символ ° ломает UTF-8), поэтому
    /// кодировка определяется по BOM/валидности UTF-8 с откатом на 1252.
    /// </summary>
    public static class ReportDocumentParser
    {
        static ReportDocumentParser()
        {
            // Encoding.GetEncoding(1252) на .NET требует провайдера кодовых страниц.
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }

        /// <summary>Извлекает текст файла: <c>.pdf</c> через PdfPig, иначе — как плоский текст.</summary>
        /// <param name="path">Путь к файлу.</param>
        public static string ReadText(string path)
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            return extension == ".pdf"
                ? ReadPdf(path)
                : ReadPlainText(File.ReadAllBytes(path));
        }

        private static string ReadPdf(string path)
        {
            using var pdf = PdfDocument.Open(path);
            var builder = new StringBuilder();
            foreach (var page in pdf.GetPages())
            {
                var text = page.Text;
                if (!string.IsNullOrWhiteSpace(text))
                {
                    builder.AppendLine(text);
                }
            }

            return builder.ToString();
        }

        private static string ReadPlainText(byte[] bytes)
        {
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            }

            try
            {
                // Строгий UTF-8: невалидные байты означают однобайтовую кодировку (1252).
                return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                    .GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.GetEncoding(1252).GetString(bytes);
            }
        }

        /// <summary>
        /// Извлекает секции Markdown-документа (заголовки ATX <c>#..######</c>) для RAG:
        /// заголовок секции становится метаданными <c>heading</c>, тело очищается от
        /// разметки. Документ без заголовков возвращается одной секцией с
        /// <paramref name="fallbackHeading"/> (по умолчанию — имя файла без расширения).
        /// </summary>
        /// <param name="path">Путь к Markdown-файлу.</param>
        public static IReadOnlyList<MarkdownSection> ReadMarkdownSections(string path) =>
            ParseMarkdownSections(ReadText(path), Path.GetFileNameWithoutExtension(path));

        /// <summary>
        /// Разбивает Markdown на секции по заголовкам и очищает тело от разметки.
        /// Чистая функция — используется в тестах и при импорте обзорных документов.
        /// </summary>
        /// <param name="markdown">Исходный Markdown.</param>
        /// <param name="fallbackHeading">Заголовок для текста до первого заголовка.</param>
        public static IReadOnlyList<MarkdownSection> ParseMarkdownSections(
            string markdown,
            string? fallbackHeading = null)
        {
            if (string.IsNullOrWhiteSpace(markdown))
            {
                return Array.Empty<MarkdownSection>();
            }

            var normalized = markdown.Replace("\r\n", "\n").Replace('\r', '\n');
            var sections = new List<MarkdownSection>();
            var currentHeading = string.IsNullOrWhiteSpace(fallbackHeading) ? null : fallbackHeading!.Trim();
            var body = new StringBuilder();

            void Flush()
            {
                var text = StripMarkdown(body.ToString()).Trim();
                if (text.Length > 0)
                {
                    var heading = string.IsNullOrWhiteSpace(currentHeading) ? "Обзор" : currentHeading!;
                    sections.Add(new MarkdownSection(heading, text));
                }

                body.Clear();
            }

            foreach (var rawLine in normalized.Split('\n'))
            {
                var line = rawLine.TrimEnd();
                var heading = TryParseHeading(line);
                if (heading is not null)
                {
                    Flush();
                    currentHeading = heading;
                    continue;
                }

                body.AppendLine(line);
            }

            Flush();
            return sections;
        }

        private static string? TryParseHeading(string line)
        {
            var trimmed = line.TrimStart();
            if (trimmed.Length == 0 || trimmed[0] != '#')
            {
                return null;
            }

            var level = 0;
            while (level < trimmed.Length && trimmed[level] == '#')
            {
                level++;
            }

            // ATX-заголовок: после решёток обязателен пробел, уровень 1..6.
            if (level > 6 || level >= trimmed.Length || trimmed[level] != ' ')
            {
                return null;
            }

            var text = StripMarkdown(trimmed[level..].Trim()).Trim();
            return text.Length > 0 ? text : null;
        }

        private static string StripMarkdown(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            // Разметка не несёт смысла для эмбеддинга: убираем ссылки/картинки (оставляя
            // текст), жирный/курсив, инлайн-код и маркеры списков/нумерации.
            var result = new StringBuilder(text.Length);
            using var reader = new StringReader(text);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                var cleaned = Regex.Replace(line, @"!?\[([^\]]*)\]\([^)]*\)", "$1");
                cleaned = cleaned.Replace("**", string.Empty).Replace("__", string.Empty);
                cleaned = cleaned.Replace("`", string.Empty);
                cleaned = Regex.Replace(cleaned, @"^\s{0,3}([-*+]|\d+\.)\s+", string.Empty);
                result.AppendLine(cleaned.Trim());
            }

            return result.ToString();
        }
    }

    /// <summary>Секция Markdown-документа: заголовок и очищенный от разметки текст.</summary>
    /// <param name="Heading">Заголовок секции.</param>
    /// <param name="Body">Тело секции без Markdown-разметки.</param>
    public sealed record MarkdownSection(string Heading, string Body);
}

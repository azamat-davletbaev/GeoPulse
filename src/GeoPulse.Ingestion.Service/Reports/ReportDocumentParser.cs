using System.Text;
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
    }
}

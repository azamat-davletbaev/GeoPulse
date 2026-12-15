using System.Text;

namespace GeoPulse.Core.Text
{
    /// <summary>
    /// Простое чанкование текста для RAG: по абзацам с ограничением размера чанка
    /// и перекрытием между соседними чанками. Без токенайзера — режем по словам,
    /// чтобы не разрывать слова посередине. Общий для импорта (нарезка отчётов на
    /// события report.document) и RAG-индексатора (эмбеддинги в Qdrant).
    /// </summary>
    public static class TextChunker
    {
        /// <summary>Делит текст на чанки не длиннее <paramref name="maxChars"/> с перекрытием.</summary>
        /// <param name="text">Исходный текст.</param>
        /// <param name="maxChars">Максимальная длина чанка в символах.</param>
        /// <param name="overlapChars">Перекрытие соседних чанков в символах.</param>
        public static IReadOnlyList<string> Split(string text, int maxChars = 1800, int overlapChars = 200)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return Array.Empty<string>();
            }

            if (maxChars <= 0)
            {
                maxChars = 1800;
            }

            if (overlapChars < 0 || overlapChars >= maxChars)
            {
                overlapChars = Math.Max(0, maxChars / 10);
            }

            var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            var words = normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

            var chunks = new List<string>();
            var current = new StringBuilder();

            foreach (var word in words)
            {
                if (current.Length > 0 && current.Length + 1 + word.Length > maxChars)
                {
                    var chunk = current.ToString();
                    chunks.Add(chunk);

                    // Перекрытие: сохраняем хвост предыдущего чанка в начале следующего.
                    var tail = overlapChars > 0 && chunk.Length > overlapChars
                        ? chunk[^overlapChars..]
                        : string.Empty;

                    current.Clear();
                    if (!string.IsNullOrEmpty(tail))
                    {
                        current.Append(tail).Append(' ');
                    }
                }

                if (current.Length > 0)
                {
                    current.Append(' ');
                }

                current.Append(word);
            }

            if (current.Length > 0)
            {
                chunks.Add(current.ToString());
            }

            return chunks;
        }
    }
}

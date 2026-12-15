using Qdrant.Client.Grpc;

namespace GeoPulse.AI
{
    /// <summary>
    /// Фильтр Qdrant по payload <c>field_name</c>. Keyword-match в Qdrant регистрозависим,
    /// а в коллекции <c>geopulse_docs</c> имена месторождений лежат в верхнем регистре
    /// («VOLVE», «TROLL», «ALBUSKJELL»), поэтому к введённому значению добавляются его
    /// варианты в верхнем и нижнем регистре: «Volve» из UI находит отчёты «VOLVE»,
    /// а документы чужого поля (например, «BRAGE») в выдачу не попадают.
    /// </summary>
    public static class QdrantFieldFilter
    {
        /// <summary>Ключ payload-поля с именем месторождения.</summary>
        public const string PayloadKey = "field_name";

        /// <summary>
        /// Собирает фильтр «<c>field_name</c> равен одному из вариантов имени» (точное значение,
        /// верхний и нижний регистр). Для пустого имени возвращает <c>null</c> — поиск идёт без
        /// фильтра по месторождению.
        /// </summary>
        /// <param name="fieldName">Имя месторождения из запроса (регистр может быть любым).</param>
        public static Filter? Create(string? fieldName)
        {
            var value = fieldName?.Trim();
            if (string.IsNullOrEmpty(value))
            {
                return null;
            }

            var keywords = new List<string> { value, value.ToUpperInvariant(), value.ToLowerInvariant() };
            var variants = keywords.Distinct(StringComparer.Ordinal).ToList();

            var filter = new Filter();
            filter.Must.Add(Conditions.Match(PayloadKey, variants));
            return filter;
        }
    }
}

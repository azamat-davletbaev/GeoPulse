namespace GeoPulse.Mcp.Options
{
    /// <summary>
    /// Настройки read-only интеграции с 1C:Enterprise по OData (секция <c>OneC</c>).
    /// Если <see cref="BaseUrl"/> пуст — используется встроенный mock/demo-провайдер.
    /// </summary>
    public sealed class OneCOptions
    {
        /// <summary>Базовый URL OData-сервиса 1C (например <c>http://1c/erp/odata/standard.odata</c>).</summary>
        public string BaseUrl { get; set; } = string.Empty;

        /// <summary>Пользователь для Basic-аутентификации.</summary>
        public string Username { get; set; } = string.Empty;

        /// <summary>Пароль для Basic-аутентификации.</summary>
        public string Password { get; set; } = string.Empty;

        /// <summary>Bearer-токен; если задан — используется вместо Basic.</summary>
        public string Token { get; set; } = string.Empty;

        /// <summary>Таймаут HTTP-запроса, секунды (жёстко ограничен 5 секундами).</summary>
        public int TimeoutSeconds { get; set; } = 5;

        /// <summary>Максимальное число возвращаемых записей ($top, всегда ≤ 20).</summary>
        public int Top { get; set; } = 20;

        /// <summary>Интеграция с реальной 1C настроена (задан <see cref="BaseUrl"/>).</summary>
        public bool IsConfigured => !string.IsNullOrWhiteSpace(BaseUrl);

        /// <summary>Эффективный таймаут (1..5 секунд).</summary>
        public TimeSpan EffectiveTimeout => TimeSpan.FromSeconds(Math.Clamp(TimeoutSeconds, 1, 5));

        /// <summary>Эффективный $top (1..20).</summary>
        public int EffectiveTop => Math.Clamp(Top, 1, 20);
    }
}

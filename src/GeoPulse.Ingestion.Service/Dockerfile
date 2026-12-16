FROM mcr.microsoft.com/dotnet/runtime:10.0 AS base
WORKDIR /app

USER app
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG configuration=Release
WORKDIR /src

# Контекст сборки — корень решения, пути ниже относительны корня.
# Копируем только csproj, чтобы слой restore кэшировался отдельно от исходников.
COPY ["src/GeoPulse.Ingestion.Service/GeoPulse.Ingestion.Service.csproj", "src/GeoPulse.Ingestion.Service/"]
COPY ["src/GeoPulse.Messaging/GeoPulse.Messaging.csproj", "src/GeoPulse.Messaging/"]
COPY ["src/GeoPulse.Core/GeoPulse.Core.csproj", "src/GeoPulse.Core/"]
RUN dotnet restore "src/GeoPulse.Ingestion.Service/GeoPulse.Ingestion.Service.csproj"

COPY . .
RUN dotnet build "src/GeoPulse.Ingestion.Service/GeoPulse.Ingestion.Service.csproj" -c $configuration -o /app/build

FROM build AS publish
ARG configuration=Release
RUN dotnet publish "src/GeoPulse.Ingestion.Service/GeoPulse.Ingestion.Service.csproj" -c $configuration -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .

# Минимальный набор данных Volve, запекаемый в образ: производственный Excel + текстовые
# траектории WITSML (WellWellbore). Полный датасет (EDM.XML, отчёты бурения ~385 МБ)
# парсером не используется и в образ не включается. Пути в appsettings.json относительные
# и разрешаются от рабочей директории /app.
COPY ["data/Volve_Production_data", "/app/data/Volve_Production_data"]
COPY ["data/Volve_Well_technical_data/WellWellbore", "/app/data/Volve_Well_technical_data/WellWellbore"]

# CSV SODIR (--source sodir) и отчёты Volve (--source reports) в образ НЕ запекаются:
# каталоги data/sodir и data/volve_reports в .gitignore и отсутствуют в раннерах
# GitHub Actions (иначе COPY падает на этапе сборки). В проде они монтируются в
# контейнер только на чтение — см. docker-compose.prod.yml (сервис ingestion).

# Обзорный документ проекта для RAG (docs/geopulse-overview.md → system_doc в Qdrant).
# COPY создаёт каталог назначения /app/docs автоматически.
COPY ["docs/geopulse-overview.md", "/app/docs/geopulse-overview.md"]

# Источник импорта выбирается аргументом при запуске:
#   docker run --rm geopulse-ingestion                    # volve (по умолчанию)
#   docker run --rm geopulse-ingestion --source sodir     # SODIR
#   docker run --rm geopulse-ingestion --source reports   # отчёты Volve для RAG
#   docker run --rm geopulse-ingestion --source all       # volve + sodir
ENTRYPOINT ["dotnet", "GeoPulse.Ingestion.Service.dll"]

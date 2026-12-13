FROM mcr.microsoft.com/dotnet/runtime:10.0 AS base
WORKDIR /app

USER app
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG configuration=Release
WORKDIR /src

# Контекст сборки — корень решения, пути ниже относительны корня.
COPY ["src/GeoPulse.Sodir.Ingestion/GeoPulse.Sodir.Ingestion.csproj", "src/GeoPulse.Sodir.Ingestion/"]
COPY ["src/GeoPulse.Core/GeoPulse.Core.csproj", "src/GeoPulse.Core/"]
RUN dotnet restore "src/GeoPulse.Sodir.Ingestion/GeoPulse.Sodir.Ingestion.csproj"

COPY . .
RUN dotnet build "src/GeoPulse.Sodir.Ingestion/GeoPulse.Sodir.Ingestion.csproj" -c $configuration -o /app/build

FROM build AS publish
ARG configuration=Release
RUN dotnet publish "src/GeoPulse.Sodir.Ingestion/GeoPulse.Sodir.Ingestion.csproj" -c $configuration -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .

# Датасет SODIR запекается в образ; пути в appsettings.json относительные (/app/data/sodir).
COPY ["data/sodir", "/app/data/sodir"]

ENTRYPOINT ["dotnet", "GeoPulse.Sodir.Ingestion.dll"]

// Глобальные using тестового проекта. Тестовые файлы намеренно не перечисляют
// локальные using-директивы для доменных/инфраструктурных пространств имён —
// все зависимости перечислены здесь один раз.

global using ClickHouse.Client.ADO;
global using ClosedXML.Excel;
global using Confluent.Kafka;
global using Confluent.Kafka.Admin;
global using GeoPulse.AI;
global using GeoPulse.CHIngest;
global using GeoPulse.ClickHouse;
global using GeoPulse.Consumer;
global using GeoPulse.Core.Events;
global using GeoPulse.Core.Geometry;
global using GeoPulse.Core.Models;
global using GeoPulse.Core.Repositories;
global using GeoPulse.Core.Text;
global using GeoPulse.Infrastructure;
global using GeoPulse.Infrastructure.Entities;
global using GeoPulse.Infrastructure.WellIds;
global using GeoPulse.Ingestion.Service;
global using GeoPulse.Ingestion.Service.Reports;
global using GeoPulse.Ingestion.Service.Sodir;
global using GeoPulse.Messaging;
global using GeoPulse.Tests.TestHelpers;
global using GeoPulse.WebAPI.Analytics;
global using GeoPulse.WebAPI.Controllers;
global using GeoPulse.WebAPI.Forecast;
global using GeoPulse.WebAPI.Health;
global using GeoPulse.WebAPI.Models.Api;
global using GeoPulse.WebAPI.Models.Reports;
global using GeoPulse.WebAPI.Reports;
global using Microsoft.AspNetCore.Builder;
global using Microsoft.AspNetCore.TestHost;
global using Microsoft.EntityFrameworkCore;
global using Microsoft.Extensions.Configuration;
global using Microsoft.Extensions.DependencyInjection;
global using Microsoft.Extensions.Logging.Abstractions;
global using Testcontainers.ClickHouse;
global using Testcontainers.Kafka;
global using Testcontainers.PostgreSql;
global using Xunit;

using System.Data.Common;
using System.Globalization;
using ClickHouse.Client.ADO;
using ClickHouse.Client.Utility;
using GeoPulse.ClickHouse;
using GeoPulse.Mcp.Ports;

namespace GeoPulse.WebAPI.Mcp
{
    /// <summary>
    /// Чтение помесячной добычи SODIR из ClickHouse (<c>gp.field_production_monthly</c>) по
    /// имени месторождения (carrier_name, регистр не важен). Read-only, FINAL для дедупликации.
    /// </summary>
    public sealed class SodirProductionReader : ISodirProductionReader
    {
        private const string MonthlyByCarrierSql =
            "SELECT year, month, oil_net_mill_sm3, gas_net_bill_sm3, produced_water_mill_sm3, oe_net_mill_sm3 " +
            "FROM " + ClickHouseSchema.FieldProductionMonthlyTable + " FINAL " +
            "WHERE lower(carrier_name) = {carrier:String} " +
            "ORDER BY year, month" +
            " SETTINGS max_threads = 2, max_bytes_before_external_group_by = 150000000";

        private readonly string _connectionString;

        /// <summary>Конструктор.</summary>
        public SodirProductionReader(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("ClickHouse")
                ?? throw new InvalidOperationException("Не задана ConnectionStrings:ClickHouse в appsettings.json.");
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<SodirFieldMonthly>> GetMonthlyAsync(
            string field,
            CancellationToken cancellationToken = default)
        {
            var carrier = (field ?? string.Empty).Trim().ToLowerInvariant();
            if (carrier.Length == 0)
            {
                return Array.Empty<SodirFieldMonthly>();
            }

            await using var connection = new ClickHouseConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = MonthlyByCarrierSql;
            command.AddParameter("carrier", carrier);

            var result = new List<SodirFieldMonthly>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                result.Add(new SodirFieldMonthly(
                    (int)GetDouble(reader, 0),
                    (int)GetDouble(reader, 1),
                    GetDouble(reader, 2),
                    GetDouble(reader, 3),
                    GetDouble(reader, 4),
                    GetDouble(reader, 5)));
            }

            return result;
        }

        private static double GetDouble(DbDataReader reader, int ordinal)
        {
            var value = reader.GetValue(ordinal);
            return value is null or DBNull ? 0 : Convert.ToDouble(value, CultureInfo.InvariantCulture);
        }
    }
}

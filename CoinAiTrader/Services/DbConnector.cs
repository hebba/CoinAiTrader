using System;
using System.Data;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace CoinAiTrade.Services
{
    public sealed class DbConnector : IDisposable
    {
        private static readonly SemaphoreSlim _initLock = new(1, 1);
        private static DbConnector? _instance;
        private readonly string _connString;
        private bool _disposed;

        private DbConnector(string connString) => _connString = connString;

        public static async Task<DbConnector> CreateAsync(IConfiguration config, string name = "coinAiTrade")
        {
            if (_instance != null) return _instance;
            await _initLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_instance == null)
                {
                    var connStr = config.GetConnectionString(name);
                    if (string.IsNullOrWhiteSpace(connStr))
                        throw new InvalidOperationException($"ConnectionString '{name}' not found in appsettings.json.");
                    _instance = new DbConnector(connStr);
                }
                return _instance;
            }
            finally { _initLock.Release(); }
        }

        public async Task<bool> TestConnectionAsync(CancellationToken ct = default)
        {
            await using var conn = new SqlConnection(_connString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = new SqlCommand("SELECT 1;", conn);
            var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            return result is int i && i == 1;
        }

        public async Task<DataTable> ExecuteQueryAsync(string sql, Action<SqlParameterCollection>? bind = null, int timeoutSec = 30, CancellationToken ct = default)
        {
            var dt = new DataTable();
            await using var conn = new SqlConnection(_connString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = new SqlCommand(sql, conn) { CommandTimeout = timeoutSec };
            bind?.Invoke(cmd.Parameters);
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            dt.Load(reader);
            return dt;
        }

        public async Task<int> ExecuteNonQueryAsync(string sql, Action<SqlParameterCollection>? bind = null, int timeoutSec = 30, CancellationToken ct = default)
        {
            await using var conn = new SqlConnection(_connString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = new SqlCommand(sql, conn) { CommandTimeout = timeoutSec };
            bind?.Invoke(cmd.Parameters);
            return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        public async Task<object?> ExecuteScalarAsync(string sql, Action<SqlParameterCollection>? bind = null, int timeoutSec = 30, CancellationToken ct = default)
        {
            await using var conn = new SqlConnection(_connString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = new SqlCommand(sql, conn) { CommandTimeout = timeoutSec };
            bind?.Invoke(cmd.Parameters);
            return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
        }
    }
}

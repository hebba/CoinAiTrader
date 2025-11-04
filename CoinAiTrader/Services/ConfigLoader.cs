using Microsoft.Extensions.Configuration;

namespace CoinAiTrade.Services
{
    public static class ConfigLoader
    {
        private static IConfiguration? _config;
        public static IConfiguration Config => _config ??= Build();

        private static IConfiguration Build()
        {
            return new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true)
                .Build();
        }

        public static string GetConnString(string name = "coinAiTrade")
            => Config.GetConnectionString(name)
               ?? throw new InvalidOperationException($"ConnectionString '{name}' not found.");
    }
}

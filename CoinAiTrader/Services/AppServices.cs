using System.Threading.Tasks;

namespace CoinAiTrade.Services
{
    public static class AppServices
    {
        public static DbConnector? Db { get; private set; }

        public static async Task InitAsync()
        {
            if (Db != null) return;
            var config = ConfigLoader.Config;
            Db = await DbConnector.CreateAsync(config).ConfigureAwait(false);
        }
    }
}

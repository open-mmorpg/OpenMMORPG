namespace MultiplayerARPG.MMO
{
    /// <summary>
    /// Once a minute, removes the characters and the players' storages which were neither read nor written for
    /// `CacheIdleSeconds` from the in-process cache, as the LiteNetLib database server does. Without it every one
    /// which was ever read stays until the API stops. The API writes to the database before it writes to the cache,
    /// so whatever is removed is read from the database again when it is asked for
    /// </summary>
    public class IdleCacheCleaner : BackgroundService
    {
        public const string CONFIG_IDLE_SECONDS = "CacheIdleSeconds";
        public const int DefaultIdleSeconds = 30 * 60;
        public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

        private readonly LocalDatabaseCache _cache;
        private readonly long _maxIdleMilliseconds;
        private readonly ILogger<IdleCacheCleaner> _logger;

        public IdleCacheCleaner(IDatabaseCache cache, IConfiguration configuration, ILogger<IdleCacheCleaner> logger)
        {
            // Redis entries expire by themselves
            _cache = cache as LocalDatabaseCache;
            if (!int.TryParse(configuration[CONFIG_IDLE_SECONDS], out int idleSeconds))
                idleSeconds = DefaultIdleSeconds;
            _maxIdleMilliseconds = idleSeconds * 1000L;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // 0 keeps them all
            if (_cache == null || _maxIdleMilliseconds <= 0)
                return;
            using PeriodicTimer timer = new PeriodicTimer(Interval);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                int count = _cache.RemoveIdle(_maxIdleMilliseconds);
                if (count > 0)
                    _logger.LogDebug("Removed {Count} idle characters and storages from the cache", count);
            }
        }
    }
}

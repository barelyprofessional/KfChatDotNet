using KfChatDotNetBot.Models;
using KfChatDotNetBot.Settings;
using Microsoft.EntityFrameworkCore;
using NLog;

namespace KfChatDotNetBot.Services.KasinoShop;

/// <summary>
/// Database-backed KasinoShop service managing profiles, assets, investments, loans,
/// substances, psychosis, rigging, and persistent scheduled tasks.
/// </summary>
public partial class KasinoShopService
{
    private const string RedisStateKey = "Shop:State";

    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

    private readonly ChatBot _bot;
    private readonly CancellationTokenSource _serviceCts;
    private readonly SemaphoreSlim _stateLock = new(1, 1);
    private readonly object _houseEdgeLock = new();
    private readonly SemaphoreSlim _schedulerSignal = new(0, 1);

    private KasinoShopStateModel _runtimeState = new();
    private decimal _defaultHouseEdgeModifier;
    private DateTimeOffset _pollReadyAt = DateTimeOffset.MinValue;
    private Task? _schedulerTask;
    private bool _initialized;
    private int _stopped;

    /// <summary>
    /// Global additive house edge modifier applied across all players (persisted in Redis).
    /// </summary>
    public decimal DefaultHouseEdgeModifier
    {
        get
        {
            lock (_houseEdgeLock)
            {
                return _defaultHouseEdgeModifier;
            }
        }
        private set
        {
            lock (_houseEdgeLock)
            {
                _defaultHouseEdgeModifier = value;
            }
        }
    }

    public KasinoShopService(ChatBot bot, CancellationToken cancellationToken = default)
    {
        _bot = bot ?? throw new ArgumentNullException(nameof(bot));
        _serviceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    }

    /// <summary>
    /// Loads global runtime state and timer deadlines from Redis (degrading gracefully
    /// to in-memory state if Redis is unavailable) and starts the background scheduler loop.
    /// </summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (_initialized) return;

        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopStartupDelaySeconds,
            BuiltIn.Keys.KasinoShopTaxCheckIntervalHours,
            BuiltIn.Keys.KasinoShopPsychosisPollMinutes
        ]);
        var startupDelaySeconds = settings[BuiltIn.Keys.KasinoShopStartupDelaySeconds].ToType<int>();
        var taxCheckIntervalHours = settings[BuiltIn.Keys.KasinoShopTaxCheckIntervalHours].ToType<double>();
        var psychosisPollMinutes = settings[BuiltIn.Keys.KasinoShopPsychosisPollMinutes].ToType<double>();

        var now = DateTimeOffset.UtcNow;
        _pollReadyAt = now + TimeSpan.FromSeconds(Math.Max(0, startupDelaySeconds));

        await _stateLock.WaitAsync(ct);
        try
        {
            if (_initialized) return;

            try
            {
                await using var db = new ApplicationDbContext();
                await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct);
                await db.Database.ExecuteSqlRawAsync("PRAGMA busy_timeout=5000;", ct);
            }
            catch (Exception e)
            {
                _logger.Warn(e, "Failed to configure SQLite WAL mode / busy_timeout; continuing with default settings.");
            }

            var (loadOk, loaded) = await LoadRedisStateAsync();
            _runtimeState = loaded ?? new KasinoShopStateModel();
            DefaultHouseEdgeModifier = _runtimeState.DefaultHouseEdgeModifier;

            var dirty = false;
            if (_runtimeState.NextTaxCollectionAt == null)
            {
                _runtimeState.NextTaxCollectionAt = now + TimeSpan.FromHours(taxCheckIntervalHours);
                dirty = true;
            }
            if (_runtimeState.NextPsychosisPollAt == null)
            {
                _runtimeState.NextPsychosisPollAt = now + TimeSpan.FromMinutes(psychosisPollMinutes);
                dirty = true;
            }

            if (dirty && loadOk)
            {
                await SaveRedisStateAsync(_runtimeState);
            }

            _initialized = true;
            _schedulerTask = Task.Run(() => RunSchedulerAsync(_serviceCts.Token), _serviceCts.Token);
            SignalScheduler();
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0) return;

        _serviceCts.Cancel();
        SignalScheduler();

        var schedulerTask = _schedulerTask;
        if (schedulerTask != null)
        {
            try
            {
                await schedulerTask;
            }
            catch (OperationCanceledException)
            {
                // Expected during shutdown
            }
        }

        _serviceCts.Dispose();
    }

    public async Task<decimal> GetMinimumWithdrawAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopMinWithdrawAmount)).ToType<decimal>();
    }

    private async Task<(bool Ok, KasinoShopStateModel? State)> LoadRedisStateAsync()
    {
        if (!Redis.IsAvailable)
        {
            _logger.Warn("Redis is unavailable; KasinoShop global state and timers will run in-memory.");
            return (false, null);
        }

        try
        {
            var state = await Redis.GetJsonAsync<KasinoShopStateModel>(RedisStateKey);
            return (true, state);
        }
        catch (Exception e)
        {
            _logger.Warn(e, "Failed to load KasinoShop state from Redis; falling back to in-memory defaults.");
            return (false, null);
        }
    }

    private async Task SaveRedisStateAsync(KasinoShopStateModel state)
    {
        if (!Redis.IsAvailable) return;

        try
        {
            await Redis.SetJsonAsync(RedisStateKey, state);
        }
        catch (Exception e)
        {
            _logger.Warn(e, "Failed to persist KasinoShop state to Redis; continuing with in-memory state.");
        }
    }

    private async Task UpdateRuntimeStateAsync(Action<KasinoShopStateModel> mutate, CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct);
        try
        {
            mutate(_runtimeState);
            DefaultHouseEdgeModifier = _runtimeState.DefaultHouseEdgeModifier;
            await SaveRedisStateAsync(_runtimeState);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    private async Task<KasinoShopStateModel> SnapshotRuntimeStateAsync(CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct);
        try
        {
            return new KasinoShopStateModel
            {
                DefaultHouseEdgeModifier = _runtimeState.DefaultHouseEdgeModifier,
                LeverReturnsAt = _runtimeState.LeverReturnsAt,
                NextTaxCollectionAt = _runtimeState.NextTaxCollectionAt,
                NextPsychosisPollAt = _runtimeState.NextPsychosisPollAt
            };
        }
        finally
        {
            _stateLock.Release();
        }
    }

    private void SignalScheduler()
    {
        if (_schedulerSignal.CurrentCount == 0)
        {
            try
            {
                _schedulerSignal.Release();
            }
            catch (SemaphoreFullException)
            {
                // Already signalled
            }
        }
    }

    private Task<SentMessageTrackerModel> SendChatAsync(string message, TimeSpan? autoDeleteAfter = null)
        => _bot.SendChatMessageAsync(message, autoDeleteAfter: autoDeleteAfter);

    private Task<SentMessageTrackerModel> SendRoomAsync(string message, TimeSpan? autoDeleteAfter = null)
        => _bot.SendChatMessageAsync(message, autoDeleteAfter: autoDeleteAfter, roomUuid: _bot.RoomUuid);

    private async Task SendPrivatelyAsync(int kfId, string message, CancellationToken ct = default)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            await _bot.SendDirectMessageAsync(kfId, message);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Cancelled before sending
        }
        catch (Exception e)
        {
            _logger.Error(e, "Failed to send direct message to KF user {KfId}", kfId);
        }
    }

    public static string FormatTimeLeft(DateTimeOffset? until)
    {
        if (until == null) return FormatTime(TimeSpan.Zero);
        var remaining = until.Value - DateTimeOffset.UtcNow;
        if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
        return FormatTime(remaining);
    }

    public static string FormatTime(TimeSpan time)
    {
        if (time < TimeSpan.Zero) time = TimeSpan.Zero;
        if (time.TotalHours >= 24)
        {
            return $"{(int)time.TotalDays}d {time.Hours}h";
        }

        return $"{time.Hours}h {time.Minutes}m";
    }
}

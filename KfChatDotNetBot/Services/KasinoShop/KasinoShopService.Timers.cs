using System.Text.Json;
using KfChatDotNetBot.Extensions;
using KfChatDotNetBot.Models;
using KfChatDotNetBot.Models.DbModels;
using KfChatDotNetBot.Settings;
using Microsoft.EntityFrameworkCore;

namespace KfChatDotNetBot.Services.KasinoShop;

public partial class KasinoShopService
{
    private static readonly TimeSpan MaxSchedulerWait = TimeSpan.FromMinutes(30);

    private async Task RunSchedulerAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var nextWait = await ProcessDueTasksAndGetNextWaitAsync(ct);
                if (nextWait > MaxSchedulerWait) nextWait = MaxSchedulerWait;
                if (nextWait < TimeSpan.FromSeconds(1)) nextWait = TimeSpan.FromSeconds(1);

                await _schedulerSignal.WaitAsync(nextWait, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                _logger.Error(e, "KasinoShop scheduler iteration failed.");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(15), ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private async Task<TimeSpan> ProcessDueTasksAndGetNextWaitAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var state = await SnapshotRuntimeStateAsync(ct);
        var nextDeadline = now + MaxSchedulerWait;

        void ConsiderDeadline(DateTimeOffset? deadline)
        {
            if (deadline.HasValue && deadline.Value < nextDeadline)
            {
                nextDeadline = deadline.Value;
            }
        }

        // 1. Respect initial startup delay before running announcements or passive polls
        if (now < _pollReadyAt)
        {
            ConsiderDeadline(_pollReadyAt);
            return nextDeadline - now;
        }

        // 2. Lever return timer (persisted in Redis)
        if (state.LeverReturnsAt.HasValue)
        {
            if (now >= state.LeverReturnsAt.Value)
            {
                var cleared = false;
                await UpdateRuntimeStateAsync(s =>
                {
                    if (s.LeverReturnsAt.HasValue && now >= s.LeverReturnsAt.Value)
                    {
                        s.LeverReturnsAt = null;
                        cleared = true;
                    }
                }, ct);
                if (cleared)
                {
                    await SendRoomAsync("A lever returned to its original position.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                }
            }
            else
            {
                ConsiderDeadline(state.LeverReturnsAt.Value);
            }
        }

        // 3. Active car shifts (persisted in SQLite)
        var nextShiftDeadline = await ProcessDueCarShiftsAsync(now, ct);
        ConsiderDeadline(nextShiftDeadline);

        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopTaxCheckIntervalHours,
            BuiltIn.Keys.KasinoShopPsychosisPollMinutes
        ]);
        var taxCheckIntervalHours = settings[BuiltIn.Keys.KasinoShopTaxCheckIntervalHours].ToType<double>();
        var psychosisPollMinutes = settings[BuiltIn.Keys.KasinoShopPsychosisPollMinutes].ToType<double>();

        // 4. Tax collection & foreclosure poll (persisted in Redis)
        if (!state.NextTaxCollectionAt.HasValue || now >= state.NextTaxCollectionAt.Value)
        {
            await RunTaxCollectionOnceAsync(ct);
            var nextTax = now + TimeSpan.FromHours(Math.Max(0.1, taxCheckIntervalHours));
            await UpdateRuntimeStateAsync(s => s.NextTaxCollectionAt = nextTax, ct);
            ConsiderDeadline(nextTax);
        }
        else
        {
            ConsiderDeadline(state.NextTaxCollectionAt.Value);
        }

        // 5. Passive psychosis & apology tour poll (persisted in Redis)
        if (!state.NextPsychosisPollAt.HasValue || now >= state.NextPsychosisPollAt.Value)
        {
            await RunPsychosisPollOnceAsync(ct);
            var nextPsychosis = now + TimeSpan.FromMinutes(Math.Max(1.0, psychosisPollMinutes));
            await UpdateRuntimeStateAsync(s => s.NextPsychosisPollAt = nextPsychosis, ct);
            ConsiderDeadline(nextPsychosis);
        }
        else
        {
            ConsiderDeadline(state.NextPsychosisPollAt.Value);
        }

        return nextDeadline - DateTimeOffset.UtcNow;
    }

    private async Task<DateTimeOffset?> ProcessDueCarShiftsAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var db = new ApplicationDbContext();
        var activeCars = await db.KasinoShopAssets
            .AsNoTracking()
            .Where(a => a.AssetType == AssetType.Car && (a.State & KasinoShopProfileAssetState.IsAtWork) != 0)
            .Select(a => new { a.Id, a.Extra })
            .ToListAsync(ct);

        if (activeCars.Count == 0) return null;

        var workShiftHours = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopWorkShiftHours)).ToType<double>();
        DateTimeOffset? earliestRemaining = null;
        var dueIds = new List<int>();

        foreach (var car in activeCars)
        {
            CarExtraData? extra;
            try
            {
                extra = string.IsNullOrEmpty(car.Extra)
                    ? null
                    : JsonSerializer.Deserialize<CarExtraData>(car.Extra);
            }
            catch (Exception e)
            {
                _logger.Warn(e, "Failed to deserialize CarExtraData for asset {AssetId}; skipping.", car.Id);
                continue;
            }

            var endsAt = extra?.ShiftEndsAt ?? (extra?.LastWorked + TimeSpan.FromHours(workShiftHours));
            if (!endsAt.HasValue || now >= endsAt.Value)
            {
                dueIds.Add(car.Id);
            }
            else if (!earliestRemaining.HasValue || endsAt.Value < earliestRemaining.Value)
            {
                earliestRemaining = endsAt.Value;
            }
        }

        foreach (var assetId in dueIds)
        {
            try
            {
                await CompleteCarShiftAsync(assetId, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                _logger.Error(e, "Failed to complete car shift for asset {AssetId}.", assetId);
            }
        }

        return earliestRemaining;
    }

    private async Task RunTaxCollectionOnceAsync(CancellationToken ct)
    {
        var foreclosedMessages = new List<string>();
        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            var now = DateTimeOffset.UtcNow;
            var houses = await db.KasinoShopAssets
                .Include(a => a.Profile).ThenInclude(p => p.User)
                .Include(a => a.Investment)
                .Include(a => a.ValueChangeReports)
                .Where(a => a.AssetType == AssetType.Investment && a.Investment != null && a.Investment.InvestmentType == InvestmentType.House)
                .ToListAsync(ct);

            foreach (var house in houses)
            {
                await ApplyPendingInterestAndTaxesAsync(db, house, now, ct);
                if (house.Investment?.InForeclosure == true)
                {
                    foreclosedMessages.Add($"{house.Profile.User.FormatUsername()}'s {house.Name} has been foreclosed on by the kasino to pay for unpaid property taxes.");
                    db.KasinoShopAssets.Remove(house);
                }
            }

            await db.SaveChangesAsync(ct);
        }
        finally
        {
            _dbWriteLock.Release();
        }

        foreach (var msg in foreclosedMessages)
        {
            await SendRoomAsync(msg, autoDeleteAfter: TimeSpan.FromSeconds(120));
        }
    }

    private async Task RunPsychosisPollOnceAsync(CancellationToken ct)
    {
        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopPsychosisAnnounceHours,
            BuiltIn.Keys.KasinoShopPsychosisClearDays
        ]);
        var announceCooldown = TimeSpan.FromHours(settings[BuiltIn.Keys.KasinoShopPsychosisAnnounceHours].ToType<double>());
        var psychosisClearDays = settings[BuiltIn.Keys.KasinoShopPsychosisClearDays].ToType<double>();

        const KasinoShopProfileStateFlags activeFlags =
            KasinoShopProfileStateFlags.IsPsychotic |
            KasinoShopProfileStateFlags.HasSoberChip |
            KasinoShopProfileStateFlags.InRehab;

        var pendingMessages = new List<(string Text, TimeSpan AutoDelete, string? DmText, int KfId)>();

        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            var now = DateTimeOffset.UtcNow;

            var profiles = await db.KasinoShopProfiles
                .Include(p => p.User)
                .Include(p => p.Assets).ThenInclude(a => a.Investment)
                .Where(p => (p.State & activeFlags) != 0)
                .ToListAsync(ct);

            foreach (var profile in profiles)
            {
                NormalizeProfileStateData(profile);
                var previousState = profile.State;

                var apologyMessage = await ApologyTourAsync(profile, now, ct);
                SyncProfileStateFlags(profile, psychosisClearDays, now);
                if (apologyMessage != null || profile.State != previousState)
                {
                    await db.SaveChangesAsync(ct);
                    if (apologyMessage != null)
                    {
                        pendingMessages.Add((apologyMessage, TimeSpan.FromSeconds(30), null, 0));
                    }
                }

                if (!IsPsychotic(profile.StateData, psychosisClearDays, now) || InRehab(profile.StateData, now))
                {
                    continue;
                }

                if (profile.StateData.LastPsychosisAnnounced.HasValue && now - profile.StateData.LastPsychosisAnnounced.Value < announceCooldown)
                {
                    continue;
                }

                var announcement = await AnnouncePsychosisAsync(db, profile, profile.User.KfUsername, now, sendImmediately: false, ct);
                if (announcement != null)
                {
                    pendingMessages.Add((announcement.Value.Text, TimeSpan.FromSeconds(10), announcement.Value.DmText, profile.User.KfId));
                }
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }

        foreach (var (text, autoDelete, dmText, kfId) in pendingMessages)
        {
            await SendRoomAsync(text, autoDeleteAfter: autoDelete);
            if (!string.IsNullOrEmpty(dmText))
            {
                _ = SendPrivatelyAsync(kfId, dmText, ct);
            }
        }
    }
}

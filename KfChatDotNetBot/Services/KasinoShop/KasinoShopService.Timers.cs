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

        // 1. Lever return timer (persisted in Redis)
        if (state.LeverReturnsAt.HasValue)
        {
            if (now >= state.LeverReturnsAt.Value)
            {
                await UpdateRuntimeStateAsync(s => s.LeverReturnsAt = null, ct);
                await SendRoomAsync("A lever returned to its original position.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            }
            else
            {
                ConsiderDeadline(state.LeverReturnsAt.Value);
            }
        }

        // 2. Active car shifts (persisted in SQLite)
        var nextShiftDeadline = await ProcessDueCarShiftsAsync(now, ct);
        ConsiderDeadline(nextShiftDeadline);

        // 3. Respect initial startup delay before running passive room polls
        if (now < _pollReadyAt)
        {
            ConsiderDeadline(_pollReadyAt);
            return nextDeadline - now;
        }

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
            var extra = string.IsNullOrEmpty(car.Extra)
                ? null
                : JsonSerializer.Deserialize<CarExtraData>(car.Extra);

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
            catch (Exception e)
            {
                _logger.Error(e, "Failed to complete car shift for asset {AssetId}.", assetId);
            }
        }

        return earliestRemaining;
    }

    private async Task RunTaxCollectionOnceAsync(CancellationToken ct)
    {
        await using var db = new ApplicationDbContext();
        var now = DateTimeOffset.UtcNow;
        var houses = await db.KasinoShopAssets
            .Include(a => a.Profile).ThenInclude(p => p.User)
            .Include(a => a.Investment)
            .Include(a => a.ValueChangeReports)
            .Where(a => a.AssetType == AssetType.Investment && a.Investment != null && a.Investment.InvestmentType == InvestmentType.House)
            .ToListAsync(ct);

        var foreclosedMessages = new List<string>();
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

        await using var db = new ApplicationDbContext();
        var now = DateTimeOffset.UtcNow;

        var profiles = await db.KasinoShopProfiles
            .Include(p => p.User)
            .Include(p => p.Assets).ThenInclude(a => a.Investment)
            .ToListAsync(ct);

        var changed = false;
        foreach (var profile in profiles)
        {
            NormalizeProfileStateData(profile);
            if (await ApologyTourAsync(profile, now, ct))
            {
                changed = true;
            }

            if (!IsPsychotic(profile.StateData, psychosisClearDays, now) || InRehab(profile.StateData, now))
            {
                continue;
            }

            if (profile.StateData.LastPsychosisAnnounced.HasValue && now - profile.StateData.LastPsychosisAnnounced.Value < announceCooldown)
            {
                continue;
            }

            await AnnouncePsychosisAsync(db, profile, profile.User.KfUsername, now, ct);
            changed = true;
        }

        if (changed)
        {
            await db.SaveChangesAsync(ct);
        }
    }
}

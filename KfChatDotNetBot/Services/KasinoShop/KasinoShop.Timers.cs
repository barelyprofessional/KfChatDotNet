using KfChatDotNetBot.Extensions;
using KfChatDotNetBot.Models.DbModels;
using Microsoft.EntityFrameworkCore;

namespace KfChatDotNetBot.Services;

public partial class KasinoShop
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
        var settings = await LoadSettingsAsync(ct);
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
        var nextShiftDeadline = await ProcessDueCarShiftsAsync(now, settings, ct);
        ConsiderDeadline(nextShiftDeadline);

        // 3. Respect initial startup delay before running passive room polls
        if (now < _pollReadyAt)
        {
            ConsiderDeadline(_pollReadyAt);
            return nextDeadline - now;
        }

        // 4. Tax collection & foreclosure poll (persisted in Redis)
        if (!state.NextTaxCollectionAt.HasValue || now >= state.NextTaxCollectionAt.Value)
        {
            await RunTaxCollectionOnceAsync(settings, ct);
            var nextTax = now + TimeSpan.FromHours(Math.Max(0.1, settings.TaxCheckIntervalHours));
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
            await RunPsychosisPollOnceAsync(settings, ct);
            var nextPsychosis = now + TimeSpan.FromMinutes(Math.Max(1.0, settings.PsychosisPollMinutes));
            await UpdateRuntimeStateAsync(s => s.NextPsychosisPollAt = nextPsychosis, ct);
            ConsiderDeadline(nextPsychosis);
        }
        else
        {
            ConsiderDeadline(state.NextPsychosisPollAt.Value);
        }

        return nextDeadline - DateTimeOffset.UtcNow;
    }

    private async Task<DateTimeOffset?> ProcessDueCarShiftsAsync(DateTimeOffset now, ShopSettingsSnapshot settings, CancellationToken ct)
    {
        await using var db = new ApplicationDbContext();
        var activeCars = await db.KasinoShopAssets
            .AsNoTracking()
            .Where(a => a.AssetType == AssetType.Car && (a.State & KasinoShopProfileAssetState.IsAtWork) != 0)
            .Select(a => new { a.Id, a.Extra })
            .ToListAsync(ct);

        DateTimeOffset? earliestRemaining = null;
        var dueIds = new List<int>();

        foreach (var car in activeCars)
        {
            var extra = string.IsNullOrEmpty(car.Extra)
                ? null
                : System.Text.Json.JsonSerializer.Deserialize<Models.CarExtraData>(car.Extra, JsonOptions);

            var endsAt = extra?.ShiftEndsAt ?? (extra?.LastWorked + TimeSpan.FromHours(settings.WorkShiftHours));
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

    private async Task RunTaxCollectionOnceAsync(ShopSettingsSnapshot settings, CancellationToken ct)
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
            await ApplyPendingInterestAndTaxesAsync(db, house, settings, now, ct);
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

    private async Task RunPsychosisPollOnceAsync(ShopSettingsSnapshot settings, CancellationToken ct)
    {
        await using var db = new ApplicationDbContext();
        var now = DateTimeOffset.UtcNow;
        var announceCooldown = TimeSpan.FromHours(settings.PsychosisAnnounceHours);

        var profiles = await db.KasinoShopProfiles
            .Include(p => p.User)
            .Include(p => p.Assets).ThenInclude(a => a.Investment)
            .ToListAsync(ct);

        var changed = false;
        foreach (var profile in profiles)
        {
            if (await ApologyTourAsync(profile, settings, now))
            {
                changed = true;
            }

            if (!IsPsychotic(profile.StateData, settings, now) || InRehab(profile.StateData, now))
            {
                continue;
            }

            if (profile.StateData.LastPsychosisAnnounced.HasValue && now - profile.StateData.LastPsychosisAnnounced.Value < announceCooldown)
            {
                continue;
            }

            await AnnouncePsychosisAsync(db, profile, profile.User.KfUsername, settings, now, ct);
            changed = true;
        }

        if (changed)
        {
            await db.SaveChangesAsync(ct);
        }
    }
}

using KfChatDotNetBot.Models;
using KfChatDotNetBot.Settings;

namespace KfChatDotNetBot.Services.KasinoShop;

public partial class KasinoShopService
{
    public async Task PrintRiggingStateAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var current = DefaultHouseEdgeModifier;

        if (current == 0m)
        {
            await SendChatAsync("The button is pressed.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopRiggingDialStep,
            BuiltIn.Keys.KasinoShopRiggingSwitchLow,
            BuiltIn.Keys.KasinoShopRiggingSwitchHigh
        ]);
        var step = settings[BuiltIn.Keys.KasinoShopRiggingDialStep].ToType<decimal>();
        var switchLow = settings[BuiltIn.Keys.KasinoShopRiggingSwitchLow].ToType<decimal>();
        var switchHigh = settings[BuiltIn.Keys.KasinoShopRiggingSwitchHigh].ToType<decimal>();

        if (step <= 0m)
        {
            await SendChatAsync($"Current rigging modifier: {current:0.####}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        (int flips, decimal start)[] routes =
        [
            (0, 0m),
            (1, switchLow),
            (2, switchHigh)
        ];

        (int flips, decimal start) best;
        decimal clicks;
        try
        {
            best = routes.OrderBy(r => r.flips + Math.Abs(current - r.start) / step).First();
            clicks = (current - best.start) / step;
        }
        catch (OverflowException)
        {
            await SendChatAsync($"Current rigging modifier: {current:0.####}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var parts = new List<string>();
        if (best.flips > 0)
        {
            var flipWord = "twice";
            if (best.flips == 1)
            {
                flipWord = "once";
            }
            parts.Add($"The switch was flipped {flipWord}.");
        }
        if (clicks != 0m)
        {
            var positions = Math.Abs(clicks);
            var direction = "down";
            if (clicks > 0)
            {
                direction = "up";
            }
            var plural = "s";
            if (positions == 1m)
            {
                plural = "";
            }
            parts.Add($"The dial was rotated {direction} {positions:0.####} position{plural}.");
        }

        await SendChatAsync(string.Join("[br]", parts), autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task ProcessRiggingAsync(Rigging type, decimal? keypadValue = null, bool? dialUp = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        switch (type)
        {
            case Rigging.Lever:
                var leverReturnMinutes = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopRiggingLeverReturnMinutes)).ToType<double>();
                var returnsAt = DateTimeOffset.UtcNow + TimeSpan.FromMinutes(leverReturnMinutes);
                await UpdateRuntimeStateAsync(s => s.LeverReturnsAt = returnsAt, ct);
                SignalScheduler();
                await SendChatAsync("A lever was pulled.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                break;

            case Rigging.Keypad:
                if (!keypadValue.HasValue)
                {
                    await SendChatAsync("Invalid keypad entry.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                    return;
                }

                var negativeOffset = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopRiggingKeypadNegativeOffset)).ToType<decimal>();
                var newVal = keypadValue.Value;
                if (keypadValue.Value > negativeOffset)
                {
                    newVal = -(keypadValue.Value - negativeOffset);
                }
                await UpdateRuntimeStateAsync(s => s.DefaultHouseEdgeModifier = newVal, ct);
                await SendChatAsync("Keypad value accepted.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                break;

            case Rigging.Switch:
                var switchSettings = await SettingsProvider.GetMultipleValuesAsync([
                    BuiltIn.Keys.KasinoShopRiggingSwitchLow,
                    BuiltIn.Keys.KasinoShopRiggingSwitchHigh
                ]);
                var switchLow = switchSettings[BuiltIn.Keys.KasinoShopRiggingSwitchLow].ToType<decimal>();
                var switchHigh = switchSettings[BuiltIn.Keys.KasinoShopRiggingSwitchHigh].ToType<decimal>();
                await UpdateRuntimeStateAsync(s =>
                {
                    if (s.DefaultHouseEdgeModifier != switchLow)
                    {
                        s.DefaultHouseEdgeModifier = switchLow;
                    }
                    else
                    {
                        s.DefaultHouseEdgeModifier = switchHigh;
                    }
                }, ct);
                await SendChatAsync("A switch was flipped.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                break;

            case Rigging.Button:
                await UpdateRuntimeStateAsync(s => s.DefaultHouseEdgeModifier = 0m, ct);
                await SendChatAsync("A button was pressed.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                break;

            case Rigging.Dial:
                if (!dialUp.HasValue)
                {
                    await SendChatAsync("Invalid dial entry.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                    return;
                }

                var dialStep = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopRiggingDialStep)).ToType<decimal>();
                var delta = -dialStep;
                if (dialUp.Value)
                {
                    delta = dialStep;
                }
                await UpdateRuntimeStateAsync(s =>
                {
                    s.DefaultHouseEdgeModifier += delta;
                }, ct);
                await SendChatAsync("The dial was rotated.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                break;

            default:
                await SendChatAsync("Invalid kasino shop tool.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                break;
        }
    }
}

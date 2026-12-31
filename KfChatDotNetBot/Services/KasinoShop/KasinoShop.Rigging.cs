using KfChatDotNetBot.Models;

namespace KfChatDotNetBot.Services;

public partial class KasinoShop
{
    public async Task PrintRiggingStateAsync(CancellationToken ct = default)
    {
        var settings = await LoadSettingsAsync(ct);
        var current = DefaultHouseEdgeModifier;

        if (current == 0m)
        {
            await SendChatAsync("The button is pressed.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var step = settings.RiggingDialStep;
        if (step <= 0m)
        {
            await SendChatAsync($"Current rigging modifier: {current:0.####}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        (int flips, decimal start)[] routes =
        [
            (0, 0m),
            (1, settings.RiggingSwitchLow),
            (2, settings.RiggingSwitchHigh)
        ];

        var best = routes.OrderBy(r => r.flips + Math.Abs(current - r.start) / step).First();
        var clicks = (current - best.start) / step;

        var parts = new List<string>();
        if (best.flips > 0)
        {
            parts.Add($"The switch was flipped {(best.flips == 1 ? "once" : "twice")}.");
        }
        if (clicks != 0m)
        {
            var positions = Math.Abs(clicks);
            parts.Add($"The dial was rotated {(clicks > 0 ? "up" : "down")} {positions:0.####} position{(positions == 1m ? "" : "s")}.");
        }

        await SendChatAsync(string.Join("[br]", parts), autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task ProcessRiggingAsync(Rigging type, decimal? keypadValue = null, bool? dialUp = null, CancellationToken ct = default)
    {
        var settings = await LoadSettingsAsync(ct);

        switch (type)
        {
            case Rigging.Lever:
                var returnsAt = DateTimeOffset.UtcNow + TimeSpan.FromMinutes(settings.RiggingLeverReturnMinutes);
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

                var newVal = keypadValue.Value > settings.RiggingKeypadNegativeOffset
                    ? -(keypadValue.Value - settings.RiggingKeypadNegativeOffset)
                    : keypadValue.Value;
                await UpdateRuntimeStateAsync(s => s.DefaultHouseEdgeModifier = newVal, ct);
                await SendChatAsync("Keypad value accepted.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                break;

            case Rigging.Switch:
                await UpdateRuntimeStateAsync(s =>
                {
                    s.DefaultHouseEdgeModifier = s.DefaultHouseEdgeModifier != settings.RiggingSwitchLow
                        ? settings.RiggingSwitchLow
                        : settings.RiggingSwitchHigh;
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

                await UpdateRuntimeStateAsync(s =>
                {
                    s.DefaultHouseEdgeModifier += dialUp.Value ? settings.RiggingDialStep : -settings.RiggingDialStep;
                }, ct);
                await SendChatAsync("The dial was rotated.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                break;

            default:
                await SendChatAsync("Invalid kasino shop tool.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                break;
        }
    }
}

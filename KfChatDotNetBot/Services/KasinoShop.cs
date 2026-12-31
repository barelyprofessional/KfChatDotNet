using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using KfChatDotNetBot.Extensions;
using KfChatDotNetBot.Models.DbModels;
using KfChatDotNetBot.Settings;
using NLog;
using StackExchange.Redis;
using Microsoft.EntityFrameworkCore;
using RandN;
using RandN.Compat;

namespace KfChatDotNetBot.Services;

public class KasinoShop
{
    private static RandomShim<StandardRng> _rand = RandomShim.Create(StandardRng.Create());
    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();
    private IDatabase? _redisDb;
    public static ChatBot BotInstance = null!;
    public int[] activeLoanIds = [];
    public Dictionary<int, KasinoShopProfile> Gambler_Profiles = new(); //list of all profiles, accesesd via kf user id
    public decimal DefaultHouseEdgeModifier = 0;
    public static readonly TimeSpan SaveEvery = TimeSpan.FromMinutes(2);
    private DateTime _lastSaved = DateTime.MinValue;
    private bool _saveWaiting = false;
    public KasinoShop(ChatBot kfChatBot)
    {
        BotInstance = kfChatBot;
        
        var connectionString = SettingsProvider.GetValueAsync(BuiltIn.Keys.BotRedisConnectionString).Result;
        if (string.IsNullOrEmpty(connectionString.Value))
        {
            _logger.Error($"Can't initialize the Kasino Mines service as Redis isn't configured in {BuiltIn.Keys.BotRedisConnectionString}");
            return;
        }

        var redis = ConnectionMultiplexer.Connect(connectionString.Value);
        _redisDb = redis.GetDatabase();

        _ = StartShop();
    }

    private async Task StartShop()
    {
        await LoadProfiles();
        await Task.Delay(TimeSpan.FromMinutes(3));
        _ = RunPassivePsychosisAnnouncements();
        await RunTaxCollection();
    }
    public async Task LoadProfiles()
    {
        if (_redisDb == null) throw new InvalidOperationException("Kasino shop service isn't initialized");
        var json = await _redisDb.StringGetAsync($"Shop.Profiles.State");
        var json2 = await _redisDb.StringGetAsync($"Shop.LoanIds.State");
        if (string.IsNullOrEmpty(json)) return;
        try
        {
            var options = new JsonSerializerOptions{IncludeFields = true};
            Gambler_Profiles = JsonSerializer.Deserialize<Dictionary<int, KasinoShopProfile>>(json.ToString(), options) ??
                               throw new InvalidOperationException();
            activeLoanIds = string.IsNullOrEmpty(json2)
                ? []
                : JsonSerializer.Deserialize<int[]>(json2.ToString(), options) ?? [];
            foreach (var profile in Gambler_Profiles.Values)
                foreach (var car in profile.Assets.Values.OfType<Car>().Where(c => c.is_at_work).ToList())
                    _ = FinishShiftLater(profile.ID, car.Id, profile.name);
        }
        catch (Exception e)
        {
            await _redisDb.StringSetAsync($"Shop.Profiles.Backup.{DateTime.UtcNow:yyyyMMddHHmmss}", json, null, When.Always);
            _logger.Error(e);
            _logger.Error("Potentially failed to deserialize kasinoshop details");
            Gambler_Profiles = new Dictionary<int, KasinoShopProfile>();
            activeLoanIds = [];
        }
    }

    public async Task RunTaxCollection()
    {
        while (true)
        {
            try
            {
                foreach (var profile in Gambler_Profiles.Values.ToList())
                {
                    foreach (var house in profile.Assets.Values.OfType<Investment>().Where(i => i.investment_type == InvestmentType.House).ToList())
                    {
                        house.GetCurrentValue(); //adds any tax that is due and updates inForclosure
                        if (!house.inForclosure) continue;
                        profile.Assets.Remove(house.Id);
                        await BotInstance.SendChatMessageAsync($"{profile.name}'s {house.name} has been foreclosed on by the kasino to pay for unpaid property taxes.", autoDeleteAfter: TimeSpan.FromSeconds(120));
                    }
                }

                await SaveProfiles();
            }
            catch (Exception e)
            {
                _logger.Error(e);
            }
            await Task.Delay(TimeSpan.FromDays(1));
        }
    }
    
    /// <summary>
    /// announces anyone psychotic who hasn't been announced for a day
    /// </summary>
    private async Task RunPassivePsychosisAnnouncements()
    {
        while (true)
        {
            try
            {
                foreach (var profile in Gambler_Profiles.Values.ToList())
                {
                    await ApologyTour(profile);
                    if (!profile.IsPsychotic || profile.InRehab || DateTime.UtcNow - profile.LastPsychosisAnnounced < PsychosisAnnounceEvery) continue;
                    await using var db = new ApplicationDbContext();
                    var user = await db.Users.FirstOrDefaultAsync(u => u.KfId == profile.ID);
                    if (user == null) continue;
                    await AnnouncePsychosis(profile, user.KfUsername);
                    await SaveProfiles();
                }
            }
            catch (Exception e)
            {
                _logger.Error(e);
            }
            await Task.Delay(TimeSpan.FromMinutes(10));
        }
    }
    /// <summary>
    /// saves at most once every 2 minute(SaveEvery). if it's too soon, it saves once the minute is up instead, unless you pass true in to 'force' a save
    /// </summary>
    /// <param name="now">true saves right away</param>
    public async Task SaveProfiles(bool now = false)
    {
        if (_redisDb == null) throw new InvalidOperationException("Kasino shop service isn't initialized");
        if (!now)
        {
            if (_saveWaiting) return; //a save is already on the way, it will include this change
            var wait = _lastSaved + SaveEvery - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                _saveWaiting = true;
                _ = SaveLater(wait);
                return;
            }
        }
        _lastSaved = DateTime.UtcNow;
        var options = new JsonSerializerOptions
        {
            IncludeFields = true,
            WriteIndented = false
        };
        var json = JsonSerializer.Serialize(Gambler_Profiles, options);
        var json2 = JsonSerializer.Serialize(activeLoanIds, options);
        await _redisDb.StringSetAsync($"Shop.Profiles.State", json, null, When.Always);
        await _redisDb.StringSetAsync($"Shop.LoanIds.State", json2, null, When.Always);
    }

    private async Task SaveLater(TimeSpan wait)
    {
        await Task.Delay(wait);
        _saveWaiting = false; //has to be before the save, so anything that changes during it gets saved next time
        try
        {
            await SaveProfiles(true);
        }
        catch (Exception e)
        {
            _logger.Error(e);
        }
    }
    /// <summary>
    /// deletes all the shop profiles
    /// </summary>
    public async Task ResetProfiles()
    {
        Gambler_Profiles = new Dictionary<int, KasinoShopProfile>();
        activeLoanIds = new int[0];
        await SaveProfiles();
    }

    /// <summary>
    /// sends a message printing shop balance
    /// </summary>
    /// <param name="gambler">gambler requesting balance be printed</param>
    public async Task PrintBalance(GamblerDbModel gambler)
    {
        await BotInstance.SendChatMessageAsync($"{await Gambler_Profiles[gambler.User.KfId].FormatBalanceAsync()}", autoDeleteAfter: TimeSpan.FromSeconds(10));
    }
    /// <summary>
    /// clears everyone's loans
    /// </summary>
    public async Task ResetAllLoans()
    {
        foreach (var key in Gambler_Profiles.Keys)
        {
            Gambler_Profiles[key].Loans.Clear();
            Gambler_Profiles[key].KreditScore = 1000;
        }

        activeLoanIds = [];
        await SaveProfiles();
    }

    public async Task GetCurrentRiggingState() //new version from claude
    {
        if (DefaultHouseEdgeModifier == 0)
        {
            await BotInstance.SendChatMessageAsync("The button is pressed.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        //every route starts at 0: how many times the switch is flipped, and the value that leaves you on
        (int flips, decimal start)[] routes = [(0, 0m), (1, -0.9m), (2, 1.02m)];

        //total steps = switch flips + dial clicks (0.01 each), take the shortest
        var best = routes.OrderBy(r => r.flips + Math.Abs(DefaultHouseEdgeModifier - r.start) / 0.01m).First();
        var clicks = (DefaultHouseEdgeModifier - best.start) / 0.01m;

        List<string> parts = new();
        if (best.flips > 0) parts.Add($"The switch was flipped {(best.flips == 1 ? "once" : "twice")}.");
        if (clicks != 0)
        {
            var positions = Math.Abs(clicks);
            parts.Add($"The dial was rotated {(clicks > 0 ? "up" : "down")} {positions:0.####} position{(positions == 1 ? "" : "s")}.");
        }
        await BotInstance.SendChatMessageAsync(string.Join("[br]", parts), autoDeleteAfter: TimeSpan.FromSeconds(10));
    }
    public async Task ProcessRigging(Rigging type, decimal? num = null, bool? dial = null)
    {
        /*
         * FLIP SWITCH - variate default house edge modifier to -0.9, then to 1.02 if it's currently -0.9
         *
         * PUSH BUTTON - reset house edge modifier to 0
         *
         * DIAL UP/DOWN - decrease or increase default house edge modifier by 0.01
         *
         * PULL LEVER - does nothing
         *
         * KEYPAD <num> - sets the house edge modifier to num
         */
        var oldDefault = DefaultHouseEdgeModifier;
        switch (type)
        {
            case Rigging.Lever:
                await BotInstance.SendChatMessageAsync("A lever was pulled.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                await Task.Delay(TimeSpan.FromMinutes(5));
                await BotInstance.SendChatMessageAsync("A lever returned to its original position.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                break;
            case Rigging.Keypad:
                if (num == null)
                {
                    await BotInstance.SendChatMessageAsync($"Invalid keypad entry.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                    return;
                }

                if (num > 1000.0m)
                {
                    DefaultHouseEdgeModifier =  0.0m-(num.Value - 1000.0m);
                }
                else DefaultHouseEdgeModifier = num.Value;
                await BotInstance.SendChatMessageAsync("Keypad value accepted.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                break;
            case Rigging.Switch:
                if (DefaultHouseEdgeModifier != -0.9m)
                {
                    DefaultHouseEdgeModifier = -0.9m;
                }
                else DefaultHouseEdgeModifier = 1.02m;
                await BotInstance.SendChatMessageAsync("A switch was flipped.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                break;
            case Rigging.Button:
                DefaultHouseEdgeModifier = 0;
                await BotInstance.SendChatMessageAsync("A button was pressed.",
                    autoDeleteAfter: TimeSpan.FromSeconds(10));
                break;
            case Rigging.Dial:
                if (dial == null)
                {
                    await BotInstance.SendChatMessageAsync("Invalid dial entry.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                    return;
                }
                if (dial.Value)
                {
                    DefaultHouseEdgeModifier += 0.01m;
                }
                else DefaultHouseEdgeModifier -= 0.01m;
                break;
            default:
                await BotInstance.SendChatMessageAsync("Invalid kasino shop tool.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
        }
        
        await SaveProfiles();
    }

    public decimal GetCurrentCrackPrice(GamblerDbModel gambler)
    {
        var profile = Gambler_Profiles[gambler.User.KfId];
        return CrackPrice * (profile.CrackTolerance + 1) * (1 - profile.SkinBonus(SkinBuff.CrackPrice));
    }

    public async Task ProcessTaxPayment(GamblerDbModel gambler, decimal amount)
    {
        //find the taxable asset
        int id = -1;
        decimal owed = -1;
        foreach (var a in Gambler_Profiles[gambler.User.KfId].Assets.Values)
        {
            if (a is Investment i && i.investment_type is InvestmentType.House && i.taxesOwed > 0)
            {
                id = i.Id;
                owed = i.taxesOwed;
            }
        }

        if (id == -1)
        {
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, no taxable assets found to pay taxes on.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        if (amount > owed) amount = owed;
        if (amount > Gambler_Profiles[gambler.User.KfId].Balance()[0])
        {
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you can't afford to pay {await amount.FormatKasinoCurrencyAsync()}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            await PrintBalance(gambler);
            return;
        }
        Gambler_Profiles[gambler.User.KfId].ModifyBalance(-amount);
        ((Investment)(Gambler_Profiles[gambler.User.KfId].Assets[id])).taxesOwed -= amount;
        string str = await GetTaxedAssets(gambler);
        await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you paid {await amount.FormatKasinoCurrencyAsync()} in taxes.[br]{str}", autoDeleteAfter: TimeSpan.FromSeconds(10));
        await SaveProfiles();


    }
    
    /// <summary>
    /// returns a string you can attach to the end of a message showing all the users assets that they owe taxes on
    /// </summary>
    /// <param name="gambler"></param>
    /// <returns></returns>
    public async Task<string> GetTaxedAssets(GamblerDbModel gambler)
    {
        string str = "";
        foreach (var a in Gambler_Profiles[gambler.User.KfId].Assets)
        {
            if (a.Value is Investment i && i.investment_type == InvestmentType.House && i.taxesOwed > 0)
            {
                str += $"(ID: {i.Id}) {i} - you owe {await i.taxesOwed.FormatKasinoCurrencyAsync()}.";
            }
        }

        return str;
    }
    public async Task PrintDrugMarket(GamblerDbModel gambler)
    {
        if (Gambler_Profiles[gambler.User.KfId].InRehab)
        {
            await PrintRelapseOffer(gambler);
            return;
        }
        List<string> drugs = new();
        var crackPrice = GetCurrentCrackPrice(gambler);
        drugs.Add($"1. Crack: {await crackPrice.FormatKasinoCurrencyAsync()} per dose");
        drugs.Add($"2. Weed: {await WeedPricePerHour.FormatKasinoCurrencyAsync()} per hour, up to {WeedMaxHours} hours at once");
        if (Gambler_Profiles[gambler.User.KfId].FloorNugs > 0)
        {
            drugs.Add($"3. Floor Nugs: {Gambler_Profiles[gambler.User.KfId].FloorNugs}");
        }

        var profile = Gambler_Profiles[gambler.User.KfId];
        if (profile.IsInWithdrawal)
        {
            drugs.Add($"You're in withdrawal, -{profile.WithdrawalStrength * 100:0.#}% win rate. Smoke again or stay clean for {FormatTimeLeft(profile.RecoveredAt)}.");
        }

        await BotInstance.SendChatMessageAsync(
            $"{gambler.User.FormatUsername()} drugs for sale:[br]{string.Join("[br]", drugs)}",
            autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public bool CheckWagerReq(GamblerDbModel gambler)
    {
        if (Gambler_Profiles[gambler.User.KfId].SponsorWagerLock[0] <
            Gambler_Profiles[gambler.User.KfId].SponsorWagerLock[1]) return false;
        return true;
    }

    public decimal RemainingWagerReq(GamblerDbModel gambler)
    {
        return Gambler_Profiles[gambler.User.KfId].SponsorWagerLock[1] - Gambler_Profiles[gambler.User.KfId].SponsorWagerLock[0];
    }
    
    public async Task ProcessDrugUse(GamblerDbModel gambler, decimal amount, int drug)
    {
        Dictionary<int, string> drugs = new()
        {
            {1, "Crack"},
            {2, "Weed"},
            {3, "Floor Nugs"}
        };
        if (Gambler_Profiles[gambler.User.KfId].InRehab)
        {
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you're in rehab, no drugs for another {FormatTimeLeft(Gambler_Profiles[gambler.User.KfId].RehabUntil)}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        if (!drugs.ContainsKey(drug))
        {
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, invalid drug. 1 - crack, 2 - weed, 3 - floor nugs.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        if (drug != 3)
        {
            if (Gambler_Profiles[gambler.User.KfId].Balance()[0] < amount)
            {
                await BotInstance.SendChatMessageAsync(
                    $"{gambler.User.FormatUsername()}, you can't afford to buy {await amount.FormatKasinoCurrencyAsync()} worth of {drugs[drug]}. {await Gambler_Profiles[gambler.User.KfId].FormatBalanceAsync()}", autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
            }
        }
        else //floor nugs
        {
            var currentNugs = Gambler_Profiles[gambler.User.KfId].FloorNugs;
            if (currentNugs == 0)
            {
                await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you have no floor nugs.", autoDeleteAfter:TimeSpan.FromSeconds(10));
                return;
            }
            if (currentNugs < amount)
            {
                await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you only have {Gambler_Profiles[gambler.User.KfId].FloorNugs} floor nugs, so that's all you could smoke right now.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                amount = Gambler_Profiles[gambler.User.KfId].FloorNugs;
            }
        }
        
        if (drug is 2 or 3)
        {
            double hoursLeft = Math.Max(0, (Gambler_Profiles[gambler.User.KfId].WeededUntil - DateTime.UtcNow).TotalHours);
            double newHours = drug == 2 ? (double)(amount / WeedPricePerHour) : (int)amount * 3 / 60.0;
            if (hoursLeft + newHours > WeedMaxHours)
            {
                await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you can only have {WeedMaxHours} hours of weed going at once. You have {FormatTime(TimeSpan.FromHours(hoursLeft))} left.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
            }
        }
        if (drug == 1 && Gambler_Profiles[gambler.User.KfId].HasSoberChip) //weed doesn't count, they're california sober
        {
            Gambler_Profiles[gambler.User.KfId].LoseSoberChip();
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()} lost their sober chip.", autoDeleteAfter: TimeSpan.FromSeconds(10));
        }
        if (drug is 1 or 2)
        {
            Gambler_Profiles[gambler.User.KfId].ModifyBalance(-amount);
        }

        if (drug == 1)
        {
            await BotInstance.SendChatMessageAsync($"Strange lights and puffs of smoke can be seen around the corner next to {gambler.User.FormatUsername()}'s vacant desk.[br][img]https://i.ddos.lgbt/u/6hhjp9.webp[/img]",  autoDeleteAfter: TimeSpan.FromSeconds(10));
            Gambler_Profiles[gambler.User.KfId].SmokeCrack();
            if (Gambler_Profiles[gambler.User.KfId].IsPsychotic) await AnnouncePsychosis(Gambler_Profiles[gambler.User.KfId], gambler.User.KfUsername);

        }
        else if (drug == 2)
        {
            var buffLength = TimeSpan.FromHours((double)(amount / WeedPricePerHour));
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()} is smoking weed.{(Gambler_Profiles[gambler.User.KfId].IsPsychotic ? " The voices get a little quieter." : "")}", autoDeleteAfter: TimeSpan.FromSeconds(10));
            Gambler_Profiles[gambler.User.KfId].SmokeWeed(buffLength);
            if (buffLength > TimeSpan.FromMinutes(30)) Gambler_Profiles[gambler.User.KfId].FloorNugs+=(int)buffLength.TotalMinutes/30;
            
        }
        else
        {
            Gambler_Profiles[gambler.User.KfId].FloorNugs -= (int)amount;
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()} is smoking dank floor nugs.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            Gambler_Profiles[gambler.User.KfId].SmokeWeed(TimeSpan.FromMinutes(3*(int)amount));
        }

        await SaveProfiles();
    }

    public async Task<bool> ProcessLoan(int receiverKfId, decimal amount, GamblerDbModel gUser, int senderGamblerId)
    {
        var sender = gUser.User;
        var lender = Gambler_Profiles[sender.KfId];
        var borrower = Gambler_Profiles[receiverKfId];

        if (sender.KfId == receiverKfId)
        {
            await BotInstance.SendChatMessageAsync($"{sender.FormatUsername()}, you can't make a loan to yourself.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return false;
        }

        if (!borrower.IsLoanable)
        {
            await BotInstance.SendChatMessageAsync(
                $"{sender.FormatUsername()}, {borrower.name} doesn't need your loan dewd, they're better than that now.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return false;
        }
        
        //check for a preexisting loan
        foreach (var l in borrower.Loans.Values)
        {
            if (l.payableToKf == sender.KfId)
            {
                await BotInstance.SendChatMessageAsync($"{sender.FormatUsername()}. you are still awaiting repayment from the following loan:[br]{await l.ToStringAsync(sender.KfId)}", autoDeleteAfter: TimeSpan.FromSeconds(10));
                return false;
            }

            if (l.recieverKf == sender.KfId)
            {
                await BotInstance.SendChatMessageAsync(
                    $"{sender.FormatUsername()}, {borrower.name} will not accept a loan from you until you pay back the following loan:[br]{await l.ToStringAsync(sender.KfId)}", autoDeleteAfter: TimeSpan.FromSeconds(10));
                return false;
            }
        }

        if (lender.Balance()[1] < amount)
        {
            await BotInstance.SendChatMessageAsync($"{sender.FormatUsername()}, you can't loan out {await amount.FormatKasinoCurrencyAsync()} when you're only worth {await lender.Balance()[1].FormatKasinoCurrencyAsync()}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return false;
        }

        if (borrower.KreditScore < amount)
        {
            await BotInstance.SendChatMessageAsync(
                $"{sender.FormatUsername()}, are you a fool? {borrower.name} can probably only be trusted with up to {await borrower.KreditScore.FormatKasinoCurrencyAsync()}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return false;
        }

        if (amount < MinimumLoan)
        {
            await BotInstance.SendChatMessageAsync($"{sender.FormatUsername()}, you have to loan at least {await MinimumLoan.FormatKasinoCurrencyAsync()}.", autoDeleteAfter:TimeSpan.FromSeconds(10));
            return false;
        }
        await using var db = new ApplicationDbContext();
        var targetUser = await db.Users.FirstOrDefaultAsync(u => u.KfId == receiverKfId);
        var targetGambler = targetUser == null ? null : await Money.GetGamblerEntityAsync(targetUser.Id);
        if (targetGambler == null)
        {
            await BotInstance.SendChatMessageAsync($"{sender.FormatUsername()}, couldn't find a gambler for {borrower.name}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return false;
        }
        int loanId = GenerateRandomLoanId(gUser);
        Gambler_Profiles[receiverKfId].Loans.Add(loanId,
            new Loan(amount, senderGamblerId, sender.KfId, targetGambler.Id, receiverKfId, loanId, sender));
        Gambler_Profiles[sender.KfId].Loans.Add(loanId,
            new Loan(amount, senderGamblerId, sender.KfId, targetGambler.Id, receiverKfId, loanId, sender));
        activeLoanIds = [loanId, .. activeLoanIds];
        Gambler_Profiles[receiverKfId].KreditScore -= amount / 2;
        Gambler_Profiles[sender.KfId].ModifyBalance(-amount);
        await Money.ModifyBalanceAsync(targetGambler.Id, amount, TransactionSourceEventType.Loan);
        await SaveProfiles(true);
        var owed = amount * 1.5m;
        await BotInstance.SendChatMessageAsync(
            $"{sender.FormatUsername()} loaned {await amount.FormatKasinoCurrencyAsync()} to {borrower.name} for {await owed.FormatKasinoCurrencyAsync()} later.", autoDeleteAfter: TimeSpan.FromSeconds(10));
        return true;
    }

    private int GenerateRandomLoanId(GamblerDbModel g)
    {
        int id = Money.GetRandomNumber(g, 0, 1000000000);
        int trueCounter = 0;
        for (int i = 0; i < activeLoanIds.Length; i++)
        {
            trueCounter++;
            if (activeLoanIds[i] == id)
            {
                id = Money.GetRandomNumber(g, 0, 1000000000);
                i = 0;
            }

            if (trueCounter >= 10000)
            {
                throw new Exception(
                    "failed to generate random unique loan ID between 0 and 1,000,000 after 10,000 attempts");
            }
        }

        return id;
    }
    public async Task PrintSmashableShop(GamblerDbModel gambler)
    {
        string str = "";
        int counter = 1;
        foreach (var type in Enum.GetValues<SmashableType>())
        {
            str += $"{counter}: {type} - $10000 KKK[br]";
            counter++;
        }
        await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}:[br]{str}", autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task ProcessSmashablePurchase(GamblerDbModel gambler, int type)
    {
        var smashTypes = Enum.GetValues<SmashableType>();
        type--;
        if (type < 0 || type > smashTypes.Length - 1)
        {
            await BotInstance.SendChatMessageAsync(
                $"{gambler.User.FormatUsername()}, invalid smashable type. 1 - {smashTypes.Length}", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        //smashing one renames it to "Smashed Keyboard", so check the end of the name
        if (Gambler_Profiles[gambler.User.KfId].Assets.Values.Any(a => a is Smashable && a.name.EndsWith($"{smashTypes[type]}")))
        {
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you can only have one of each. Finish smashing your {smashTypes[type]} first.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        if (Gambler_Profiles[gambler.User.KfId].Balance()[1] < 10000)
        {
            await BotInstance.SendChatMessageAsync(
                $"{gambler.User.FormatUsername()}, you don't have enough krypto to buy smashables. {await Gambler_Profiles[gambler.User.KfId].FormatBalanceAsync()}");
            return;
        }
        var id = GenerateRandomId(gambler);
        Gambler_Profiles[gambler.User.KfId].Assets.Add(id, new Smashable(id, 10000, smashTypes[type]));
        Gambler_Profiles[gambler.User.KfId].ModifyBalance(-10000);
        await SaveProfiles();
        await BotInstance.SendChatMessageAsync(
            $"Check out {gambler.User.FormatUsername()}'s new {Gambler_Profiles[gambler.User.KfId].Assets[id].name}", autoDeleteAfter:TimeSpan.FromSeconds(10));
    }
    /// <summary>
    /// Loans can be repaid both from crypto and kasino balance, preferring crypto balance first if you have any
    /// </summary>
    /// <param name="payerGambler">gamblerdbmodel of the one paying off a loan</param>
    /// <param name="payer">userdbmodel of the one paying off a loan</param>
    /// <param name="payeeKfId">kf id of the user receiving repayment of their loan</param>
    /// <param name="amount">amount of the loan that is attempting to be repaid</param>
    public async Task ProcessRepayment(GamblerDbModel payerGambler, UserDbModel payer, int payeeKfId, decimal amount) //claude update
{
    var borrower = Gambler_Profiles[payer.KfId];
    var lender = Gambler_Profiles[payeeKfId];

    //find the loan: the payer borrowed it, and it's owed to the payee
    var loan = borrower.Loans.Values.FirstOrDefault(l => l.recieverKf == payer.KfId && l.payableToKf == payeeKfId);
    if (loan == null)
    {
        await BotInstance.SendChatMessageAsync($"{payer.FormatUsername()}, you don't owe {lender.name} anything.", autoDeleteAfter: TimeSpan.FromSeconds(10));
        return;
    }

    amount = Math.Min(amount, loan.payoutAmount); //never pay more than you owe
    if (amount <= 0) return;

    //split the amount from crypto and kasino balance as available
    decimal takeFromCrypto = Math.Min(amount, Math.Max(0, borrower.Balance()[0]));
    decimal takeFromKasino = amount - takeFromCrypto;
    if (takeFromKasino > payerGambler.Balance)
    {
        await BotInstance.SendChatMessageAsync($"{payer.FormatUsername()}, you don't have enough to repay {await amount.FormatKasinoCurrencyAsync()}. Kasino: {await payerGambler.Balance.FormatKasinoCurrencyAsync()} | Krypto: {await borrower.FormatBalanceAsync()}", autoDeleteAfter: TimeSpan.FromSeconds(10));
        return;
    }

    //process the payments
    borrower.ModifyBalance(-takeFromCrypto);
    lender.ModifyBalance(amount);
    decimal remaining = loan.payoutAmount - amount;
    if (remaining <= 0)
    {
        //paid in full, clear the loan 
        borrower.Loans.Remove(loan.Id);
        lender.Loans.Remove(loan.Id);
        activeLoanIds = activeLoanIds.Where(id => id != loan.Id).ToArray();
    }
    else
    {
        loan.payoutAmount = remaining;
        if (lender.Loans.TryGetValue(loan.Id, out var lenderCopy)) lenderCopy.payoutAmount = remaining;
    }
    //gives kredit score bonus based on what is actually paid back (since you can smash your stuff to reduce your loans)
    borrower.KreditScore += amount * 3 / 4;
    if (takeFromKasino > 0) await Money.ModifyBalanceAsync(payerGambler.Id, -takeFromKasino, TransactionSourceEventType.Loan);
    await SaveProfiles(true);
    await BotInstance.SendChatMessageAsync($"{payer.FormatUsername()} repaid {await amount.FormatKasinoCurrencyAsync()} to {lender.name}. {(remaining > 0 ? $"Still owed: {await remaining.FormatKasinoCurrencyAsync()}" : "Paid in full!")}", autoDeleteAfter: TimeSpan.FromSeconds(10));
}

    public async Task PrintLoansList(GamblerDbModel gambler)
    {
        var user = gambler.User;
        string message = $"{user.FormatUsername()}";
        var msg = await BotInstance.SendChatMessageAsync($"{message}");
        await BotInstance.WaitForChatMessageAsync(msg);
        if (Gambler_Profiles[user.KfId].Loans.Count == 0)
        {
            message += " is debt free!";
            await BotInstance.KfClient.EditMessageAsync(msg.ChatMessageUuid, message);
            await Task.Delay(TimeSpan.FromSeconds(10));
            await BotInstance.KfClient.DeleteMessageAsync(msg.ChatMessageUuid);
            return;
        }

        foreach (var loan in Gambler_Profiles[user.KfId].Loans.Values)
        {
            message += $"[br]{await loan.ToStringAsync(gambler.User.KfId)}";
            await BotInstance.KfClient.EditMessageAsync(msg.ChatMessageUuid, message);
            await Task.Delay(10);
        }
        await Task.Delay(TimeSpan.FromSeconds(10));
        await BotInstance.KfClient.DeleteMessageAsync(msg.ChatMessageUuid);
    }

    
    public async Task ProcessBeg(GamblerDbModel gambler)
    {
        var user = gambler.User;
        _ = Gambler_Profiles[user.KfId].Beg(user);
        await SaveProfiles();
    }

    public async Task ProcessStopBeg(GamblerDbModel gambler)
    {
        var user = gambler.User;
        Gambler_Profiles[user.KfId].StopBegging();
        await BotInstance.SendChatMessageAsync($"{user.FormatUsername()} doesn't want your loans anymore, he's better than that dewd.", autoDeleteAfter: TimeSpan.FromSeconds(10));
        await SaveProfiles();
    }

    public async Task ProcessWithdraw(GamblerDbModel gambler, decimal amount)
    {
        int kfId = gambler.User.KfId;
        if (amount > gambler.Balance)
        {
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you don't have enough to withdraw {await amount.FormatKasinoCurrencyAsync()}. Balance: {await gambler.Balance.FormatKasinoCurrencyAsync()}", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        if (!CheckWagerReq(gambler))
        {
            await BotInstance.SendChatMessageAsync(
                $"{gambler.User.FormatUsername()}, you cannot withdraw until you have completed your wagering requirements. You have wagered {Gambler_Profiles[kfId].SponsorWagerLock[0]} / {Gambler_Profiles[kfId].SponsorWagerLock[1]} KKK.",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        
        Gambler_Profiles[gambler.User.KfId].Withdraw(amount);
        var newBalance = await Money.ModifyBalanceAsync(gambler.Id, -amount, TransactionSourceEventType.Withdraw);
        await SaveProfiles(true);
        await BotInstance.SendChatMessageAsync(
            $"{gambler.User.FormatUsername()}, you withdrew {await amount.FormatKasinoCurrencyAsync()} to your krypto balance. Kasino Balance: {await newBalance.FormatKasinoCurrencyAsync()} | {await Gambler_Profiles[kfId].FormatBalanceAsync()}", autoDeleteAfter: TimeSpan.FromSeconds(10));
        
    }

    public async Task ProcessDeposit(GamblerDbModel gambler, decimal amount)
    {
        int kfId = gambler.User.KfId;
        if (amount > Gambler_Profiles[kfId].Balance()[0])
        {
            await BotInstance.SendChatMessageAsync(
                $"{gambler.User.FormatUsername()}, you don't have enough krypto to deposit {await amount.FormatKasinoCurrencyAsync()}. {await Gambler_Profiles[kfId].FormatBalanceAsync()}");
            return;
        }
        var newBalance = await Money.ModifyBalanceAsync(gambler.Id, amount, TransactionSourceEventType.Deposit);
        Gambler_Profiles[kfId].Deposit(amount);
        await SaveProfiles(true);
        await BotInstance.SendChatMessageAsync(
            $"{gambler.User.FormatUsername()}, you deposited {await amount.FormatKasinoCurrencyAsync()} to your kasino balance. Kasino Balance: {await newBalance.FormatKasinoCurrencyAsync()} | {await Gambler_Profiles[kfId].FormatBalanceAsync()}", autoDeleteAfter: TimeSpan.FromSeconds(10));

    }

    public async Task ProcessInvestment(GamblerDbModel gambler, int item, decimal amount)
    {
        if (amount > Gambler_Profiles[gambler.User.KfId].Balance()[1])
        {
            await BotInstance.SendChatMessageAsync(
                $"{gambler.User.FormatUsername()}, you can't afford this investment. {await Gambler_Profiles[gambler.User.KfId].FormatBalanceAsync()}", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        int investmentCount = 0;
        foreach (var a in Gambler_Profiles[gambler.User.KfId].Assets.Values.ToList())
        {
            if (a is Investment i && i.investment_type != InvestmentType.House)
            {
                investmentCount++;
            }
        }

        if (investmentCount >= 10 && item != 3)
        {
            await BotInstance.SendChatMessageAsync(
                $"{gambler.User.FormatUsername()}, you already have 10 investments, you couldn't keep track of any more even if you tried.",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        
        if (item == 3 && Gambler_Profiles[gambler.User.KfId].Assets.Values.Any(a => a is Investment { investment_type: InvestmentType.House }))
        {
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you already have a house, sell it first if you want a different one.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        
        if (item < 1 || item > 3)
        {
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, invalid investment choice. 1 - gold, 2 - silver, 3 - house.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        
        
        int id = GenerateRandomId(gambler);
        string str;
        Investment newInv;
        switch (item)
        {
            case 1:
                if (amount < GoldBasePriceOz / 10)
                {
                    await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you have to buy at least 1/10 oz of gold, currently worth {await GoldBasePriceOz.FormatKasinoCurrencyAsync()} per oz.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                    return;
                }

                if (amount % (GoldBasePriceOz / 10) != 0)
                {
                    await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you can only buy gold in 1/10oz increments.", autoDeleteAfter:TimeSpan.FromSeconds(10));
                    return;
                }
                str = Money.GetRandomDouble(gambler) < 0.5 ? "chain" : "coin";
                if (amount > GoldBasePriceOz * 10)
                {
                    str = "bar";
                }
                newInv = new Investment(id, amount, GoldInterestRange, InvestmentType.Gold, $"Gold {str}");
                Gambler_Profiles[gambler.User.KfId].Assets.Add(id, newInv);
                break;
            case 2:
                if (amount % SilverBasePriceOz != 0 || amount < SilverBasePriceOz)
                {
                    await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you can only buy silver in 1oz increments, currently worth {await SilverBasePriceOz.FormatKasinoCurrencyAsync()} per oz.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                    return;
                }
                str = Money.GetRandomDouble(gambler) < 0.5 ? "chain" : "coin";
                if (amount > SilverBasePriceOz * 10)
                {
                    str = "bar";
                }
                newInv = new Investment(id, amount, SilverInterestRange, InvestmentType.Silver, $"Silver {str}");
                Gambler_Profiles[gambler.User.KfId].Assets.Add(id, newInv);
                break;
            case 3:
                if (amount < BaseHousePrice)
                {
                    await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, the cheapest available house is currently worth {await BaseHousePrice.FormatKasinoCurrencyAsync()}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                    return;
                }

                string name = "Crack Shack";
                if (amount > BaseHousePrice * 10000)
                {
                    name = "Private Island";
                }
                else if (amount > BaseHousePrice * 1000)
                {
                    name = "Compound";
                }
                else if (amount > BaseHousePrice * 100)
                {
                    name = "McMansion";
                }
                else if (amount > BaseHousePrice * 10)
                {
                    name = "House";
                }
                newInv = new Investment(id, amount, HouseInterestRange, InvestmentType.House, name);
                Gambler_Profiles[gambler.User.KfId].Assets.Add(id, newInv);
                break;
            default:
                throw new Exception("failed to purchase the investment");
        }
        await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()} is the proud new owner of a {newInv.name} worth {await newInv.originalValue.FormatKasinoCurrencyAsync()}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
        Gambler_Profiles[gambler.User.KfId].ModifyBalance(-newInv.originalValue);
        await SaveProfiles();
    }

    

    public async Task ProcessCarPurchase(GamblerDbModel gambler, int carId)
    {
        //civic audi bentley bmw
        bool hasHouse = false;
        int carCount = 0;
        //pocketwatching
        foreach (var asset in Gambler_Profiles[gambler.User.KfId].Assets.Values)
        {
            if (asset is Investment i && i.investment_type == InvestmentType.House) hasHouse = true;
            if (asset is Car c)
            {
                carCount++;
                if (c.car_type == DefaultCars.ElementAt(carId-1).Key)
                {
                    await BotInstance.SendChatMessageAsync(
                        $"{gambler.User.FormatUsername()}, you already have a {c.car_type}.", autoDeleteAfter:TimeSpan.FromSeconds(10));
                    return;
                }
            }
            
            
        }

        if (!hasHouse && carCount > 0)
        {
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you have nowhere to put another car until you get a house!", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        if (hasHouse && carCount >= 3)
        {
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, your garage is already full of cars, you can't fit any more.", autoDeleteAfter:TimeSpan.FromSeconds(10));
            return;
        }

        var car = new Car(DefaultCars.ElementAt(carId - 1).Key);
        if (car.originalValue > Gambler_Profiles[gambler.User.KfId].Balance()[1])
        {
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you can't afford this car.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        car.SetId(gambler);
        Gambler_Profiles[gambler.User.KfId].Assets.Add(car.Id, car);
        Gambler_Profiles[gambler.User.KfId].ModifyBalance(-car.originalValue);
        await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you bought {car}", autoDeleteAfter: TimeSpan.FromSeconds(10));
        await SaveProfiles();
    }

    public async Task ProcessLossBackTracking(GamblerDbModel gambler, decimal amount)
    {
        Gambler_Profiles[gambler.User.KfId].Tracker.AddLossback(amount);
        await SaveProfiles();
    }

    public static readonly TimeSpan ShiftLength = TimeSpan.FromHours(6);
    public async Task ProcessWorkJob(GamblerDbModel gambler)
    {
        bool hasCar = false;
        int carId = -1;
        foreach (var assetKey in Gambler_Profiles[gambler.User.KfId].Assets.Keys)
        {
            if (Gambler_Profiles[gambler.User.KfId].Assets[assetKey] is Car car)
            {
                carId = assetKey;
                hasCar = true;
                if (!car.is_at_work) break;
            }
        }

        if (Gambler_Profiles[gambler.User.KfId].IsPsychotic)
        {
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, go to work? This is work. You're the best gambler in the world and you're going to show these damn riggers what for. Get back to it.", autoDeleteAfter:TimeSpan.FromSeconds(10));
            return;
        }
        if (!hasCar)
        {
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you don't have a car to get a job with.", autoDeleteAfter:TimeSpan.FromSeconds(10));
            return;
        }

        if (((Car)(Gambler_Profiles[gambler.User.KfId].Assets[carId])).is_at_work)
        {
            var left = Gambler_Profiles[gambler.User.KfId].Assets.Values.OfType<Car>().Min(c => c.last_worked) + ShiftLength - DateTime.UtcNow; //whichever car gets back first
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you are already at work. You have {left.TotalHours:N2} hours left at work.", autoDeleteAfter:TimeSpan.FromSeconds(10));
            return;
        }
        ((Car)(Gambler_Profiles[gambler.User.KfId].Assets[carId])).StartShift();
        await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()} is going to work.", autoDeleteAfter: TimeSpan.FromSeconds(10));
        await SaveProfiles();
        _ = FinishShiftLater(gambler.User.KfId, carId, gambler.User.FormatUsername());
    }
    private async Task FinishShiftLater(int kfId, int carId, string name)
    {
        var left = ((Car)(Gambler_Profiles[kfId].Assets[carId])).last_worked + ShiftLength - DateTime.UtcNow;
        if (left > TimeSpan.Zero) await Task.Delay(left);
        var jobValue = ((Car)(Gambler_Profiles[kfId].Assets[carId])).job_value * (1 + Gambler_Profiles[kfId].SkinBonus(SkinBuff.WorkPay));
        ((Car)(Gambler_Profiles[kfId].Assets[carId])).FinishShift();
        Gambler_Profiles[kfId].ModifyBalance(jobValue);
        await BotInstance.SendChatMessageAsync($"{name} finished their shift and earned {await jobValue.FormatKasinoCurrencyAsync()}.", autoDeleteAfter:TimeSpan.FromSeconds(10));
        var car = (Car)Gambler_Profiles[kfId].Assets[carId];
        double wreckChance = car.WreckChance;
        if (Gambler_Profiles[kfId].LastSmokedCrack > car.last_worked) wreckChance += CarWreckChanceOnCrack;
        if (car.GetCurrentValue() <= 0 || _rand.NextDouble() < wreckChance)
        {
            Gambler_Profiles[kfId].Assets.Remove(carId);
            await BotInstance.SendChatMessageAsync($"{name} totalled their car on their way home from work.", autoDeleteAfter:TimeSpan.FromSeconds(10));
        }
        await SaveProfiles();
    }
    public async Task ProcessWagerTracking(GamblerDbModel gambler, WagerGame game, decimal amount, decimal net, decimal newBalance)
    {
        Gambler_Profiles[gambler.User.KfId].Tracker.AddWager(game, amount, net);
        if (Gambler_Profiles[gambler.User.KfId].IsSponsored)
        {
            int oldLevel = Gambler_Profiles[gambler.User.KfId].SponsorLevel;
            Gambler_Profiles[gambler.User.KfId].SponsorXp += amount * (1 + Gambler_Profiles[gambler.User.KfId].SkinBonus(SkinBuff.SponsorXp));
            int newLevel = Gambler_Profiles[gambler.User.KfId].SponsorLevel;
            decimal bonus = Gambler_Profiles[gambler.User.KfId].SponsorBonus;
            if (newLevel > oldLevel)
            {
                await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you reached sponsor level {newLevel}! Your daily sponsor bonus is now {await bonus.FormatKasinoCurrencyAsync()}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            }
        }
        var wagerLock = Gambler_Profiles[gambler.User.KfId].SponsorWagerLock;
        if (wagerLock[1] > 0)
        {
            wagerLock[0] += amount;
            bool finished = wagerLock[0] >= wagerLock[1];
            if (finished || newBalance < 1)
                Gambler_Profiles[gambler.User.KfId].SponsorWagerLock = new decimal[] { 0, 0 };
            if (finished)
                await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, wager requirement complete.", autoDeleteAfter: TimeSpan.FromSeconds(5));
        }
        //if a user is psychotic, any wager has a chance to flip them between the high and low state
        if (Gambler_Profiles[gambler.User.KfId].IsPsychotic)
        {
            bool flipped = Gambler_Profiles[gambler.User.KfId].RollPsychosis(amount);
            double calm = (Gambler_Profiles[gambler.User.KfId].IsWeeded ? WeedCalm : 1) * (1 - (double)Gambler_Profiles[gambler.User.KfId].SkinBonus(SkinBuff.Calm));
            double quoteChance = flipped ? PsychosisFlipQuoteChance : net < 0 ? PsychosisLossQuoteChance : 0;
            if (Money.GetRandomDouble(gambler) < quoteChance * calm) await AnnouncePsychosis(Gambler_Profiles[gambler.User.KfId], gambler.User.KfUsername);
            else await PsychosisWhisper(Gambler_Profiles[gambler.User.KfId], net);
            if (net < 0 && amount > newBalance/10 && Gambler_Profiles[gambler.User.KfId].CanSmash)
            {
                //if this was a lost wager of significant proportion and the user is psychotic, and has something available to smash, significant chance to smash
                if (Money.GetRandomDouble(gambler) <= PsychosisBigLossSmashChance * calm) await ProcessSmash(gambler);
            }
            else if (net < 0 && Gambler_Profiles[gambler.User.KfId].CanSmash)
            {
                //any other lost wager and user is psychotic, small chance to smash
                if (Money.GetRandomDouble(gambler) <= PsychosisSmashChance * calm) await ProcessSmash(gambler);
            }
            
        }
        
        await SaveProfiles();
    }
    
    public async Task ProcessJuicerOrRainTracking(GamblerDbModel sender, GamblerDbModel reciever, decimal amountPerReciever)
    {
        //Gambler_Profiles[sender.User.KfId].Tracker.AddWithdrawal(amountPerReciever);
        if (Gambler_Profiles.ContainsKey(reciever.User.KfId)) 
            Gambler_Profiles[reciever.User.KfId].Tracker.AddDeposit(amountPerReciever);
        if (Gambler_Profiles.ContainsKey(sender.User.KfId))
        {
            Gambler_Profiles[sender.User.KfId].Tracker.AddWithdrawal(amountPerReciever);
            Gambler_Profiles[sender.User.KfId].KreditScore += amountPerReciever / 10;
        }

        await SaveProfiles();
    }
    
    public async Task ProcessStake(GamblerDbModel gambler, decimal amount)
    {
        int investmentCount = 0;
        foreach (var a in Gambler_Profiles[gambler.User.KfId].Assets.Values.ToList())
        {
            if (a is Investment i && i.investment_type != InvestmentType.House)
            {
                investmentCount++;
                if (i.investment_type == InvestmentType.Stake)
                {
                    await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you already have a stake, you can only have one:[br]{i}", autoDeleteAfter: TimeSpan.FromSeconds(10));
                    return;
                }
            }
        }

        if (investmentCount >= 10)
        {
            await BotInstance.SendChatMessageAsync(
                $"{gambler.User.FormatUsername()}, you already have 10 investments, you couldn't keep track of any more even if you tried.",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        //check if they have enough crypto for the stake
        if (Gambler_Profiles[gambler.User.KfId].Balance()[1] < amount)
        {
            await BotInstance.SendChatMessageAsync(
                $"{gambler.User.FormatUsername()}, you don't have enough krypto to stake {await amount.FormatKasinoCurrencyAsync()}. {await Gambler_Profiles[gambler.User.KfId].FormatBalanceAsync()}", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        if (amount < 1000)
        {
            await BotInstance.SendChatMessageAsync(
                $"{gambler.User.FormatUsername()}, you have to stake a minimum for 1000 krypto.",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        int id = GenerateRandomId(gambler);

        var stake = new Investment(id, amount, CryptoStakeInterestRange, InvestmentType.Stake, "Stake");
        Gambler_Profiles[gambler.User.KfId].Assets.Add(id, stake);
        Gambler_Profiles[gambler.User.KfId].ModifyBalance(-amount);
        await BotInstance.SendChatMessageAsync(
            $"{gambler.User.FormatUsername()}, you staked {await amount.FormatKasinoCurrencyAsync()} krypto.[br] {Gambler_Profiles[gambler.User.KfId].Assets[id]} {await Gambler_Profiles[gambler.User.KfId].FormatBalanceAsync()}");
        await SaveProfiles();
    }

    public async Task ProcessSponsorship(GamblerDbModel gambler)
    {
        if (Gambler_Profiles[gambler.User.KfId].IsSponsored)
        {
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you are already sponsored.",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        Gambler_Profiles[gambler.User.KfId].IsSponsored = true;
        await BotInstance.SendChatMessageAsync(
            $"{gambler.User.FormatUsername()}, you are now sponsored! You can claim your bonus every day with !sponsor bonus", autoDeleteAfter: TimeSpan.FromSeconds(10));
        await SaveProfiles();
    }

    public async Task ProcessSponsorshipEnd(GamblerDbModel gambler)
    {
        Gambler_Profiles[gambler.User.KfId].IsSponsored = false;
        await BotInstance.SendChatMessageAsync(
            $"{gambler.User.FormatUsername()}, you are no longer sponsored!", autoDeleteAfter: TimeSpan.FromSeconds(10));
        await SaveProfiles();
    }

    public async Task ProcessSponsorBonus(GamblerDbModel gambler)
    {
        var profile = Gambler_Profiles[gambler.User.KfId];
        if (!profile.IsSponsored)
        {
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you aren't sponsored. Use !shop sponsorship first.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        if (!profile.SponsorBonusDue())
        {
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you already claimed your bonus in the last 24 hours.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        decimal bonus = profile.SponsorBonus;
        Gambler_Profiles[gambler.User.KfId].ProcessSponsorBonus(bonus);
        Gambler_Profiles[gambler.User.KfId].SponsorWagerLock[1] += bonus;
        Gambler_Profiles[gambler.User.KfId].lastSponsorBonus = DateTime.UtcNow;
        var newBalance = await Money.ModifyBalanceAsync(gambler.Id, bonus, TransactionSourceEventType.Sponsorship);
        await BotInstance.SendChatMessageAsync(
            $"{gambler.User.FormatUsername()}, you claimed your sponsor bonus of {await bonus.FormatKasinoCurrencyAsync()}. Balance: {await newBalance.FormatKasinoCurrencyAsync()}. {SponsorProgress(profile)}");
        await SaveProfiles(true);
    }
    public async Task UnStake(GamblerDbModel gambler, decimal amount = -1, int assetId = -1, bool all = false)
    {
        var profile = Gambler_Profiles[gambler.User.KfId];
        var name = gambler.User.FormatUsername();
        var stakes = profile.Assets.Values.OfType<Investment>()
            .Where(s => s.investment_type == InvestmentType.Stake && (assetId == -1 || s.Id == assetId))
            .ToList();
        if (stakes.Count == 0)
        {
            await BotInstance.SendChatMessageAsync($"{name}, you don't have a matching stake.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var unlocked = stakes.Where(s => DateTime.UtcNow - s.acquired >= TimeSpan.FromDays(7)).ToList();
        if (unlocked.Count == 0)
        {
            await BotInstance.SendChatMessageAsync($"{name}, your stake is still locked. Stakes unlock after 7 days.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        // no amount means take everything that matched
        decimal remaining = all || amount == -1 ? decimal.MaxValue : amount;
        decimal paidOut = 0;
        foreach (var stake in unlocked)
        {
            if (remaining <= 0) break;
            var value = stake.GetCurrentValue();
            var take = Math.Min(value, remaining);
            if (take == value) profile.Assets.Remove(stake.Id);
            else stake.StakePartialSale(take);
            remaining -= take;
            paidOut += take;
        }
        profile.ModifyBalance(paidOut);
        await SaveProfiles();
        await BotInstance.SendChatMessageAsync($"{name}, you unstaked {await paidOut.FormatKasinoCurrencyAsync()}. {await profile.FormatBalanceAsync()}", autoDeleteAfter: TimeSpan.FromSeconds(10));
    }
    public async Task ProcessAssetSale(GamblerDbModel gambler, int assetId)
    {
        if (!Gambler_Profiles[gambler.User.KfId].Assets.ContainsKey(assetId))
        {
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you don't have any assets with id {assetId}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        var asset = Gambler_Profiles[gambler.User.KfId].Assets[assetId];
        int cooldown;
        if (asset is Investment inv)
        {
            switch (inv.investment_type)
            {
                case InvestmentType.Gold or InvestmentType.Silver:
                    cooldown = (DateTime.UtcNow - inv.acquired).Days;
                    if (cooldown < 5)
                    {
                        await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you can't sell your {inv.investment_type} investment yet, It's been less than 5 days since you bought it. {5-cooldown} days until it arrives.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                        return;
                    }

                    break;
                case InvestmentType.Stake:
                    cooldown = (DateTime.UtcNow - inv.acquired).Days;
                    if (cooldown < 7)
                    {
                        await BotInstance.SendChatMessageAsync(
                            $"{gambler.User.FormatUsername()}, you can't sell your Stake yet, {7 - cooldown} days until it unlocks.",
                            autoDeleteAfter: TimeSpan.FromSeconds(10));
                        return;
                    }
                    else
                    {
                        await UnStake(gambler, inv.GetCurrentValue(), assetId, true);
                        return;
                    }
            }
        }
        else if (asset is Smashable smash)
        {
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, nobody wants to buy your crack finger stained {smash}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        else if (asset is Car c && c.is_at_work)
        {
            await BotInstance.SendChatMessageAsync(
                $"{gambler.User.FormatUsername()}, you can't sell your car right now because you need it to get home from work.",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        decimal saleFee = 0.1m * (1 - Gambler_Profiles[gambler.User.KfId].SkinBonus(SkinBuff.SaleFee));
        decimal value = asset.GetCurrentValue();
        decimal tax = 0;
        decimal rawSaleFee = value * saleFee;
        if (asset is Investment i && i.taxesOwed > 0)
        {
            tax = i.taxesOwed;
        }
        Gambler_Profiles[gambler.User.KfId].ModifyBalance(value - rawSaleFee - tax);
        Gambler_Profiles[gambler.User.KfId].Assets.Remove(assetId);
        await BotInstance.SendChatMessageAsync(
            $"{gambler.User.FormatUsername()} sold {asset} worth {await value.FormatKasinoCurrencyAsync()}. The kasino's {saleFee * 100:0.#}% cut of {await rawSaleFee.FormatKasinoCurrencyAsync()} was deducted. {await Gambler_Profiles[gambler.User.KfId].FormatBalanceAsync()}");
        await SaveProfiles();
    }
    

        public async Task PrintCase(GamblerDbModel gambler)
    {
        await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, a case costs {await CasePrice.FormatKasinoCurrencyAsync()} and has a random skin in it. !open case to open one, !my skins to see the skins you have.", autoDeleteAfter: TimeSpan.FromSeconds(15));
    }

    public async Task ProcessCaseOpening(GamblerDbModel gambler)
    {
        var profile = Gambler_Profiles[gambler.User.KfId];
        var name = gambler.User.FormatUsername();
        if (profile.Assets.Values.Count(a => a is Investment i && i.investment_type != InvestmentType.House) >= 10)
        {
            await BotInstance.SendChatMessageAsync($"{name}, you already have 10 investments, you couldn't keep track of any more even if you tried.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        if (profile.Balance()[1] < CasePrice)
        {
            await BotInstance.SendChatMessageAsync($"{name}, you don't have enough krypto to open a case, it costs {await CasePrice.FormatKasinoCurrencyAsync()}. {await profile.FormatBalanceAsync()}", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var skin = GenerateCaseSkin(gambler);
        profile.ModifyBalance(-CasePrice);
        profile.Assets.Add(skin.Id, skin);
        await SaveProfiles();
        string buff = skin.BuffText();
        await BotInstance.SendChatMessageAsync($"{name} opened a case and got {skin.name} (ID: {skin.Id}) worth {await skin.originalValue.FormatKasinoCurrencyAsync()}, {skin.originalValue / CasePrice:0.##}x what they paid!{(buff == "" ? "" : $"[br]Equip it with !equip {skin.Id}: {buff}.")}", autoDeleteAfter: TimeSpan.FromSeconds(30));
    }

    public async Task PrintSkins(GamblerDbModel gambler)
    {
        var profile = Gambler_Profiles[gambler.User.KfId];
        var skins = profile.Assets.Values.OfType<Skin>().OrderByDescending(s => s.GetCurrentValue()).ToList();
        if (skins.Count == 0)
        {
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you don't have any skins. !open case to get one.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        string str = $"{gambler.User.FormatUsername()}'s skins:[br]";
        foreach (var skin in skins)
        {
            string buff = skin.BuffText();
            str += $"{(skin == profile.EquippedSkin ? "(equipped) " : "")}{skin.name} (ID: {skin.Id}) worth {await skin.GetCurrentValue().FormatKasinoCurrencyAsync()} - {(buff == "" ? "no buff" : buff)}[br]";
        }
        await BotInstance.SendChatMessageAsync($"{str}!equip <id> to equip one.", autoDeleteAfter: TimeSpan.FromSeconds(30));
    }

    public async Task ProcessEquip(GamblerDbModel gambler, int id)
    {
        var profile = Gambler_Profiles[gambler.User.KfId];
        var name = gambler.User.FormatUsername();
        if (!profile.Assets.TryGetValue(id, out var asset) || asset is not Skin skin)
        {
            await BotInstance.SendChatMessageAsync($"{name}, you don't have a skin with id {id}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        if (skin == profile.EquippedSkin)
        {
            await BotInstance.SendChatMessageAsync($"{name}, that skin is already equipped.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        if (skin.BuffText() == "")
        {
            await BotInstance.SendChatMessageAsync($"{name}, {skin.name} doesn't do anything, so there's no point in equipping it.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        var canSwapAt = profile.LastSkinSwap + SkinSwapCooldown;
        if (DateTime.UtcNow < canSwapAt)
        {
            await BotInstance.SendChatMessageAsync($"{name}, you can't equip another skin for {FormatTimeLeft(canSwapAt)}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        profile.EquippedSkinId = id;
        profile.LastSkinSwap = DateTime.UtcNow;
        await SaveProfiles();
        await BotInstance.SendChatMessageAsync($"{name} equipped {skin.name}: {skin.BuffText()}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
    }


    public async Task PrintShoeMarket(GamblerDbModel gambler)
    {
        string str = "Shoes for sale:[br]";
        var shoeMarket = Gambler_Profiles[gambler.User.KfId].shMarket;
        int counter = 1;
        foreach (var shoe in shoeMarket.GetShoes(gambler))
        {
            str += $"{counter}: {shoe}[br]";
            counter++;
        }
        await BotInstance.SendChatMessageAsync(str, autoDeleteAfter: TimeSpan.FromSeconds(15));
    }
    public async Task ProcessShoePurchase(GamblerDbModel gambler, int num)
    {
        //yeezy adidas jordan
        int investmentCount = 0;
        foreach (var a in Gambler_Profiles[gambler.User.KfId].Assets.Values.ToList())
        {
            if (a is Investment i && i.investment_type != InvestmentType.House)
            {
                investmentCount++;
            }
        }

        if (investmentCount >= 10)
        {
            await BotInstance.SendChatMessageAsync(
                $"{gambler.User.FormatUsername()}, you already have 10 investments, you couldn't keep track of any more even if you tried.",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        
        var shoeMarket = Gambler_Profiles[gambler.User.KfId].shMarket;
        var shoe = shoeMarket.GetShoes(gambler)[num-1];
        
        if (Gambler_Profiles[gambler.User.KfId].Balance()[1] < shoe.originalValue)
        {
            await BotInstance.SendChatMessageAsync(
                $"{gambler.User.FormatUsername()}, you don't have enough krypto to buy {shoe}.[br] {await Gambler_Profiles[gambler.User.KfId].FormatBalanceAsync()}");
            return;
        }
        Gambler_Profiles[gambler.User.KfId].Assets.Add(shoe.Id, shoe);
        Gambler_Profiles[gambler.User.KfId].ModifyBalance(-shoe.originalValue);
        Gambler_Profiles[gambler.User.KfId].shMarket.SellsShoeTo(gambler, num - 1);
        await SaveProfiles();
        await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()} is now the proud owner of a pair of new {shoe.brand} shoes worth {await shoe.originalValue.FormatKasinoCurrencyAsync()}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
    }
    public async Task UpdateGambler(GamblerDbModel gambler)
    {
        //if someone abandons their gambler profile they can do !shop update gambler to update their shops gambler profile to the new one
        if (Gambler_Profiles[gambler.User.KfId].GamblerId == gambler.Id)
        {
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, gambler ID is already matching.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        Gambler_Profiles[gambler.User.KfId].GamblerId = gambler.Id;
        await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, shop gambler ID successfully updated.", autoDeleteAfter: TimeSpan.FromSeconds(10));
        await SaveProfiles();
    }
    
    
    /*
     * STUFF TO IMPLEMENT IF THIS PROBLEM ACTUALLY HAPPENS, CURRENTLY UNIMPLEMENTED----------------------------------------------------------------
     */
    public async Task UpdateProfileId(GamblerDbModel gambler)
    {
        //if someone gets their account fucked with by null, assuming their gambler id stays the same
        foreach (var key in Gambler_Profiles.Keys)
        {
            if (Gambler_Profiles[key].GamblerId == gambler.Id)
            {
                Gambler_Profiles[key].ID = gambler.User.KfId;
            }
        }
        await SaveProfiles();
    }
    /*
     * -----------------------------------------------------------------------------------------------------------------------------------------
     */
    public async Task ProcessSmash(GamblerDbModel gambler)
    {
        bool smashed = await BotInstance.BotServices.KasinoShop!.Gambler_Profiles[gambler.User.KfId].Smash(gambler);
        int num = Money.GetRandomNumber(gambler, 0, SmashCarousel.Count - 1);
        if (smashed) await BotInstance.SendChatMessageAsync($"[img]{SmashCarousel[num]}[/img]", autoDeleteAfter:TimeSpan.FromSeconds(10));
        await SaveProfiles();
    }

    public async Task PrintRtp(GamblerDbModel gambler)
    {
        var rtp = Gambler_Profiles[gambler.User.KfId].Tracker.GetRtp(gambler);
        await BotInstance.SendChatMessageAsync(rtp, autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task PrintAssets(GamblerDbModel gambler)
    {
        string str = $"{gambler.User.FormatUsername()}'s assets:[br]";
        string soberChip = "";
        if (Gambler_Profiles[gambler.User.KfId].HasSoberChip) soberChip = $"[br]Sober chip: {Gambler_Profiles[gambler.User.KfId].DaysSober} days clean{(Gambler_Profiles[gambler.User.KfId].CaliforniaSober ? " (California sober)" : "")}";
        str += $"{soberChip}.[br]";
        int counter = 1;
        bool hasAssets = false;
        foreach (var asset in Gambler_Profiles[gambler.User.KfId].Assets.Values.OrderByDescending(a => a.GetCurrentValue()))
        {
            str += $"{counter}: {asset}[br]";
            counter++;
            hasAssets = true;
        }
        if (!hasAssets) str = $"{gambler.User.FormatUsername()}, you don't have any assets.[br]{soberChip}.";
        await BotInstance.SendChatMessageAsync(str, autoDeleteAfter: TimeSpan.FromSeconds(60));
    }

    public async Task PrintInvestments(GamblerDbModel gambler)
    {
        string str = $"{gambler.User.FormatUsername()}'s investments:[br]";
        int counter = 1;
        bool hasInvestments = false;
        foreach (var asset in Gambler_Profiles[gambler.User.KfId].Assets.Values.OrderByDescending(a => a.GetCurrentValue()))
        {
            if (asset is Investment i)
            {
                str += $"{counter}: {i}[br]";
                counter++;
                hasInvestments = true;
            }
        }
        if (!hasInvestments) str = $"{gambler.User.FormatUsername()}, you don't have any investments.";
        await BotInstance.SendChatMessageAsync(str, autoDeleteAfter: TimeSpan.FromSeconds(60));
    }
    public static string FormatTimeLeft(DateTime until) => FormatTime(until - DateTime.UtcNow);
    public static string FormatTime(TimeSpan time)
    {
        return time.TotalHours >= 24 ? $"{time.Days}d {time.Hours}h" : $"{time.Hours}h {time.Minutes}m";
    }

    /// <summary>
    /// krypto minus loans + kasino balance + everything they own
    /// </summary>
    public decimal NetWorth(GamblerDbModel gambler)
    {
        var profile = Gambler_Profiles[gambler.User.KfId];
        return profile.Balance()[1] + gambler.Balance + profile.Assets.Values.Sum(a => a.GetCurrentValue());
    }

    public decimal RehabPrice(GamblerDbModel gambler)
    {
        decimal discount = Gambler_Profiles[gambler.User.KfId].SkinBonus(SkinBuff.RehabPrice);
        return Math.Max(MinRehabPrice, Math.Round(NetWorth(gambler) * RehabNetWorthPrice * (1 - discount), 2));
    }

    public async Task ProcessRehab(GamblerDbModel gambler, bool confirmed)
    {
        var profile = Gambler_Profiles[gambler.User.KfId];
        var name = gambler.User.FormatUsername();
        if (profile.InRehab)
        {
            await BotInstance.SendChatMessageAsync($"{name}, you have {FormatTimeLeft(profile.RehabUntil)} of rehab left.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        if (profile.CrackTolerance == 0 && !profile.IsPsychotic)
        {
            string clean = profile.HasSoberChip ? $" You've been clean for {profile.DaysSober} days." : "";
            await BotInstance.SendChatMessageAsync($"{name}, you don't need rehab.{clean}", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var price = RehabPrice(gambler);
        var length = FormatTime(profile.RehabLength);
        if (!confirmed)
        {
            string psychosis = profile.IsPsychotic ? " and your psychosis" : "";
            string apology = profile.IsSponsored && profile.SponsorXpLost > 0 ? $" We will give back {profile.SponsorXpLost * ApologyTourXpShare:N0} XP upon completion of rehab." : "";
            await BotInstance.SendChatMessageAsync($"{name}, you need {length} of rehab for {await price.FormatKasinoCurrencyAsync()}. No drugs until it's over. Finishing it clears your tolerance of {profile.CrackTolerance}{psychosis}. {apology} Quitting on your own would take {FormatTimeLeft(profile.RecoveredAt)}. !shop rehab confirm to check in.", autoDeleteAfter: TimeSpan.FromSeconds(20));
            return;
        }

        if (profile.Balance()[0] < price)
        {
            await BotInstance.SendChatMessageAsync($"{name}, you don't have enough krypto for rehab, it costs {await price.FormatKasinoCurrencyAsync()}. {await profile.FormatBalanceAsync()}", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        profile.ModifyBalance(-price);
        profile.EnterRehab();
        await SaveProfiles();
        await BotInstance.SendChatMessageAsync($"{name} checked into rehab for {length}. It cost {await price.FormatKasinoCurrencyAsync()}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public decimal RelapsePrice(GamblerDbModel gambler)
    {
        return GetCurrentCrackPrice(gambler) * RelapsePriceMultiplier * (1 - Gambler_Profiles[gambler.User.KfId].SkinBonus(SkinBuff.RelapsePrice));
    }

    private async Task PrintRelapseOffer(GamblerDbModel gambler)
    {
        string offer = AllowRelapse ? $" Mr. Christmas will meet you out back for {await RelapsePrice(gambler).FormatKasinoCurrencyAsync()}, but you'll get kicked out. !call derrick confirm" : "";
        await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you're in rehab for another {FormatTimeLeft(Gambler_Profiles[gambler.User.KfId].RehabUntil)}.{offer}", autoDeleteAfter: TimeSpan.FromSeconds(15));
    }

    public async Task ProcessRelapse(GamblerDbModel gambler)
    {
        var profile = Gambler_Profiles[gambler.User.KfId];
        if (!profile.InRehab || !AllowRelapse)
        {
            await PrintDrugMarket(gambler);
            return;
        }

        var price = RelapsePrice(gambler);
        if (profile.Balance()[0] < price)
        {
            await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, Mr. Christmas wants {await price.FormatKasinoCurrencyAsync()} up front. {await profile.FormatBalanceAsync()}", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        profile.ModifyBalance(-price);
        profile.RehabUntil = DateTime.MinValue;
        profile.SmokeCrack();
        await SaveProfiles();
        await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()} got kicked out of rehab after being caught in the alley with Mr. Christmas.", autoDeleteAfter: TimeSpan.FromSeconds(10));
        if (Gambler_Profiles[gambler.User.KfId].IsPsychotic) await AnnouncePsychosis(Gambler_Profiles[gambler.User.KfId], gambler.User.KfUsername);
    }

    /// <summary>
    /// 
    /// </summary>
    /// <param name="profile">kasino shop profile</param>
    /// <param name="n">unformatted username</param>
    private async Task AnnouncePsychosis(KasinoShopProfile profile, string n)
    {
        string name = n;
        string formatted = profile.name;
        string quote = $"[quote=\"{name}\"][size=1]";
        string assetQuote = profile.MostExpensiveAsset()?.name ?? "Yeezys";
        List<string> psychosisSayings = new List<string>
        {
            $"{quote}I SWEAR TO GOD I'M GONNA DO IT I SWEAR TO GOD I'M GONNA DO IT I'M GONNA KILL MYSELF... CALL EM DEWD FUCKIN CALL EM...  I'M ABOUT TO DO IT FR I'M WRITING A NOTE RIGHT NOW... ITS GONNA BE TOO LATE ITS GONNA BE TOO LATE, I PROMISE YOU, IF I SEE ANYTHING OUT THERE I'M GONNA DO IT BRO[/quote]",
            $"{quote}Listen closely... ok it stopped now... no wait... It sound like there's like a fuckin animal... I'm not kidding, I'm not tripping dewd... I'm gonna freak out if something comes out of one of these cups or something dewd...[/quote]",
            $"{quote}Hey guys, {name} here obviously, I wanna publicly apologize to the Kasino for not only my shitty and very immature behaviour lately, of thinking that they're... of thinking that they're... you know... I'm just saying all this bad stuff about them and its not right. They have treated me very well and I just want to say I am so sorry... I want to - ah fuck man... and I want to let you guys know that I am never touching an original again, I am done with those. Going back to what I was saying, it was so unprofessional of me, so wrong for me to do that to them, and to say that and to make them look bad when they're treating me so well.[/quote]",
            $"{quote}The Kasino has been really fucking me over lately, like big time. I'm sick of them having so much control of my emotions that it just makes me disgusted doing this anymore. They give me pennies bro. They're making me lose every fucking time. IF YOU THINK THATS FUCKING SCAMMY, TYPE A SCAM IN THE CHAT! If you think thats 100% legitimate, type something else. I think they actually sit back and laugh. I'm the biggest Kasino gambler, I'm one of the top two, I've gotta be. They gotta be watching, and I'm losing non stop. And have you ever noticed, when I do hit, I hit IN ABUNDANCE, OVER AND OVER, LIKE A FUCKING SWITCH HAS BEEN FLIPPED?![/quote]",
            $"{quote}I stood my fucking ground when I wrote my kasino sponsor yesterday. They aren't gonna like this message when they see this. I'm fucking gone if this doesn't, you know what I'm saying? They pay all you fucking small fries more than me, they have no respect. I need more money I need to get a nice house and shit I just need that. They can afford to pay me bank dewd I'm just saying.[/quote]",
            $"{quote}Why doesn't the Kasino fucking respect me and see all the good shit I'm doing for your fucking platform. WHY THE FUCK DO YOU MAKE ME LOSE EVERY DAY! I WOULD LOVE TO KNOW! WHY THE FUCK DO I LOSE, EVERY, FUCKING, DAY! I GIVE IT ALL BACK! FUCKING SUCK MY BALLSACK![/quote]",
            $"{quote}Just talking about how much more money I'm about to be making here soon. It's just gonna happen. I'm gonna be making $3-400,000 KKK a year, I'm gonna be buying 10 of these {assetQuote}'s a year, and giving them to fucking little cousins and nephews and have them fucking swagged out in Krada and Kucci. While I fucking pay off all my family's fucking houses and shit dewd. We're gonna be comfortable dewd and its all gonna be because I did it, THE FUCKING BLACK SHEEP OF THE FAMILY, THE FUCKING FAILURE, THE FUCKING KID WHO BARELY GRADUATED HIGH SCHOOL, SWINGS THE BASEBALL BAT, HITS THE GRAND SLAM, GETS ALL 4 BASES IN OH MY FUCKING GOD {name.ToUpper()} DOES IT AGAIN![/quote]",
            $"{quote}I AM THE FUCKING UNDERDOG THATS GONNA BE THE FUCKING TOP DOG BITCH. THIS IS HOW YOU GO FROM THE BOTTOM TO THE FUCKING TOP. FUCKING GARBAGE, FRONT PAGE OF THE NEWSPAPER, ARRESTED, TO THE TOP, AND ALL YOU MOTHERFUCKERS ARE GONNA BE SO MAD WHILE I'M SKEETIN ON YOUR MOMS FUCKIN FACES, CAUSE THEY'RE GONNA BE SUCKING ME FOR 5 BANDS AT A TIME.[/quote]",
            $"{quote}You all try to make me look like such a bad guy, but I guarantee I'm making more money than all you pussies. I guarantee that I'm doing better than you. And I guarantee that I inspire more people than y'all. And not only that, I encourage people, and not only that, I'm fuckin better looking, thats for sure, I'll fuck'er right in the pussy. [/quote]",
            $"{quote}SAY SOMETHING! You are literally safe behind a computer screen, and you still can't find something to say, because you have a little chode. I like putting people in their place and making them lash out. Its so satisfying when somebody tries to make me look bad and I lash back and make them look like a fucking retard, its actually super satisfying. It really does make me feel better. When these shitheads get put in their place it makes me feel like a god damn demon. Its better than busting a nut dewd, its better.[/quote]",
            $"{quote}You guys are all so fucking fake it makes me sick dewd. When is Awful Avenue going to put me under his wing? I think I'm the laughingstock of all this. I think they sit back and they watch and they laugh at me, and they're making me lose every day. I'm serious dewd, because why the fuck else am I not... Now listen dewd, if I'm making 100% sense to you and I don't sound like I'm mentally ill, type a 1 please. They're trying to say I'm going schizo.[/quote]",
            $"{quote}I'm trying to tell you you look at these people dewd, I'm not trying to compare myself to the greats or anything, but bro I am gifted man. I am gifted to show how I really feel about myself dewd and thats why all you guys talk so much shit about me because you don't even act like your true self. If I was my true self all the time I would literally get killed. I'm not kidding, you look at fucking MLK, all these guys, all these people that really could have changed and really moved the world, they got fucking killed bro. I'm tryina tell you something. They don't want us to fucking win bro they're trying to suppress me and shit. [/quote]",
            $"{quote}I'm dying dewd its crazy bro.  The stress is fucking killing me bro. How do they not see that its killing me bro. This shit is fucking killing me bro. This shit is ruining my life.  Its really - this shit is fucking not good dewd... this shit's really fucking bad dewd its fucking demonic, its evil dewd. Its all fucking wrong dewd, fucking wrong. I don't have a soul anymore where's my fucking soul at bro this shit is crazy dewd. This shit has taken fucking everything from me bro fucking EVERYTHING. [/quote]",
            $"{quote}I fucking hate you I fucking hate my life. I hate my life so much I don't even want to live anymore dewd I swear to god. I'm not saying I'm suicidal, I'm not suicide baiting like everyone says I do, no, I HATE MY LIFE. I DON'T LIKE LIVING ANYMORE, OK? Doesn't mean I'm going to fucking kill myself. Whats the matter with you guys always saying that I do that? I hate my life dewd. You think I'm kidding? YOU THINK I LIKE MY LIFE? ARE YOU FUCKING STUPID?! [/quote]",
            $"{quote}!hostess Hi can you please self exclude me for 3 days i can't control myself and its really effecting my mental health as of latelyy. thank you very much [/quote]",
            $"{quote}I want every single one of you guys to know that you are very special in very different... there's some way that you are very special, very unique. I want you guys to all know, every single one of you, that you're all loved, you are very loved, and you are very special, and I want you guys to know that I love you guys and I don't even know you.[/quote]",
            $"{quote}I swear to god its over dewd. I'm telling you guys dewd, I'm fucking done bro, I won't be - yo I'm telling you guys bro. I'm telling you guys, its fucking over dewd. I promise guys. I promise. Its fucking over dewd you'll see bro. Very soon. You'll see very soon. I'm telling you bro, you don't gotta believe me. No its not ok. It'll be ok. Everything will be fine. It'll be the end of it dewd. It'll be over. I won't be miserable anymore. I fucking want to die so bad dewd. [/quote]",
            $"{quote}I'm about to quit everything bro. I put that on everything I fucking love bro. Just because I've been saying that when I get really mad and shit, I'm just being real right now, I'm struggling, you guys make it really hard, and no one's standing up for me, and you're making ME feel bad I can't do this anymore. I can't deal with this fake shit. I'm dead ass serious. Everybody hates me, or acts like they don't fuck with me, at least in front of everybody, no one shows love in front of everybody.[/quote]",
            $"{quote}I'm doing it right now. I don't give a fuck anymore I can't do this anymore bro. I think this is the best thing for me, I think what I'm about to do is the best thing for everybody, its gonna be good for me, and my family,  and my parents, and everyone will be able to live peacefully, and I won't be miserable anymore. Are y'all ready to see me do it right now? Here we go dewd. Here we go. Start recording.[/quote]",
            $"{formatted}'s third eye has been opened.",
            $"{formatted} is cooking up a steak in the microwave.",
            $"{quote}So who created us exactly? Can anyone tell me that? Obama is a good guy? Or no? Maybe not? No he's not is he. He's got demons. Is that bad? There are different dimensions and stuff aren't there? There really is.[/quote]",
            $"{quote}Edging is good, isn't it? Isn't it? It is. No? Yeah. Its good. It is good. We're all connected. Its so good. I used to tap into that man.[/quote]",
            $"{quote}I could be wrong here, but chips and salsa tastes the same at breakfast time as it does at dinner time.[/quote]",
        };
        int rand = _rand.Next(psychosisSayings.Count);
        await BotInstance.SendChatMessageAsync($"{psychosisSayings[rand]}", autoDeleteAfter:TimeSpan.FromSeconds(10), roomUuid: BotInstance.RoomUuid);
        profile.LastPsychosisAnnounced = DateTime.UtcNow;
        await BadPress(profile);
        await SaveProfiles();
    }
    /// <summary>
    /// sponsors don't like seeing their gamblers lose it in public, costs them some of their sponsor xp
    /// </summary>
    private async Task BadPress(KasinoShopProfile profile)
    {
        if (profile.SponsorXp <= 0 || DateTime.UtcNow - profile.LastBadPress < BadPressCooldown) return;
        profile.LastBadPress = DateTime.UtcNow;
        int oldLevel = profile.SponsorLevel;
        decimal lost = profile.SponsorXp * BadPressXpLoss * (1 - profile.SkinBonus(SkinBuff.BadPress));
        profile.SponsorXp -= lost;
        profile.SponsorXpLost += lost;
        if (!profile.IsSponsored) return;
        string dropped = profile.SponsorLevel < oldLevel ? $" You got dropped to sponsor level {profile.SponsorLevel}." : "";
        _ = SendPrivately(profile.ID,$"We saw that. For this transgression, you lost {lost:N0} sponsor XP.{dropped}");
    }

    /// <summary>
    /// finishing rehab gets back some of the xp they lost to bad press
    /// </summary>
    private async Task ApologyTour(KasinoShopProfile profile)
    {
        if (!profile.HasSoberChip || !profile.IsSponsored || profile.SponsorXpLost <= 0) return;
        int oldLevel = profile.SponsorLevel;
        decimal forgiven = profile.SponsorXpLost * ApologyTourXpShare;
        profile.SponsorXp += forgiven;
        profile.SponsorXpLost = 0;
        string back = profile.SponsorLevel > oldLevel ? $" They're back up to sponsor level {profile.SponsorLevel}." : "";
        await BotInstance.SendChatMessageAsync($"{profile.name} finished rehab and is really sorry for everything they said about the Kasino. We forgave them and gave back {forgiven:N0} sponsor XP.{back}", autoDeleteAfter: TimeSpan.FromSeconds(30));
        await SaveProfiles();
    }

    private static string SponsorProgress(KasinoShopProfile profile)
    {
        string next = profile.SponsorLevel < SponsorLevels.Length ? $" / {SponsorLevels[profile.SponsorLevel].xp:N0}" : "";
        return $"Sponsor level {profile.SponsorLevel} ({profile.SponsorXp:N0}{next} XP)";
    }

    /// <summary>
    /// small chance to say something to a psychotic gambler after a bet, gets more likely and darker the deeper they are
    /// </summary>
    private async Task PsychosisWhisper(KasinoShopProfile profile, decimal net)
    {
        double depth = profile.PsychosisDepth;
        double chance = WhisperStartChance + (WhisperDeepChance - WhisperStartChance) * depth;
        if (profile.IsWeeded) chance *= WeedCalm;
        chance *= 1 - (double)profile.SkinBonus(SkinBuff.Calm);
        if (_rand.NextDouble() >= chance) return;
        double roll = _rand.NextDouble();
        var lines = NextBetWhispers;
        if (depth >= 1 && roll < WhisperDarkest) lines = DarkestWhispers;
        else if (roll < WhisperStartSinister + (WhisperDeepSinister - WhisperStartSinister) * depth) lines = SinisterWhispers;
        bool? won = net > 0 ? true : net < 0 ? false : null;
        var fitting = lines.Where(l => l.Item2 == null || l.Item2 == won).ToList(); //leaves out win lines after a loss and loss lines after a win
        _ = SendPrivately(profile.ID, fitting[_rand.Next(fitting.Count)].Item1);
    }

    /// <summary>
    /// direct message that doesn't hold up the game
    /// </summary>
    private async Task SendPrivately(int kfId, string message)
    {
        try
        {
            await BotInstance.SendDirectMessageAsync(kfId, message);
        }
        catch (Exception e)
        {
            _logger.Error(e);
        }
    }

    public async Task PsychosisCheck(GamblerDbModel gambler)
    {
        if (Gambler_Profiles[gambler.User.KfId].IsPsychotic)
        {
            await AnnouncePsychosis(Gambler_Profiles[gambler.User.KfId], gambler.User.KfUsername);
        }
        else await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you are not psychotic.", autoDeleteAfter: TimeSpan.FromSeconds(10));
    }
    
    public async Task CreateProfile(GamblerDbModel gambler)
    {
        await BotInstance.SendChatMessageAsync($"Creating profile for {gambler.User.FormatUsername()}...", autoDeleteAfter: TimeSpan.FromSeconds(10));
        if (Gambler_Profiles.ContainsKey(gambler.User.KfId))
        {
            throw new Exception("Attempted to create a new profile for someone who seems to already have a profile?");
        }
        var profile = new KasinoShopProfile(gambler);
        Gambler_Profiles.Add(profile.ID, profile);
        await SaveProfiles();
        
        
    }










    
    
    
    
    
    
    
    
    
    
    
    public class KasinoShopProfile
    {
        [JsonIgnore]
        private decimal HouseEdgeModifier
        {
            get
            {
                if (IsPsychotic) //replaces the normal crack and weed effects
                    return BotInstance.BotServices.KasinoShop!.DefaultHouseEdgeModifier + (PsychosisHigh ? PsychosisStrength : -PsychosisStrength);
                decimal drugs = 0;
                if (IsCracked) drugs = 0.05m * Math.Min(CrackHighDoses, MaxCrackStack);
                else if (IsInWithdrawal) drugs = -WithdrawalStrength;
                if (IsWeeded && !IsInWithdrawal) drugs += 0.01m;

                drugs += SkinBonus(SkinBuff.WinRate);
                
                return BotInstance.BotServices.KasinoShop!.DefaultHouseEdgeModifier + drugs;
            }
        }
        /// <summary>
        /// games use this one, it needs the total bet so psychosis can react to it
        /// </summary>
        public decimal GetHouseEdgeModifier(decimal wager)
        {
            if (!IsPsychotic) return HouseEdgeModifier;
            bool high = PsychosisHigh
                ? wager <= PsychosisUsualBet * PsychosisPatience //raised too much, flip the switch on them
                : PsychosisBaited && wager <= PsychosisUsualBet * PsychosisTinyBet; //let the tiny bets win so they raise again
            return BotInstance.BotServices.KasinoShop!.DefaultHouseEdgeModifier + (high ? PsychosisStrength : -PsychosisStrength);
        }
        public int ID { get; set; }
        public int GamblerId { get; set; }
        /// <summary>
        /// formatted username
        /// </summary>
        public string name;
        /// <summary>
        /// raw balance
        /// </summary>
        [JsonInclude] private decimal CryptoBalance;
        public string Difficulty = "";
        public Dictionary<int, Asset> Assets;
        public Dictionary<int, Loan> Loans = new();
        /// <summary>
        /// //[0] is how much you've wagered against your wager requirement, [1] is the wager requirement
        /// </summary>
        public decimal[] SponsorWagerLock = new decimal[2]; 
        public int FloorNugs = 0;
        public DateTime LastSmokedCrack = DateTime.MinValue;
        public bool IsSponsored;
        public DateTime lastSponsorBonus = DateTime.MinValue;
        public decimal SponsorXp = 0; //goes up with every wager while sponsored, goes down with bad press
        public decimal SponsorXpLost = 0; //lost to bad press since their last apology tour
        public DateTime LastBadPress = DateTime.MinValue;
        [JsonIgnore] public int SponsorLevel => SponsorLevels.Count(l => SponsorXp >= l.xp);
        [JsonIgnore] public decimal SponsorBonus => SponsorLevels[SponsorLevel - 1].bonus;
        [JsonIgnore] public bool IsLoanable => DateTime.UtcNow < LoanableUntil;

        [JsonIgnore]
        public decimal OutstandingLoanBalance => Loans.Values.Where(l => l.recieverKf == ID).Sum(l => l.payoutAmount);
        public int EquippedSkinId = -1;
        public DateTime LastSkinSwap = DateTime.MinValue;
        /// <summary>
        /// null if nothing is equipped, or if they don't have the skin anymore
        /// </summary>
        [JsonIgnore] public Skin? EquippedSkin => Assets.TryGetValue(EquippedSkinId, out var asset) ? asset as Skin : null;

        /// <summary>
        /// how strong this buff is on their equipped skin, 0 if it has a different one
        /// </summary>
        public decimal SkinBonus(SkinBuff buff)
        {
            if (EquippedSkin == null || !SkinBuffs.TryGetValue(EquippedSkin.Tag, out var b)) return 0;
            if (b.buff == SkinBuff.Rigged && buff == SkinBuff.WinRate)
            {
                int day = (DateTime.UtcNow - DateTime.UnixEpoch).Days;
                return new Random(day * 7919 + ID).Next(100) < 50 ? b.amount : -b.amount; //same result all day
            }
            return b.buff == buff ? b.amount : 0;
        }
        public ShoeMarket shMarket;
        public DateTime LoanableUntil = DateTime.MinValue;
        public DateTime CrackedUntil = DateTime.MinValue;
        public DateTime WeededUntil = DateTime.MinValue;
        public int CrackHighDoses = 0;
        [JsonIgnore] public bool IsCracked => DateTime.UtcNow < CrackedUntil;
        [JsonIgnore] public bool IsInWithdrawal => !IsCracked && !IsPsychotic && CrackTolerance > 0; //until they smoke again or their tolerance is back to 0
        [JsonIgnore] public decimal WithdrawalStrength => Math.Min(MaxWithdrawal, CrackTolerance * WithdrawalPerTolerance) * (IsWeeded ? 0.5m : 1); //weed takes the edge off
        [JsonIgnore] public bool IsWeeded => DateTime.UtcNow < WeededUntil;
        public decimal KreditScore;
        public StatTracker Tracker;
        public DateTime RehabUntil = DateTime.MinValue;
        public DateTime RehabStarted = DateTime.MinValue;
        public DateTime PsychosisSince = DateTime.MinValue;
        public bool PsychosisHigh = false;
        public int PsychosisStreakLeft = 0; //bets left in the guaranteed part of the streak
        public int PsychosisFlips = 0;
        public decimal PsychosisUsualBet = 0; //only follows bets made in low streaks, so raising in a high streak doesn't raise their limit
        public decimal PsychosisPatience = 1; //how many times their usual bet the next bet can be before the switch gets flipped on them
        public int PsychosisTinyBets = 0; //tiny bets in a row during a low streak
        public bool PsychosisBaited = false; //true if the next bet wins more when it's tiny
        public DateTime LastPsychosisAnnounced = DateTime.MinValue;

        [JsonIgnore]
        public bool CanSmash => Assets.Values.Any(a => a is not Investment
        {
            investment_type: InvestmentType.Skin or InvestmentType.Stake
        });
        /// <summary>
        /// what their tolerance was right after their last dose, use CrackTolerance for what it is now
        /// </summary>
        public int SavedTolerance = 0;
        [JsonIgnore] public bool InRehab => DateTime.UtcNow < RehabUntil;
        /// <summary>
        /// finished rehab and hasn't used anything since
        /// </summary>
        [JsonIgnore] public bool HasSoberChip => RehabUntil != DateTime.MinValue && !InRehab;
        /// <summary>
        /// has their sober chip but smoked weed since rehab. EnterRehab clears WeededUntil, so it can only be later than this if they smoked after
        /// </summary>
        [JsonIgnore] public bool CaliforniaSober => HasSoberChip && WeededUntil > RehabStarted;
        [JsonIgnore] public int DaysSober => (DateTime.UtcNow - RehabStarted).Days;
        /// <summary>
        /// how many doses the crack price has gone up by. drops by 1 for every day since the last dose, or to 0 when they finish rehab
        /// </summary>
        [JsonIgnore] public int CrackTolerance => HasSoberChip ? 0 : Math.Max(0, SavedTolerance - (DateTime.UtcNow - LastSmokedCrack).Days);
        /// <summary>
        /// when psychosis goes away by itself if they don't smoke any more crack
        /// </summary>
        [JsonIgnore] public DateTime PsychosisUntil => LastSmokedCrack + TimeSpan.FromDays(SavedTolerance + PsychosisClearDays);
        [JsonIgnore] public bool IsPsychotic => PsychosisSince != DateTime.MinValue && !HasSoberChip && DateTime.UtcNow < PsychosisUntil;
        /// <summary>
        /// chance to flip out of a finished low streak, goes down the longer they're psychotic so low streaks get longer
        /// </summary>
        [JsonIgnore] public double PsychosisLowFlipChance => Math.Max(PsychosisMinLowFlipChance, PsychosisStartLowFlipChance - PsychosisLowFlipLossPerDay * (DateTime.UtcNow - PsychosisSince).TotalDays);
        /// <summary>
        /// 0 when it starts, 1 in the deepest state
        /// </summary>
        [JsonIgnore] public double PsychosisDepth => Math.Clamp((DateTime.UtcNow - PsychosisSince).TotalDays / PsychosisDeepDays, 0, 1);
        /// <summary>
        /// how far high and low move the RTP, goes up with every flip
        /// </summary>
        [JsonIgnore] public decimal PsychosisStrength => Math.Min(PsychosisMaxStrength, PsychosisStartStrength + PsychosisStrengthPerFlip * PsychosisFlips);
        /// <summary>
        /// when everything goes away by itself without rehab
        /// </summary>
        [JsonIgnore] public DateTime RecoveredAt => IsPsychotic ? PsychosisUntil : LastSmokedCrack + TimeSpan.FromDays(SavedTolerance);
        /// <summary>
        /// longer the more tolerance they have, but never longer than waiting it out
        /// </summary>
        [JsonIgnore]
        public TimeSpan RehabLength
        {
            get
            {
                var length = TimeSpan.FromDays(Math.Max(MinRehabDays, CrackTolerance * RehabDaysPerDose) + (IsPsychotic ? PsychosisRehabDays : 0));
                var waiting = RecoveredAt - DateTime.UtcNow;
                return waiting < length ? waiting : length;
            }
        }
        
        [Obsolete] [JsonConstructor] private KasinoShopProfile(){}//claude says the json thing needs this
        public KasinoShopProfile(GamblerDbModel gambler)
        {
            int gid = gambler.Id;
            int kfid  = gambler.User.KfId;
            ID = kfid;
            GamblerId = gid;
            Assets = new();
            CryptoBalance = 0;
            IsSponsored = false;
            KreditScore = 1000;
            Tracker = new StatTracker(gid, kfid);
            name = gambler.User.FormatUsername();
            shMarket = new ShoeMarket(gambler);

        }

        /// <summary>
        /// Allows the user to recieve loans
        /// </summary>
        public async Task Beg(UserDbModel user)
        {
            if (IsLoanable)
            {
                await BotInstance.SendChatMessageAsync(
                    $"{user.FormatUsername()}(ID: {user.KfId}) is really begging for a loan dewd. They can probably be trusted with up to {await KreditScore.FormatKasinoCurrencyAsync()} in krypto and will pay you back ASAP frfr.",
                    autoDeleteAfter: TimeSpan.FromSeconds(30));
                return;
            }
            LoanableUntil = DateTime.UtcNow + BegDuration;
            await BotInstance.SendChatMessageAsync($"{user.FormatUsername()}(ID: {user.KfId}) is begging for a loan dewd. They can probably be trusted with up to {await KreditScore.FormatKasinoCurrencyAsync()} in krypto and will pay you back ASAP frfr.", autoDeleteAfter: BegDuration);
        }
        public void StopBegging(){
            LoanableUntil = DateTime.MinValue;
        }
        
        public bool SponsorBonusDue()
        {
            if (DateTime.UtcNow - lastSponsorBonus < TimeSpan.FromDays(1)) return false;
            return true;
        }

        /// <summary>
        /// returns the players most expensive asset
        /// </summary>
        /// <returns></returns>
        public Asset? MostExpensiveAsset()
        {
            Asset returnVal = null;
            foreach (var asset in Assets.Values)
            {
                if (returnVal == null) returnVal = asset;
                else if (asset.GetCurrentValue() > returnVal.GetCurrentValue())
                {
                    returnVal = asset;
                }
            }
            return returnVal;
        }
        public void ProcessSponsorBonus(decimal amount)
        {
            Tracker.AddDeposit(amount);
        }
        /// <summary>
        /// modifies the users raw balance
        /// </summary>
        /// <param name="amount">+ amount whatever you are modifying the balance by</param>
        public void ModifyBalance(decimal amount)
        {
            CryptoBalance += amount;
        }
        public async Task<string> FormatBalanceAsync()
        {
            var netBalance = CryptoBalance - OutstandingLoanBalance;
            string str = OutstandingLoanBalance > 0 ? $"| Net Balance: {await netBalance.FormatKasinoCurrencyAsync()}":"";
            return $"Balance: {await CryptoBalance.FormatKasinoCurrencyAsync()}{str}";
        }
        /// <summary>
        /// [0] is your raw balance, [1] is your current balance minus your outstanding loans
        /// </summary>
        public decimal[] Balance()
        {
            return [CryptoBalance, CryptoBalance - OutstandingLoanBalance];
        }
        
        /// <summary>
        /// 
        /// </summary>
        /// <returns>true if became psychotic, false if not psychotic</returns>
        public bool SmokeCrack() //claude replacement
        {
            var now = DateTime.UtcNow;
            bool stacking = IsCracked;
            bool wasPsychotic = IsPsychotic;
            if (!wasPsychotic) PsychosisSince = DateTime.MinValue; //it wore off, so this dose shouldn't bring the old one back
            SavedTolerance = CrackTolerance + 1; //has to be before LastSmokedCrack changes
            CrackHighDoses = stacking ? CrackHighDoses + 1 : 1;
            CrackedUntil = (stacking ? CrackedUntil : now) + TimeSpan.FromMinutes(2);
            LastSmokedCrack = now;

            if (wasPsychotic) return false;
            if (_rand.NextDouble() >= (SavedTolerance - PsychosisSafeTolerance) * PsychosisChancePerDose) return false;
            PsychosisSince = now;
            PsychosisFlips = 0;
            PsychosisUsualBet = 0;
            PsychosisBaited = false;
            StartPsychosisStreak(false);
            return true;
        }
        
        /// <summary>
        /// runs after every wager, counts down the streak and might flip them once it's done
        /// </summary>
        /// <returns>true if it just flipped</returns>
        public bool RollPsychosis(decimal wager)
        {
            if (!IsPsychotic) return false;
            bool flipped = false;
            if (!PsychosisHigh)
            {
                PsychosisTinyBets = wager <= PsychosisUsualBet * PsychosisTinyBet ? PsychosisTinyBets + 1 : 0; //raising ends the bait
                PsychosisUsualBet += (wager - PsychosisUsualBet) * PsychosisUsualBetSpeed;
            }
            PsychosisStreakLeft--;
            //no flips during the guaranteed part of the streak
            if (PsychosisStreakLeft <= 0 && _rand.NextDouble() < (PsychosisHigh ? PsychosisHighFlipChance : PsychosisLowFlipChance))
            {
                PsychosisFlips++;
                StartPsychosisStreak(!PsychosisHigh);
                flipped = true;
            }
            //secretly decides how the next bet will be treated
            PsychosisPatience = (decimal)(PsychosisMinPatience + _rand.NextDouble() * (PsychosisMaxPatience - PsychosisMinPatience));
            PsychosisBaited = _rand.NextDouble() < Math.Min(PsychosisMaxBait, PsychosisTinyBets * PsychosisBaitPerBet);
            return flipped;
        }

        private void StartPsychosisStreak(bool high)
        {
            PsychosisHigh = high;
            PsychosisStreakLeft = high ? _rand.Next(3, 6) + (int)SkinBonus(SkinBuff.HighStreak) : _rand.Next(3, 11); //the second number is never picked, so 3-5 and 3-10
            PsychosisTinyBets = 0;
        }

        public void EnterRehab()
        {
            RehabUntil = DateTime.UtcNow + RehabLength; //has to be first, it depends on their tolerance
            RehabStarted = DateTime.UtcNow;
            CrackHighDoses = 0;
            CrackedUntil = DateTime.MinValue;
            PsychosisSince = DateTime.MinValue; //cleared right away, but has to be after RehabLength because being psychotic makes the stay longer
            WeededUntil = DateTime.MinValue;
        }
        
        public void LoseSoberChip()
        {
            SavedTolerance = 0;
            PsychosisSince = DateTime.MinValue;
            RehabUntil = DateTime.MinValue;
        }
        public void SmokeWeed(TimeSpan buffLength)
        {
            WeededUntil = (IsWeeded ? WeededUntil : DateTime.UtcNow) + buffLength * (double)(1 + SkinBonus(SkinBuff.WeedLength));
        }

        public async Task<bool> Smash(GamblerDbModel gambler)
        {
            List<int> smashableAssetIds = new();
            bool smashableAssets = false;
            foreach (var key in Assets.Keys)
            {
                if (Assets[key] is Smashable smash)
                {
                    smashableAssetIds.Add(key);
                    smashableAssets = true;
                }
            }
            if (!smashableAssets)
            {
                //check if they have any physical assets in their possesion, shoes, gold, silver, house, car, small chance to damage one of those instead
                List<int> physicalAssetIds = new();
                foreach (var key in Assets.Keys)
                {
                    if (Assets[key] is Investment inv)
                    {
                        if (inv.investment_type != InvestmentType.Stake && inv.investment_type != InvestmentType.Skin)
                        {
                            physicalAssetIds.Add(key);
                        }
                    }
                    else if (Assets[key] is Shoe shoe)
                    {
                        physicalAssetIds.Add(key);
                    }
                    else if (Assets[key] is Car car)
                    {
                        physicalAssetIds.Add(key);
                    }
                }

                int num = Money.GetRandomNumber(gambler, 0, 100);
                if (physicalAssetIds.Count == 0)
                {
                    await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you don't have anything to smash.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                    return false;
                }
                
                //now "smash" one of the assets
                num = Money.GetRandomNumber(gambler, 0, physicalAssetIds.Count-1);
                var assetId = physicalAssetIds[num];
                if (Assets[assetId] is Shoe sh)
                {
                    sh.Smash();
                }
                else if (Assets[assetId] is Car car)
                {
                    car.Smash();
                }
                else if (Assets[assetId] is Investment inv)
                {
                    inv.Smash();
                }
                await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you smashed {Assets[assetId]}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                if (Assets[assetId].GetCurrentValue() <= 0)
                {
                    await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, {Assets[assetId]} is worthless now so you throw it away.", autoDeleteAfter:TimeSpan.FromSeconds(10));
                    Assets.Remove(assetId);
                }
                foreach (var lKey in Loans.Keys)
                {
                    Loans[lKey].ProcessSmash(ID, BotInstance);
                }
                
                return true;
            }
            foreach (var id in smashableAssetIds)
            {
                ((Smashable)Assets[id]).Smash();
                await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, you smashed {Assets[id]}.");
                if (Assets[id].GetCurrentValue() <= 0)
                {
                    await BotInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, {Assets[id]} is worthless now so you throw it away.", autoDeleteAfter:TimeSpan.FromSeconds(10));
                    Assets.Remove(id);
                }

                await Task.Delay(TimeSpan.FromSeconds(1));
                if (Money.GetRandomNumber(gambler, 0, 100) < 50) break;
            }

            foreach (var lKey in Loans.Keys)
            {
                Loans[lKey].ProcessSmash(ID, BotInstance);
            }

            return true;
        }
        public void Withdraw(decimal amount)
        {
            CryptoBalance += amount;
            Tracker.AddWithdrawal(amount);
        }

        public void Deposit(decimal amount)
        {
            CryptoBalance -= amount;
            Tracker.AddDeposit(amount);
        }
        
        
        

        
        
        
        
        
        
        public class StatTracker
        {
            public int GamblerId;
            public int KfId;
            public decimal totalDeposited = 0;
            public decimal totalWithdrawn = 0;
            public decimal totalLossBack = 0;
            /// <summary>
            /// 0 is total wagered, 1 is net profit of all wagers
            /// </summary>
            public Dictionary<WagerGame, decimal[]> totalWageredByGame; 

            [Obsolete] [JsonConstructor] private StatTracker(){}

            public StatTracker(int gid, int kfid)
            {
                GamblerId = gid;
                KfId = kfid;
                totalWageredByGame = new Dictionary<WagerGame, decimal[]>();
                foreach (var game in Enum.GetValues<WagerGame>())
                {
                    totalWageredByGame.Add(game, new decimal[] {0, 0});
                }
            }
            
            public void AddNewGameToTracker(WagerGame game)
            {
                totalWageredByGame.Add(game, new decimal[] {0, 0});
            }

            public void AddWager(WagerGame game, decimal amount, decimal net)
            {
                if (!totalWageredByGame.ContainsKey(game)) AddNewGameToTracker(game);
                totalWageredByGame[game][0] += amount;
                totalWageredByGame[game][1] += net;
            }

            public void AddDeposit(decimal amount)
            {
                totalDeposited += amount;
            }
            public void AddWithdrawal(decimal amount)
            {
                totalWithdrawn += amount;
            }

            public void AddLossback(decimal amount)
            {
                totalLossBack += amount;
            }

            
            public string GetRtp(GamblerDbModel g)
            {
                decimal totalWagered = 0;
                decimal totalWinnings = 0;
                foreach (var wagered in totalWageredByGame.Values)
                {
                    totalWagered += wagered[0];
                    totalWinnings += wagered[1];
                }

                var gambler = g;
                if (totalWagered == 0) return $"{gambler.User.FormatUsername()}, you haven't wagered anything yet.";
                decimal RTP = (totalWagered + totalWinnings) / totalWagered;
                string returnVal = $"{gambler.User.FormatUsername()}[br]" +
                                   $"Global RTP: {RTP * 100:N2}%[br]";
                foreach (var game in totalWageredByGame.Keys)
                {
                    if (totalWageredByGame[game][0] > 0) returnVal += $"{game} RTP: {((totalWageredByGame[game][1] + totalWageredByGame[game][0]) / totalWageredByGame[game][0]) * 100:N2}%[br]";
                }

                return returnVal;
            }
        }
        
    }
    
    [JsonDerivedType(typeof(Investment), "investment")]
    [JsonDerivedType(typeof(Shoe), "shoe")]
    [JsonDerivedType(typeof(Skin), "skin")]
    [JsonDerivedType(typeof(Smashable), "smashable")]
    [JsonDerivedType(typeof(Car), "car")]
    public abstract class Asset
    {
        public decimal originalValue;
        public string name;
        public AssetType type;
        public DateTime acquired;
        public List<AssetValueChangeReport> ValueChangeReports;
        public int Id;
        
        public abstract decimal GetCurrentValue();

        [Obsolete] public abstract override string ToString();
    }

    public class AssetValueChangeReport
    {
        [JsonInclude] private decimal valueChangeAmount;
        [JsonInclude] private decimal valueChangePcnt;
        public DateTime time;
        
        public AssetValueChangeReport(decimal valueChangeAmount, decimal valueChangePcnt, DateTime time)
        {
            this.valueChangeAmount = valueChangeAmount;
            this.valueChangePcnt = valueChangePcnt;
            this.time = time;
        }

        public override string ToString()
        {
            string symbol = valueChangeAmount >= 0 ? AssetValueIncreaseIndicator[true] : AssetValueIncreaseIndicator[false];
            string color = valueChangeAmount >= 0 ? AssetValueIncreaseColor[true] : AssetValueIncreaseColor[false];
            string timeString = DateTime.UtcNow - time > TimeSpan.FromDays(7) ? time.ToString("g") : time.ToString("f");
            return $"{symbol}[color={color}]${valueChangeAmount:N2} KKK({valueChangePcnt:N2}%)[/color] {timeString}";
        }
    }

    public class Loan
    {
        public decimal amount;
        public decimal payoutAmount;
        
        public int payableToGambler; //gambler id
        public int payableToKf;//kfid
        
        public int recieverGambler;
        public int recieverKf;
        public int Id;
        public string payableTo;
        [JsonConstructor] private Loan(){}
        public Loan(decimal amount, int payableToGambler, int payableToKf, int recieverGambler, int recieverKf, int Id, UserDbModel payableTo)
        {
            this.amount = amount;
            payoutAmount = amount * 1.5m;
            this.payableToGambler = payableToGambler;
            this.payableToKf = payableToKf;
            this.recieverGambler = recieverGambler;
            this.recieverKf = recieverKf;
            this.Id = Id;
            this.payableTo = payableTo.FormatUsername();
        }

        public async Task<string> ToStringAsync(int kfId)
        {
            var owed = await payoutAmount.FormatKasinoCurrencyAsync();
            if (kfId == payableToKf) //if the person calling the command (ex !list loans) is the one who is owed
            {
                var profiles = BotInstance.BotServices.KasinoShop!.Gambler_Profiles;
                var borrower = profiles.TryGetValue(recieverKf, out var p) ? p.name : recieverKf.ToString();
                return $"is owed {owed} by {borrower}({recieverKf})";
            }

            return $"owes {payableTo}({payableToKf}) {owed}";
        }

        public void ProcessSmash(int smasherId, ChatBot instance)
        {
            if (smasherId == recieverKf)
            {
                if (payoutAmount > amount)
                {
                    payoutAmount = amount;
                    instance.BotServices.KasinoShop!.Gambler_Profiles[recieverKf].Loans[Id].payoutAmount = amount;
                    instance.BotServices.KasinoShop!.Gambler_Profiles[payableToKf].Loans[Id].payoutAmount = amount;
                }
                else
                {
                    instance.BotServices.KasinoShop!.Gambler_Profiles[recieverKf].Loans[Id].payoutAmount *= .9m;
                    instance.BotServices.KasinoShop!.Gambler_Profiles[payableToKf].Loans[Id].payoutAmount *= .9m;
                }
            }
        }
        
        [Obsolete("Don't use base ToString, use await ToStringAsync(int kfId) instead", true)]
        public override string ToString()
        {
            return "Generated incorrect string for loan. Screenshot and send to Alogindtractor2";
        }
    }

        
    ///<summary>
    ///Investment - type of asset, also base for all the investment types - gold silver stake house and skin
    ///<param name="interestRange">Range of possible interest outcomes of each investment</param>
    /// </summary>    
    public class Investment : Asset //gold, silver, stake, or house
    {
        [JsonInclude] private decimal _currentValue;
        public InvestmentType investment_type;
        [JsonInclude] private DateTime _lastInterestCalculation = DateTime.UtcNow;
        public decimal[] interestRange;
        [JsonInclude] private DateTime _lastTaxDayCalculated = DateTime.UtcNow;
        /// <summary>
        /// for houses only
        /// </summary>
        public decimal taxesOwed = 0;
        /// <summary>
        /// for houses only, true if the house will be taken due to unpaid property tax. checked once per day in runtaxcollection so if you check it in time you have a chance to pay it down
        /// </summary>
        public bool inForclosure = false;
        //[Obsolete("Dont use base constructor", true)]
        [Obsolete][JsonConstructor] public Investment(){}
        public Investment(int id, decimal value, decimal[] range, InvestmentType type, string name)
        {
             originalValue = value;
             _currentValue = value;
             investment_type = type;
             interestRange = range;
             Id = id;
             this.type = AssetType.Investment;
             this.name = name;
             acquired = DateTime.UtcNow;
             ValueChangeReports = new();
             ValueChangeReports.Add(new AssetValueChangeReport(0, 0, DateTime.UtcNow));
        }
        /// <summary>
        /// Used to fetch the value of an investment. Value is private intentionally, using this means interest only needs to be processed when items are viewed
        /// </summary>
        /// <returns>Current value of the investment after interest processing</returns>
        public override decimal GetCurrentValue()
        {
            if (DateTime.UtcNow - _lastTaxDayCalculated > TimeSpan.FromDays(30.4167) && investment_type == InvestmentType.House)
            {
                taxesOwed += _currentValue * 0.05m;
                _lastTaxDayCalculated += TimeSpan.FromDays(30.4167);
            }
            int days = (DateTime.UtcNow - _lastInterestCalculation).Days;
            for (int i = 0; i < days; i++)
            {
                double range = (double)(interestRange[1] - interestRange[0]);
                double random = _rand.NextDouble() * range + (double)interestRange[0];
                var oldValue = _currentValue;
                _currentValue *= (decimal)(1 + random);
                _lastInterestCalculation = _lastInterestCalculation.AddDays(1);
                ValueChangeReports.Add(new AssetValueChangeReport(_currentValue - oldValue, (decimal)random * 100, _lastInterestCalculation));
            }
            //house is getting foreclosed, this is checked once per day
            inForclosure = investment_type == InvestmentType.House && taxesOwed > _currentValue * 0.25m;
            if (ValueChangeReports.Count > 30)
            {
                ValueChangeReports.RemoveRange(0, ValueChangeReports.Count - 30);
            }
            return _currentValue;
        }
        public override string ToString()
        {
            string ret = $"{type} {investment_type}: {name}(ID: {Id}) worth {GetCurrentValue():N2} {ValueChangeReports[^1]}";
            if (taxesOwed > 0) ret += $"[br] you have an unpaid tax bill of ${taxesOwed:N2} KKK.";
            if (taxesOwed > _currentValue * 0.15m)
                ret += $" The kasino will foreclose your house if you do not pay your property tax bill.";
            return ret;
        }
        /// <summary>
        /// Use only for stakes
        /// </summary>
        /// <param name="amount">amount to sell</param>
        /// <exception cref="Exception">use only for stakes</exception>
        public void StakePartialSale(decimal amount)
        {
            if (this.investment_type != InvestmentType.Stake) throw new Exception("attempted to partially sell something other than a stake");
            var oldval = _currentValue;
            _currentValue -= amount;
            ValueChangeReports.Add(new AssetValueChangeReport(-amount, -(amount/oldval)*100, DateTime.UtcNow));
        }

        public void Smash()
        {
            if (investment_type == InvestmentType.Stake || investment_type == InvestmentType.Skin) throw new Exception("attempted to smash a stake or skin");
            var oldval = _currentValue;
            decimal num = 1.0m;
            switch (investment_type)
            {
                case InvestmentType.House:                         num *= 25.0m; break;
                case InvestmentType.Gold or InvestmentType.Silver: num *= 20.0m; break;
                case InvestmentType.Shoes:                         num *= 4.0m;  break;
            }
            if (_currentValue > originalValue)
            {
                _currentValue -= originalValue / num;
            }
            else
            {
                _currentValue -= _currentValue / num;
            }
            if (_currentValue < 0) _currentValue = 0;
            ValueChangeReports.Add(new AssetValueChangeReport(_currentValue - oldval, (_currentValue - oldval) / oldval * 100, DateTime.UtcNow));
        }
    }

    public class Shoe : Investment
    {
        public ShoeBrand brand;
        [Obsolete] [JsonConstructor] private Shoe() {}

        public Shoe(int id, decimal value, ShoeBrand brand) : base(id, value, ShoeAprRange, InvestmentType.Shoes, $"{brand} shoes")
        {
            this.brand = brand;
        }
    }

    public class Skin : Investment
    {
        [JsonInclude] private string _objName;
        [JsonInclude] private string _tag;
        [JsonInclude] private string _color;
        [JsonInclude] private string _emoji;
        [JsonIgnore] public string Tag => _tag;
        [Obsolete] [JsonConstructor] private Skin() {}
        public Skin(int id, decimal value, string obj, string tag, string color, string emoji) : base(id, value, CsSkinAprRange, InvestmentType.Skin, $"[color={color}][b][{emoji}{tag}]{obj}[/b][/color]")
        {
            _objName = obj;
            _tag = tag;
            _color = color;
            _emoji = emoji;
            
        }
        
        //use same getCurrentValue as investment
        
        public override string ToString()
        {
            return $"{name} (ID: {Id}) worth ${GetCurrentValue():N2} KKK | {ValueChangeReports[^1]}";
        }
        
        /// <summary>
        /// what this skin does when it's equipped, empty if it does nothing
        /// </summary>
        public string BuffText()
        {
            if (!SkinBuffs.TryGetValue(_tag, out var b)) return "";
            string pcnt = $"{b.amount * 100:0.##}%";
            return b.buff switch
            {
                SkinBuff.WinRate => $"+{pcnt} win rate",
                SkinBuff.Rigged => $"win rate goes up or down {pcnt} every day",
                SkinBuff.SaleFee => $"{pcnt} lower sale fees",
                SkinBuff.CrackPrice => $"crack costs {pcnt} less",
                SkinBuff.WeedLength => $"weed lasts {pcnt} longer",
                SkinBuff.WorkPay => $"work pays {pcnt} more",
                SkinBuff.SponsorXp => $"+{pcnt} sponsor XP",
                SkinBuff.BadPress => $"bad press costs {pcnt} less XP",
                SkinBuff.RehabPrice => $"rehab costs {pcnt} less",
                SkinBuff.HighStreak => $"psychosis high streaks last {b.amount:0} bet longer",
                SkinBuff.Calm => $"{pcnt} fewer whispers, quotes and smashes during psychosis",
                SkinBuff.RelapsePrice => $"relapsing in rehab costs {pcnt} less",
                _ => ""
            };
        }
    }

    public class Smashable : Asset // computer equipment
    {
        public bool isSmashed = false;
        public decimal currentValue;
        [Obsolete] [JsonConstructor] private Smashable() {}
        public Smashable(int id, decimal value, SmashableType type)
        {
            Id = id;
            originalValue = value;
            currentValue = value;
            this.type = AssetType.Smashable;
            this.name = $"{type}";
            acquired = DateTime.UtcNow;
            ValueChangeReports = new();
            ValueChangeReports.Add(new AssetValueChangeReport(0,0,DateTime.UtcNow));
        }

        public override decimal GetCurrentValue()
        {
            if (ValueChangeReports.Count > 30)
            {
                ValueChangeReports.RemoveRange(0, ValueChangeReports.Count - 30);
            }
            return currentValue;
        }
        
        public void Smash()
        {
            if (!isSmashed) name = $"Smashed {name}";
            isSmashed = true;
            currentValue -= originalValue / 2;
            ValueChangeReports.Add(new AssetValueChangeReport(-originalValue/2, -50m, DateTime.UtcNow));
        }
        
        public override string ToString()
        {
            return $"{name}(ID: {Id}) worth ${GetCurrentValue():N2} KKK {ValueChangeReports[^1]}";
        }
    }


    public class Car : Asset
    {
        [JsonInclude] private decimal _currentValue;
        public new AssetType type = AssetType.Car;
        public Cars car_type;
        public decimal job_value;
        public DateTime last_worked;
        public bool is_at_work = false;

        [Obsolete]
        [JsonConstructor]
        private Car()
        {
        }

        public Car(Cars type)
        {
            acquired = DateTime.UtcNow;
            last_worked = DateTime.MinValue;
            car_type = type;
            _currentValue = CarPrices[type];
            originalValue = _currentValue;
            job_value = CarPrices[type] / 10;
            name = type.ToString();
            ValueChangeReports = new();
        }

        public override decimal GetCurrentValue()
        {
            if (ValueChangeReports.Count > 30)
            {
                ValueChangeReports.RemoveRange(0, ValueChangeReports.Count - 30);
            }

            return _currentValue;
        }

        /// <summary>
        /// sets the cars id since it doesn't get one from the constructor like other assets
        /// </summary>
        public void
            SetId(GamblerDbModel gambler) //sets the id of the car to a unique number when you buy it so you can interact with it later 
        {
            Id = GenerateRandomId(gambler);
        }

        public void StartShift()
        {
            is_at_work = true;
            last_worked = DateTime.UtcNow;
        }

        [JsonIgnore] public double WreckChance => CarWreckChance + CarWreckChanceFromWear * (double)(1 - Math.Clamp(_currentValue / originalValue, 0, 1)); 

        public void FinishShift()
        {
            is_at_work = false;
            decimal oldVal = _currentValue;
            _currentValue -= job_value / 5;
            ValueChangeReports.Add(new AssetValueChangeReport(-job_value / 5, (_currentValue - oldVal) / oldVal * 100, DateTime.UtcNow));
        }
        
        public void Smash() //car can be damaged as a result of smashing but not destroyed
        {
            var oldval = _currentValue;
            _currentValue -= _currentValue / 4;
            ValueChangeReports.Add(new AssetValueChangeReport(_currentValue - oldval, (_currentValue - oldval) / oldval * 100, DateTime.UtcNow));
        }
        
        public override string ToString()
        {
            return $"{(Id == 0 ? "" : $"(ID: {Id}) ")}{type} {name} worth ${GetCurrentValue():N2} KKK";
        }
        
    }

    
    //KasinoShop.[]Market - used to generate a list of items for you to buy when you interact with the shop. takes your shop profiles current state into account
    //for example if you have a car, you can take meth queen home with you and buy meth
    //markets get new options every day except drug market which stays the same outside of prices
    

    public class ShoeMarket
    {
        [JsonInclude] private List<Shoe> _shoes = new();
        [JsonInclude] private DateTime _opened = DateTime.UtcNow;
        [Obsolete]  [JsonConstructor] private ShoeMarket() {}
        public ShoeMarket(GamblerDbModel gambler)
        {
            var shoePrices = KasinoShop.ShoePrices(gambler);
            foreach (var shoeType in shoePrices.Keys)
            {
                _shoes.Add(new Shoe(GenerateRandomId(gambler), shoePrices[shoeType], shoeType));
            }
        }

        public bool Old()
        {
            if (DateTime.UtcNow - _opened > TimeSpan.FromDays(1)) return true;
            return false;
        }
        
        public List<Shoe> GetShoes(GamblerDbModel gambler)
        {
            if (Old())
            {
                var shoePrices = KasinoShop.ShoePrices(gambler);
                _shoes.Clear();
                _opened = DateTime.UtcNow;
                foreach (var shoeType in shoePrices.Keys)
                {
                    _shoes.Add(new Shoe(GenerateRandomId(gambler), shoePrices[shoeType], shoeType));
                }
            }

            return _shoes;
        }

        public void SellsShoeTo(GamblerDbModel gambler, int index)
        {
            var brand = _shoes[index].brand;
            _shoes[index] = new Shoe(GenerateRandomId(gambler), KasinoShop.ShoePrices(gambler)[brand], brand);
        }
    }
    
    
    //REHAB
    public static readonly double RehabDaysPerDose = 0.5;
    public static readonly double MinRehabDays = 1;
    public static readonly double PsychosisRehabDays = 2;
    public static readonly decimal RehabNetWorthPrice = 0.25m;
    public static readonly decimal MinRehabPrice = 25000;
    public static readonly bool AllowRelapse = true; //false means there is no way to get drugs in rehab
    public static readonly decimal RelapsePriceMultiplier = 5;
    //PSYCHOSIS
    public static readonly TimeSpan PsychosisAnnounceEvery = TimeSpan.FromDays(1);
    public static readonly double PsychosisBigLossSmashChance = 0.5;
    public static readonly double PsychosisSmashChance = 0.05;
    public static readonly int PsychosisSafeTolerance = 5; //can't become psychotic at or below this
    public static readonly double PsychosisChancePerDose = 0.1; //for every dose of tolerance above that
    public static readonly double PsychosisClearDays = 7; //added to their tolerance, so 10 doses = 17 days without crack
    public static readonly decimal PsychosisStartStrength = 0.5m; //high is +50% RTP and low is -50% at first
    public static readonly decimal PsychosisStrengthPerFlip = 0.15m;
    public static readonly decimal PsychosisMaxStrength = 0.95m;
    public static readonly double PsychosisHighFlipChance = 0.5; //after every bet once a high streak is done
    public static readonly double PsychosisStartLowFlipChance = 0.5; //after every bet once a low streak is done
    public static readonly double PsychosisLowFlipLossPerDay = 0.05; //makes low streaks longer the longer they're psychotic
    public static readonly double PsychosisMinLowFlipChance = 0.05;
    public static readonly double PsychosisFlipQuoteChance = 0.25; //chance of a quote when they flip
    public static readonly double PsychosisLossQuoteChance = 0.05; //chance of a quote on any other losing bet
    public static readonly decimal PsychosisUsualBetSpeed = 0.2m; //how fast their usual bet follows what they're betting now
    //psychosis patience and bait is designed to stop people from detecting a pattern in psychosis and farming it for more money, psychosis is meant to be the natural cap to the money making with crack, so the user should eventually have to sell their assets to keep smoking crack, go to rehab, etc
    public static readonly double PsychosisMinPatience = 0.5;
    public static readonly double PsychosisMaxPatience = 5.0;

    public static readonly decimal PsychosisTinyBet = 0.5m;  //when the user decreases their bet by 50% or more

    
    public static readonly double PsychosisBaitPerBet = 0.15;
    public static readonly double PsychosisMaxBait = 0.75;
    
    //whispers
    public static readonly double PsychosisDeepDays = 3; //how long until they're in the deepest state
    public static readonly double WhisperStartChance = 0.03; //chance after every bet at first
    public static readonly double WhisperDeepChance = 0.15; //chance after every bet in the deepest state
    public static readonly double WhisperStartSinister = 0.1; //how many of the whispers are sinister at first
    public static readonly double WhisperDeepSinister = 0.5;
    public static readonly double WhisperDarkest = 0.4; //how many are the darkest ones, only in the deepest state
    
    //if the statement should only come after a win, true, if only after a loss, false, if good anytime, null
    private static readonly List<(string, bool?)> NextBetWhispers = new()
    {
        ("It paid a small one so you'd stay low. Don't.", true),
        ("The next one will squirt.", null),
        ("Its about to dud out.", true),
        ("This next one is the one, you can feel it.", null),
        ("Its warming up, don't stop now.", null),
        ("Its gone cold, walk away from this one.", false),
        ("Two more duds, then it pays.", null),
        ("You can feel the lag, it's loading the loss.", false),
        ("It always hits right after you lower your bet.", true),
        ("That last one was a tease, the next one is real.", null),
        ("Raise it, its ready.", null),
        ("It let you win so the next 3 can take it all back.", true),
        ("Your grandaddy said to never quit on a heater.", true),
        ("Same bet, it likes when you stop thinking.", null),
        ("Just one more.", null),
        ("Just one more win.", null), 
        ("It's still warm.", true),
        ("That was a test. Double up or it goes cold.", true),
        ("One raise. Then you can go back down. It just needs to see it.", null),
    };
    private static readonly List<(string, bool?)> SinisterWhispers = new()
    {
        ("It's like a switch has been flipped.", false),
        ("They're sitting back and laughing at you.", false),
        ("Don't turn around. They're watching.", null),
        ("They can see when you raise your bet.", null),
        ("They can see your mouse movements.", null),
        ("They can tell when you hesitate.", null),
        ("They can tell when you change your bet.", null),
        ("They can hear your breathing patterns change.", null),
        ("Did you hear that?", null),
        ("They already know your pattern.", null),
        ("They only let you win that one so you would stay.", true),
        ("Everyone in the chat knows except you.", null),
    };
    private static readonly List<(string, bool?)> DarkestWhispers = new()
    {
        ("Just bet it all, it doesn't matter anyways. you know what will happen.", null),
        ("You were never going to win. They decided that before you sat down.", null),
        ("They stopped watching a long time ago. They already know how this ends.", null),
        ("You want to fucking... dewd", null),
        ("They always have something to say when you lose.", false),
        ("They let you win just enough to think you have a shot.", true),
        ("You can stop whenever you want. You've said that before.", null),
        ("That win isn't yours. They gave it to you so you'd have something to lose.", true),
        ("They're whispering about you in the chat. How you always lose it all.", false),
    };
    //INVESTMENTS
    //CASES
    public static readonly decimal CasePrice = 250_000;
    public static readonly (double chance, decimal worth)[] CaseOdds = //worth is compared to the price of the case, chances have to add up to 1
    [
        (0.57, 0.2m),
        (0.26, 0.6m),
        (0.12, 1.5m),
        (0.036, 4m),
        (0.009, 12m),
        (0.0035, 24m),
        (0.0015, 40m)
    ];
    public static readonly int CaseVariety = 40; //how many different tag and emoji combos each result can be
    //SKINS
    public static readonly TimeSpan SkinSwapCooldown = TimeSpan.FromHours(24);
    /// <summary>
    /// only works while the skin is equipped. 0.1 is 10%, except HighStreak which is a number of bets
    /// </summary>
    public static readonly Dictionary<string, (SkinBuff buff, decimal amount)> SkinBuffs = new()
    {
        {"SNEED", (SkinBuff.WinRate, 0.005m)},
        {"9", (SkinBuff.WinRate, 0.004m)},
        {"R", (SkinBuff.WinRate, 0.003m)},
        {"5", (SkinBuff.WinRate, 0.002m)},
        {"RIGGED", (SkinBuff.Rigged, 0.01m)},
        {"SCAM", (SkinBuff.SaleFee, 0.5m)},
        {"SCAMMER", (SkinBuff.SaleFee, 0.4m)},
        {"GREEDY", (SkinBuff.SaleFee, 0.1m)},
        {"666", (SkinBuff.HighStreak, 1)},
        {"CRACK", (SkinBuff.CrackPrice, 0.2m)},
        {"TRAPPER", (SkinBuff.CrackPrice, 0.05m)},
        {"WEED", (SkinBuff.WeedLength, 0.5m)},
        {"METH", (SkinBuff.WorkPay, 0.15m)},
        {"COFFEE", (SkinBuff.WorkPay, 0.1m)},
        {"BOSSMAN", (SkinBuff.WorkPay, 0.02m)},
        {"EEEEEEEEEE", (SkinBuff.BadPress, 0.5m)},
        {"GOOBR", (SkinBuff.BadPress, 0.25m)},
        {"FATGO", (SkinBuff.RehabPrice, 0.2m)},
        {"KKK", (SkinBuff.SponsorXp, 0.2m)},
        {"KASINO", (SkinBuff.SponsorXp, 0.2m)},
        {"MR.CHRISTMAS", (SkinBuff.RelapsePrice, 0.5m)},
        {"CHRISTMAS", (SkinBuff.RelapsePrice, 0.25m)},
        {"DEPAKOTE", (SkinBuff.Calm, 0.25m)},
    };
    public static readonly decimal CrackPrice = 10000m;
    public static readonly int MaxCrackStack = 2;
    public static readonly decimal WithdrawalPerTolerance = 0.03m; //win rate lost for every point of tolerance when they aren't high
    public static readonly decimal MaxWithdrawal = 0.3m;
    public static readonly (decimal xp, decimal bonus)[] SponsorLevels = //1 xp for every 1 KKK wagered while sponsored
    [
        (0, 1_000),
        (25_000, 2_000),
        (100_000, 4_000),
        (500_000, 8_000),
        (2_500_000, 15_000),
        (25_000_000, 25_000)
    ];
    public static readonly decimal BadPressXpLoss = 0.1m; //share of their xp a psychosis quote costs them
    public static readonly TimeSpan BadPressCooldown = TimeSpan.FromHours(1); //so one bad session doesn't wipe out everything
    public static readonly decimal ApologyTourXpShare = 0.5m; //share of the xp lost to bad press they get back for finishing rehab
    //CARS
    public static readonly double CarWreckChance = 0.02; //chance to wreck a brand new car every shift
    public static readonly double CarWreckChanceFromWear = 0.23; //added as the car wears out, so a car worth almost nothing has a 25% chance
    public static readonly double CarWreckChanceOnCrack = 0.25; //added if they smoked crack during the shift
    public static readonly TimeSpan BegDuration = TimeSpan.FromMinutes(5);
    public static readonly decimal WeedPricePerHour = 250m;
    public static readonly double WeedMaxHours = 4;
    public static readonly double WeedCalm = 0.5;
    public static readonly TimeSpan WeedNugLength = TimeSpan.FromMinutes(6);
    public static readonly decimal CsSkinMinBaseValue = 1000;
    public static readonly decimal[] ShoeAprRange = { -0.05m, 0.05m };
    public static readonly decimal[] CsSkinAprRange = { -0.25m, 0.25m };
    public static decimal HomeApr = 0.1m;

    /// <summary>
    /// rolls how much the skin is worth first, then picks a random tag and emoji that add up to about that much
    /// </summary>
    public static Skin GenerateCaseSkin(GamblerDbModel gambler)
    {
        double roll = Money.GetRandomDouble(gambler);
        decimal target = CasePrice * CaseOdds[0].worth;
        foreach (var odds in CaseOdds)
        {
            target = CasePrice * odds.worth;
            roll -= odds.chance;
            if (roll < 0) break;
        }
        target *= 0.75m + 0.5m * (decimal)Money.GetRandomDouble(gambler); //up to 25% more or less, so every tag can show up
        var closest = CsSkinTags
            .SelectMany(t => CsSkinEmotes, (t, e) => (tag: t.Key, emoji: e.Key, value: Math.Max(CsSkinMinBaseValue, t.Value + e.Value)))
            .Where(s => s.value < 1_000_000 || Math.Abs(CsSkinTags[s.tag]) * 2 >= s.value) //expensive skins get most of their value from the tag, so they usually have a good buff
            .OrderBy(s => Math.Abs(s.value - target))
            .Take(CaseVariety)
            .ToList();
        var skin = closest[Money.GetRandomNumber(gambler, 0, closest.Count - 1)];
        string obj = CsSkinObjects[Money.GetRandomNumber(gambler, 0, CsSkinObjects.Count - 1)];
        return new Skin(GenerateRandomId(gambler), skin.value, obj, skin.tag, GetRandomColor(gambler), skin.emoji);
    }

    public static int GenerateRandomId(GamblerDbModel gambler)
    {
        //check for profile as during initial market generation user will not have a profile. they will also not have assets so no need to worry about that
        KasinoShopProfile? profile;
        if (BotInstance.BotServices.KasinoShop!.Gambler_Profiles.ContainsKey(gambler.User.KfId))
        {
            profile = BotInstance.BotServices.KasinoShop!.Gambler_Profiles[gambler.User.KfId];
        }
        else profile = null;
        int counter = 0;
        int id = Money.GetRandomNumber(gambler, 0, 999999999);
        if (profile is not null && profile.Assets.ContainsKey(id))
        {
            while (profile.Assets.ContainsKey(id))
            {
                id = Money.GetRandomNumber(gambler, 0, 999999999);
                counter++;
                if (counter > 10000)
                {
                    throw new Exception("failed to generate unique skin ID from 999,999,999 possible choices after 10000 attempts");
                }
            }
        }
        

        return id;
    }
    
    public static readonly Dictionary<Cars, decimal> CarPrices = new()
    {
        { Cars.Civic , 2_000_000 },
        { Cars.Audi, 4_000_000 },
        { Cars.Bentley , 6_000_000 },
        { Cars.Bmw , 8_000_000 },
    };
    public static readonly Dictionary<Cars, Car> DefaultCars = new()
    {
        {Cars.Civic, new Car(Cars.Civic)},
        {Cars.Audi, new Car(Cars.Audi)},
        {Cars.Bentley, new Car(Cars.Bentley)},
        {Cars.Bmw, new Car(Cars.Bmw)}
    };

    /// <summary>
    /// all the names of items that can have skins
    /// </summary>
    public static readonly List<string> CsSkinObjects = new()
    {
        "P2000",
        "USP-S",
        "Glock-18",
        "Dual Berettas",
        "P250",
        "Tec-9",
        "Five-SeveN",
        "CZ75-Auto",
        "R8 Revolver",
        "Desert Eagle",
        "Mac-10",
        "UMP-45",
        "MP5 SD",
        "MP7",
        "MP9",
        "P90",
        "PP-Bizon",
        "Nova",
        "Sawed-Off",
        "Mag-7",
        "XM1014",
        "SSG 08",
        "Galil AR",
        "FAMAS",
        "AK-47",
        "M4A1-S",
        "SG 553",
        "M4A4",
        "AUG",
        "AWP",
        "G3SG1",
        "SCAR-20",
        "Bayonet",
        "Bowie Knife",
        "Butterfly Knife",
        "Falchion Knife",
        "Flip Knife",
        "Gut Knife",
        "Huntsman Knife",
        "Karambit",
        "M9 Bayonet",
        "Navaja Knife",
        "Nomad Knife",
        "Paracord Knife",
        "Shadow Daggers",
        "Skeleton Knife",
        "Stiletto Knife",
        "Survival Knife",
        "Talon Knife",
        "Ursus Knife",
        "Kukri Knife",
        "Sport Gloves",
        "Specialist Gloves",
        "Driver Gloves",
        "Hand Wraps",
        "Moto Gloves",
        "Bloodhound Gloves",
        "Hydra Gloves",
        "Broken Fang Gloves"
    };

    public static readonly Dictionary<string, decimal> CsSkinTags = new()
    {
        {"SNEED", 10000000},
        {"R", 9000000},
        {"RIGGED", 8000000},
        {"GREEDY", 100000},
        {"DEWISH", 6000000},
        {"JEWISH", 6000000},
        {"SCAMMER", 7000000},
        {"SCAM", 7777777},
        {"5", 5555555},
        {"9", 9999999},
        {"OSRS", 1000},
        {"666", 6666666},
        {"CRACK", 5000000},
        {"WEED", 4200000},
        {"EEEEEEEEEE", 3333333},
        {"COFFEE", 3000000},
        {"FATGO", 2000000},
        {"YO", 75000},
        {"ELF", 60000},
        {"OMFG", 20000},
        {"IHML", 7000},
        {"FUCKIN DEWD", 60000},
        {"MILF", 40000},
        {"KKK", 1000000},
        {"KASINO", 1000000},
        {"METH", 4000000},
        {"GOOBR", 2000000},
        {"TRAPPER", 500000},
        {"TRAPPERTURD", 100000},
        {"CHRISTMAS", 10000},
        {"MR.CHRISTMAS", 10000},
        {"DEPAKOTE", 1000},
        {"RAT", 50000},
        {"MATI", 20000},
        {"GERMAN RAP", 15000},
        {"EVIL EDDIE", 10000},
        {"NASTY NOAH", 5000},
        {"BOSSMAN", 25000},
        {"RATDAD", 80000},
        {"PICKLETIME", -1000000m},
        
    };


    public static string GetRandomColor(GamblerDbModel gambler)
    {
        int r = Money.GetRandomNumber(gambler, 0, 255);
        int g = Money.GetRandomNumber(gambler, 0, 255);
        int b = Money.GetRandomNumber(gambler, 0, 255);
        return $"{r:X2}{g:X2}{b:X2}";
    }

    public static readonly Dictionary<string, decimal> CsSkinEmotes = new()
    {
        {"🤣", 15000},
        {"😂", 14000},
        {"🙂", 13000},
        {"😝", 12000},
        {"🤨", 11000},
        {"🙄", 10000},
        {"🤥", 20000},
        {"🤧", 30000},
        {"🤯", 8000000},
        {"😭", 30000},
        {"😤", 40000},
        {"💩", 60000},
        {"💢", 700000},
        {"💥", 600000},
        {"💤", 10000},
        {"🫵", 70000},
        {"🙏", 50000},
        {"🎅", 10000},
        {"🐀", 10000000},
        {"🐹", 220000},
        {"🦨", 110000},
        {"🐦‍🔥", 330000},
        {"🐍", 88000},
        {"🐉", 77000},
        {"🦞", 66000},
        {"☘", 300000},
        {"🍀", 1000000},
        {"🥩", 400000},
        {"🚔", 500000},
        {"🚗", 50000},
        {"✈", 1000000},
        {":winner:", 4000000},
        {":juice:", 2000000},
        {":ross:", 3000000},
        {"♠", 75000},
        {"♥", 75000},
        {"♦", 75000},
        {"♣", 75000},
        {"💎", 150000},
        {"🪫", 85000},
        {"🪙", 45000},
        {"💵", 10000},
        {"🧲", 25000},
        {"💊", 100000},
        {"🚬", 650000},
        {"🪪", 750000},
        {"🚭", 820000},
        {"✡", 6666666},
        {"❓", 250000},
        {"💲", 500000},
        {"🆗", 360000},
        {"🤡", 1000000},
        {"👅", 9999999},
        {"👴", 105000},
        {"🛹", 90000},
        {"🥒", -1000000m},
        {"🎄", 42069},
        {"🕹", 12000},
        {"🎰", 7777777},
        
    };

    

    public static readonly Dictionary<bool, string> AssetValueIncreaseIndicator = new() { {false, "🔻"}, {true, "🔺"} };
    public static readonly Dictionary<bool, string> AssetValueIncreaseColor = new() { {false, "red"}, {true, "lightgreen"} };
    
    public static Dictionary<ShoeBrand, decimal> ShoePrices(GamblerDbModel gambler)
    {
        
        return new Dictionary<ShoeBrand, decimal>
        {
            { ShoeBrand.Yeezy , Money.GetRandomNumber(gambler, 6_000, 100_000) }, 
            { ShoeBrand.Adidas , Money.GetRandomNumber(gambler, 1_800, 50_000) },
            { ShoeBrand.Jordan , Money.GetRandomNumber(gambler, 9_000, 380_000) },
        };
    }
    /// <summary>
    /// images to be sent while smashing
    /// </summary>
    private static List<string> SmashCarousel = new()
    {
        "https://i.ddos.lgbt/u/KhMr9v.webp",
        "https://i.ddos.lgbt/u/KYaOqH.webp",
        "https://i.ddos.lgbt/u/w3wAyB.webp",
        "https://i.ddos.lgbt/u/c4znnv.webp",
        "https://i.ddos.lgbt/u/qGHbNp.webp",
        "https://i.ddos.lgbt/u/65lz4m.webp",
        "https://i.ddos.lgbt/u/ZCDWeO.webp",
        "https://i.ddos.lgbt/u/2025-12-12_19:17:16.gif",
        "https://i.ddos.lgbt/u/oBXBV4.webp",
        "https://i.ddos.lgbt/u/2025-12-12_19:08:15.gif",
        "https://i.ddos.lgbt/u/fuxIHW.webp",
        "https://i.ddos.lgbt/u/0dtwl3.webp",
        
    };
    
    public static readonly decimal MinimumLoan = 10;
    public static readonly decimal GoldBasePriceOz = 300000;
    public static readonly decimal[] GoldInterestRange = new decimal[] { -0.001m, 0.001m };
    public static readonly decimal SilverBasePriceOz = 10000;
    public static readonly decimal[] SilverInterestRange = new decimal[] { -0.001m, 0.001m };
    public static readonly decimal BaseHousePrice = 100000000;
    public static readonly decimal[] HouseInterestRange = new decimal[] { -0.005m, 0.005m };
    public static readonly decimal[] CryptoStakeInterestRange = new decimal[] { -0.25m, 0.25m };
    
    public static String GetRandomSmashImage(GamblerDbModel gambler)
    {
        int rand = Money.GetRandomNumber(gambler, 0, SmashCarousel.Count - 1);
        return SmashCarousel[rand];
    }
    
}





public enum SmashableType
{
    Headphones,
    Keyboard,
    Mouse
}
public enum InvestmentType
{
    Shoes,
    Stake,
    Gold,
    Silver,
    Skin,
    House,
    Random
}

public enum AssetType
{
    Investment,
    Smashable,
    Car,
    Random
}

public enum SkinBuff
{
    WinRate,
    Rigged,
    SaleFee,
    CrackPrice,
    WeedLength,
    WorkPay,
    SponsorXp,
    BadPress,
    RehabPrice,
    HighStreak,
    Calm,
    RelapsePrice
}

public enum ShoeBrand
{
    Yeezy,
    Adidas,
    Jordan,
}

public enum Cars
{
    Civic,
    Bentley,
    Audi,
    Bmw
}

/// <summary>
/// all the different types of rigging(not all implemented yet)
/// switch - flip the switch to make RTP really bad, flip it again to make it really good
/// button - resets to 0
/// lever - does nothing for now, psychological effect maybe
/// panel - not implemented, theoretical future html link for a rigging panel with codes similar to cecil helper
/// keypad - adds that amount to the current RTP. enter values over 1000 to get negative values, for example 1000.5 = -50% RTP
/// dial - dial up or down increases or decreases rtp by 1%
/// electromagnet - not implemented, theoretical future tool to rig roulette games during the betting phase
/// </summary>
public enum Rigging
{
    Switch,
    Button,
    Lever,
    Panel,
    Keypad,
    Dial,
    Electromagnet
}

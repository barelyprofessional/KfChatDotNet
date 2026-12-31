using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Json;
using KfChatDotNetBot.Models;
using KfChatDotNetBot.Models.DbModels;
using NLog;

namespace KfChatDotNetBot.Settings;

public static class BuiltIn
{
    // Creates DB options if they don't exist and all fields (except value) if these have changed in code
    public static async Task SyncSettingsWithDb()
    {
        var logger = LogManager.GetCurrentClassLogger();
        await using var db = new ApplicationDbContext();
        logger.Info("Enumerating through fields in the Keys class");
        var keysType = typeof(Keys);
        var fields = keysType.GetFields();
        logger.Info($"Got {fields.Length} fields");
        foreach (var field in fields)
        {
            var attribute = field.GetCustomAttribute<BuiltInSetting>();
            if (attribute == null)
            {
                logger.Error($"Field {field.Name} does not have the BuiltInSetting attribute!");
                continue;
            }

            if (field.GetValue(null) is not string key)
            {
                logger.Error($"Failed to cast field {field.Name}'s value to string, got a null");
                continue;
            }
            var builtIn = attribute.ToModel(key);
            var setting = db.Settings.FirstOrDefault(setting => setting.Key == builtIn.Key);
            if (setting == null)
            {
                logger.Info($"{builtIn.Key} doesn't exist in the DB, creating");
                db.Settings.Add(new SettingDbModel
                {
                    Key = builtIn.Key,
                    Value = builtIn.Default,
                    Regex = builtIn.Regex,
                    Description = builtIn.Description,
                    Default = builtIn.Default,
                    IsSecret = builtIn.IsSecret,
                    CacheDuration = builtIn.CacheDuration.TotalSeconds,
                    ValueType = builtIn.ValueType
                });
                continue;
            }
            logger.Debug($"{builtIn.Key} exists in the DB, now going to ensure its fields are consistent");
            setting.Key = builtIn.Key;
            setting.Regex = builtIn.Regex;
            setting.Description = builtIn.Description;
            setting.Default = builtIn.Default;
            setting.IsSecret = builtIn.IsSecret;
            setting.CacheDuration = builtIn.CacheDuration.TotalSeconds;
            setting.ValueType = builtIn.ValueType;
        }
        logger.Info("Saving changes to the DB");
        await db.SaveChangesAsync();
    }

    public static async Task MigrateJsonSettingsToDb()
    {
        var oldConfigPath = "config.json";
        var logger = LogManager.GetCurrentClassLogger();
        await using var db = new ApplicationDbContext();
        
        logger.Info($"Checking {oldConfigPath} exists");
        if (!Path.Exists(oldConfigPath))
        {
            logger.Info($"{oldConfigPath} does not exist. Migration already performed or was never needed");
            return;
        }
        
        logger.Info($"Migrating {oldConfigPath}");
#pragma warning disable CS0612 // Type or member is obsolete
        var oldConfig = JsonSerializer.Deserialize<ConfigModel>(await File.ReadAllTextAsync(oldConfigPath));
        if (oldConfig == null)
        {
            logger.Error($"Caught a null when deserializing {oldConfigPath}");
            return;
        }

        await SettingsProvider.SetValueAsync(Keys.PusherEndpoint, oldConfig.PusherEndpoint.ToString());
        await SettingsProvider.SetValueAsync(Keys.KiwiFarmsWsEndpoint, oldConfig.KfWsEndpoint.ToString());
        await SettingsProvider.SetValueAsync(Keys.KiwiFarmsRoomId, oldConfig.KfChatRoomId);
#pragma warning restore CS0612 // Type or member is obsolete
        await SettingsProvider.SetValueAsync(Keys.Proxy, oldConfig.Proxy);
        await SettingsProvider.SetValueAsync(Keys.KiwiFarmsWsReconnectTimeout, oldConfig.KfReconnectTimeout);
        await SettingsProvider.SetValueAsync(Keys.PusherReconnectTimeout, oldConfig.PusherReconnectTimeout);
        await SettingsProvider.SetValueAsync(Keys.KickIcon, oldConfig.KickIcon);
        await SettingsProvider.SetValueAsync(Keys.KiwiFarmsDomain, oldConfig.KfDomain);
        await SettingsProvider.SetValueAsync(Keys.KiwiFarmsUsername, oldConfig.KfUsername);
        await SettingsProvider.SetValueAsync(Keys.KiwiFarmsPassword, oldConfig.KfPassword);
        await SettingsProvider.SetValueAsync(Keys.TwitchBossmanJackId, oldConfig.BossmanJackTwitchId);
        await SettingsProvider.SetValueAsync(Keys.TwitchBossmanJackUsername, oldConfig.BossmanJackTwitchUsername);
        await SettingsProvider.SetValueAsBooleanAsync(Keys.KiwiFarmsSuppressChatMessages, oldConfig.SuppressChatMessages);
        await SettingsProvider.SetValueAsync(Keys.DiscordToken, oldConfig.DiscordToken);
        await SettingsProvider.SetValueAsync(Keys.DiscordBmjId, oldConfig.DiscordBmjId);
        logger.Info($"{oldConfigPath} migration done.");

        logger.Info("Renaming files no longer in use");
        // Utils.SafelyRenameFile will attempt to rename and swallow any exception (with logging) if it fails
        SafelyRenameFile(oldConfigPath, $"{oldConfigPath}.migrated");

        logger.Info("File renamed");
    }
    
    private static void SafelyRenameFile(string oldName, string newName)
    {
        var logger = LogManager.GetCurrentClassLogger();
        logger.Debug($"Renaming {oldName} to {newName}");
        try
        {
            File.Move(oldName, newName);
        }
        catch (Exception e)
        {
            logger.Error($"Failed to rename {oldName} to {newName}");
            logger.Error(e);
        }
    }

    private const string BooleanRegex = "true|false";
    private const string WholeNumberRegex = @"\d+";
    private const string DecimalRegex = @"\d+(?:\.\d+)?";
    private const string SignedDecimalRegex = @"-?\d+(?:\.\d+)?";
    
    public static class Keys
    {
        [BuiltInSetting("Pusher endpoint for Kick", SettingValueType.Text,
            "wss://ws-us2.pusher.com/app/32cbd69e4b950bf97679?protocol=7&client=js&version=7.6.0&flash=false")]
        public static string PusherEndpoint = "Pusher.Endpoint";
        [Obsolete]
        [BuiltInSetting(description: "LEGACY (Sneedchat), no longer used. Kiwi Farms chat WebSocket endpoint", defaultValue: "wss://kiwifarms.st:9443/chat.ws",
            valueType: SettingValueType.Text)]
        public static string KiwiFarmsWsEndpoint = "KiwiFarms.WsEndpoint";
        [Obsolete]
        [BuiltInSetting("LEGACY (Sneedchat), no longer used. Kiwi Farms Room ID for the Keno Kasino", SettingValueType.Text, "15",
            WholeNumberRegex)]
        public static string KiwiFarmsRoomId = "KiwiFarms.RoomId";
        [BuiltInSetting("Ephyra chat endpoint, the public root of the chat host before /v1. " +
                        "The WebSocket is derived from this (e.g. wss://kiwifarms.st/chat/v1/connect)", SettingValueType.Text,
            "https://kiwifarms.st/chat")]
        public static string KiwiFarmsChatEndpoint = "KiwiFarms.ChatEndpoint";
        [BuiltInSetting("Ephyra room UUID for the Keno Kasino. The bot won't join anything until this is set. " +
                        "When it's null the bot logs the rooms the chat host lists on startup", SettingValueType.Text,
            regex: "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
        public static string KiwiFarmsRoomUuid = "KiwiFarms.RoomUuid";
        [BuiltInSetting("Whether the bot takes commands in direct and group chats (Ephyra side rooms). " +
                        "Needs a restart to take effect", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KiwiFarmsSideRoomsEnabled = "KiwiFarms.SideRoomsEnabled";
        [BuiltInSetting("Proxy to use for all outgoing requests. null to disable", SettingValueType.Text)]
        public static string Proxy = "Proxy";
        [BuiltInSetting("Kiwi Farms chat reconnect timeout", SettingValueType.Text, "30", WholeNumberRegex)]
        public static string KiwiFarmsWsReconnectTimeout = "KiwiFarms.WsReconnectTimeout";
        [BuiltInSetting("Pusher chat reconnect timeout", SettingValueType.Text, "30", WholeNumberRegex)]
        public static string PusherReconnectTimeout = "Pusher.ReconnectTimeout";
        [BuiltInSetting("Kick Icon to use for relaying chat messages", SettingValueType.Text,
            "https://i.postimg.cc/Qtw4nCPG/kick16.png")]
        public static string KickIcon = "Kick.Icon";
        [BuiltInSetting("Domain to use when retrieving a session token", SettingValueType.Text, "kiwifarms.st")]
        public static string KiwiFarmsDomain = "KiwiFarms.Domain";
        [BuiltInSetting("Username to use when authentication with Kiwi Farms", SettingValueType.Text)]
        public static string KiwiFarmsUsername = "KiwiFarms.Username";
        [BuiltInSetting("Password to use when authenticating with Kiwi Farms", SettingValueType.Text, isSecret: true)]
        public static string KiwiFarmsPassword = "KiwiFarms.Password";
        [BuiltInSetting("BossmanJack's Twitch channel ID", SettingValueType.Text, "114122847", WholeNumberRegex)]
        public static string TwitchBossmanJackId = "Twitch.BossmanJackId";
        [BuiltInSetting("BossmanJack's Twitch channel username", SettingValueType.Text, "imbossmanjack")]
        public static string TwitchBossmanJackUsername = "Twitch.BossmanJackUsername";
        [BuiltInSetting("Enable to prevent messages from actually being sent to chat.", SettingValueType.Boolean, 
            "false", BooleanRegex)]
        public static string KiwiFarmsSuppressChatMessages = "KiwiFarms.SuppressChatMessages";
        [BuiltInSetting("Token to use when authenticating with Discord. Set to null to disable.", 
            SettingValueType.Text, isSecret: true)]
        public static string DiscordToken = "Discord.Token";
        [BuiltInSetting("BossmanJack's Discord user ID", SettingValueType.Text, "554123642246529046", WholeNumberRegex)]
        public static string DiscordBmjId = "Discord.BmjId";
        [BuiltInSetting("URL for the 16px Twitch icon", SettingValueType.Text, 
            "https://i.postimg.cc/QMFVV2Xk/twitch16.png")]
        public static string TwitchIcon = "Twitch.Icon";
        [BuiltInSetting("URL for the 16px Discord icon", SettingValueType.Text, 
            "https://i.postimg.cc/cLmQrp89/discord16.png")]
        public static string DiscordIcon = "Discord.Icon";
        [BuiltInSetting("Bossman's Shuffle Username", SettingValueType.Text, "TheBossmanJack")]
        public static string ShuffleBmjUsername = "Shuffle.BmjUsername";
        [BuiltInSetting("Bossman's Shuffle.us Username", SettingValueType.Text, "BossmanJack")]
        public static string ShuffleDotUsBmjUsername = "ShuffleDotUs.BmjUsername";
        [BuiltInSetting("Whether to enable Kick functionality (Pusher websocket mainly)", SettingValueType.Boolean,
            "true", BooleanRegex)]
        public static string KickEnabled = "Kick.Enabled";
        [BuiltInSetting("How much to divide the Howlgg bets/profit by to get the real value", SettingValueType.Text,
            "1650", WholeNumberRegex)]
        public static string HowlggDivisionAmount = "Howlgg.DivisionAmount";
        [BuiltInSetting("BMJ's user ID on howl.gg", SettingValueType.Text, "951905", WholeNumberRegex)]
        public static string HowlggBmjUserId = "Howlgg.BmjUserId";
        [BuiltInSetting("Green color used for showing positive values in chat", SettingValueType.Text, 
            "#3dd179")]
        public static string KiwiFarmsGreenColor = "KiwiFarms.GreenColor";
        [BuiltInSetting("Red color used for showing negative values in chat", SettingValueType.Text, 
            "#f1323e")]
        public static string KiwiFarmsRedColor = "KiwiFarms.RedColor";
        [BuiltInSetting("Bossman's usernames on Jackpot", SettingValueType.Array, 
            "[\"TheBossmanJack\", \"Austingambless757\"]")]
        public static string JackpotBmjUsernames = "Jackpot.BmjUsernames";
        [BuiltInSetting("Whether Jackpot is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string JackpotEnabled = "Jackpot.Enabled";
        [BuiltInSetting("Bossman's rainbet public IDs", SettingValueType.Array, 
            "[\"Ir04170wLulcjtePCL7P6lmeOlepRaNp\", \"IA9RHFR1NLHL33AVOM9GL2G2CINM9I6P\"]")]
        public static string RainbetBmjPublicIds = "Rainbet.BmjPublicIds";
        [BuiltInSetting("URL for your FlareSolverr service API", SettingValueType.Text, 
            "http://localhost:8191/")]
        public static string FlareSolverrApiUrl = "FlareSolverr.ApiUrl";
        [BuiltInSetting("Proxy in use specifically for FlareSolverr", SettingValueType.Text)]
        public static string FlareSolverrProxy = "FlareSolverr.Proxy";
        [BuiltInSetting("Bossman's Chips.gg IDs", SettingValueType.Array, 
            "[\"1af247cd-67e0-4029-8a93-b8d19c275072\", \"e97ebf3e-d5a8-4583-ab35-5095a05f282e\"]")]
        public static string ChipsggBmjUserIds = "Chipsgg.BmjUserIds";
        [BuiltInSetting("URL for the restream", SettingValueType.Text, "No URL set")]
        public static string RestreamUrl = "RestreamUrl";
        [BuiltInSetting("Kiwi Farms cookies in key-value pair format", SettingValueType.Complex, 
            "{}", isSecret: true)]
        public static string KiwiFarmsCookies = "KiwiFarms.Cookies";
        [BuiltInSetting("Length of time the client can go without receiving ANY packets from Sneedchat before " +
                        "forcing a reconnect.", SettingValueType.Text, "300", WholeNumberRegex)]
        public static string KiwiFarmsInactivityTimeout = "KiwiFarms.InactivityTimeout";
        [BuiltInSetting("Interval in seconds between checks for inactivity of the chat connection. " +
                        "(The Ephyra client does the actual pinging itself now)", SettingValueType.Text,
            "10", WholeNumberRegex)]
        public static string KiwiFarmsPingInterval = "KiwiFarms.PingInterval";
        [BuiltInSetting("FuckUpMode. 0 = Min, 1 = Normal, 2 = Max", SettingValueType.Text, 
            "1", WholeNumberRegex)]
        public static string CrackedZalgoFuckUpMode = "Cracked.ZalgoFuckUpMode";
        [BuiltInSetting("FuckUpPosition: 1 = Up, 2 = Middle, 3 = UpAndMiddle, 4 = Bot (Bottom), 5 = UpAndBot, " +
                        "6 = MiddleAndBot, 7 = All",
            SettingValueType.Text, "2", WholeNumberRegex)]
        public static string CrackedZalgoFuckUpPosition = "Cracked.ZalgoFuckUpPosition";
        [BuiltInSetting("Limit of messages which could not be sent while bot was disconnect to replay on connect",
            SettingValueType.Text, "10", WholeNumberRegex)]
        public static string BotDisconnectReplayLimit = "Bot.DisconnectReplayLimit";
        [BuiltInSetting("Limit of times to fail getting a chat session before wiping cookies", SettingValueType.Text,
            "2", WholeNumberRegex)]
        public static string KiwiFarmsJoinFailLimit = "KiwiFarms.JoinFailLimit";
        [BuiltInSetting("ISO8601 date of Bossman's sobriety", SettingValueType.Text,
            "2024-09-19T13:33:00-04:00")]
        public static string BotCleanStartTime = "Bot.Clean.StartTime";
        [BuiltInSetting("ISO8601 date of Bossman's rehab end", SettingValueType.Text,
            "2024-10-24T09:00:00-04:00")]
        public static string BotRehabEndTime = "Bot.Rehab.EndTime";
        [BuiltInSetting("ISO8601 date of Bossman's next PO visit", SettingValueType.Text, 
            "ISO8601 date of Bossman's next PO visit")]
        public static string BotPoNextVisit = "Bot.Po.NextVisit";
        [BuiltInSetting("ISO8601 date of when Bossman's incarceration began", SettingValueType.Text, 
            "2024-10-27T03:25:00-05:00")]
        public static string BotJailStartTime = "Bot.Jail.StartTime";
        [BuiltInSetting("JSON array containing court hearings", SettingValueType.Complex, "[]", cacheDurationSeconds: 0)]
        public static string BotCourtCalendar = "Bot.Court.Calendar";
        [BuiltInSetting("Whether the Howl.gg integration is enabled at all", SettingValueType.Boolean, "false", BooleanRegex)]
        public static string HowlggEnabled = "Howlgg.Enabled";
        [BuiltInSetting("Whether the Chips.gg integration is enabled at all", SettingValueType.Boolean, "false", BooleanRegex)]
        public static string ChipsggEnabled = "Chipsgg.Enabled";
        [BuiltInSetting("Whether the Rainbet integration is enabled at all", SettingValueType.Boolean, "false", BooleanRegex)]
        public static string RainbetEnabled = "Rainbet.Enabled";
        [BuiltInSetting("List of valid keys for the image rotation feature", SettingValueType.Array, "[]")]
        public static string BotImageAcceptableKeys = "Bot.Image.AcceptableKeys";
        [BuiltInSetting("What value to divide the image count by for determining how many images to randomly choose from. " +
                        "e.g. a value of 10 on 50 images means the 5 least seen images are chosen from randomly. " +
                        "If the count of images is =< this value, it'll just grab the oldest image. " +
                        "Fractions will be rounded, so a value of 5 with 7 images will round down and take the oldest image.",
            SettingValueType.Text, "5", WholeNumberRegex)]
        public static string BotImageRandomSliceDivideBy = "Bot.Image.RandomSliceDivideBy";
        // I miss you. Please come back.
        [BuiltInSetting("Track if Kees has been seen so users can receive a one-time notice if he suddenly shows up", 
            SettingValueType.Boolean, "false", BooleanRegex)]
        public static string BotKeesSeen = "Bot.KeesSeen";
        [BuiltInSetting("Whether the Clash.gg integration should be enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string ClashggEnabled = "Clashgg.Enabled";
        [BuiltInSetting("List of IDs that BossmanJack is using on Clash.gg", SettingValueType.Array, "[]")]
        public static string ClashggBmjIds = "Clashgg.BmjIds";
        [BuiltInSetting("Text to send when reminding people of the Almanac", SettingValueType.Text, 
            "Placeholder text for the Almanac")]
        public static string BotAlmanacText = "Bot.Almanac.Text";
        [BuiltInSetting("Interval for Almanac reminders in seconds", SettingValueType.Text, "14400", WholeNumberRegex)]
        public static string BotAlmanacInterval = "Bot.Almanac.Interval";
        [BuiltInSetting("Initial state of the Almanac reminder", SettingValueType.Boolean, "false", BooleanRegex)]
        public static string BotAlmanacInitialState = "Bot.Almanac.InitialState";
        [BuiltInSetting("Whether the pigcube should self destruct after a random interval", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string BotImagePigCubeSelfDestruct = "Bot.Image.PigCubeSelfDestruct";
        [BuiltInSetting("URL of the inverted pig cube for the special deletion logic", SettingValueType.Text,
            "https://kiwifarms.st/attachments/7226614-185d31e0b73350f2765b8051121a05d2-webp.7271720/")]
        public static string BotImageInvertedCubeUrl = "Bot.Image.InvertedCubeUrl";
        [BuiltInSetting("Min value for the Pig Cube self destruct Random.Next() in milliseconds", SettingValueType.Text, "5000", WholeNumberRegex)]
        public static string BotImagePigCubeSelfDestructMin = "Bot.Image.PigCubeSelfDestructMin";
        [BuiltInSetting("Max value for the Pig Cube self destruct Random.Next() in milliseconds", SettingValueType.Text, "15000", WholeNumberRegex)]
        public static string BotImagePigCubeSelfDestructMax = "Bot.Image.PigCubeSelfDestructMax";
        [BuiltInSetting("Value in milliseconds for how long the bot should wait before self destructing the inverted pig cube",
            SettingValueType.Text, "5000", WholeNumberRegex)]
        public static string BotImageInvertedPigCubeSelfDestructDelay = "Bot.Image.InvertedPigCubeSelfDestructDelay";
        [BuiltInSetting("Whether to enable the BetBolt bet feed tracking", SettingValueType.Boolean, "true",  BooleanRegex)]
        public static string BetBoltEnabled = "BetBolt.Enabled";
        [BuiltInSetting("Austin's usernames on BetBolt", SettingValueType.Array, "[\"AustinGambles\"]")]
        public static string BetBoltBmjUsernames = "BetBolt.BmjUsernames";
        [BuiltInSetting("Whether to enable the Yeet bet feed tracking", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string YeetEnabled = "Yeet.Enabled";
        [BuiltInSetting("Austin's usernames on Yeet", SettingValueType.Array, "[\"Bossmanjack\"]")]
        public static string YeetBmjUsernames = "Yeet.BmjUsernames";
        [BuiltInSetting("Proxy to use for Yeet", SettingValueType.Text, "socks5://ca-van-wg-socks5-301.relays.mullvad.net:1080")]
        public static string YeetProxy = "Yeet.Proxy";
        [BuiltInSetting("Cooldown in seconds for the mom command, 0 to disable", SettingValueType.Text, "30", WholeNumberRegex)]
        public static string MomCooldown = "Mom.Cooldown";
        [BuiltInSetting("Output format to pass to yt-dlp using -o", SettingValueType.Text, 
            "%(title)s - %(uploader)s [%(id)s] %(upload_date)s %(timestamp)s.mp4")]
        public static string CaptureYtDlpOutputFormat = "Capture.YtDlp.OutputFormat";
        [BuiltInSetting("Working directory set when running yt-dlp", SettingValueType.Text, "/tmp/discord/")]
        public static string CaptureYtDlpWorkingDirectory = "Capture.YtDlp.WorkingDirectory";
        [BuiltInSetting("Path of the yt-dlp binary", SettingValueType.Text, "/usr/local/bin/yt-dlp")]
        public static string CaptureYtDlpBinaryPath = "Capture.YtDlp.BinaryPath";
        [BuiltInSetting("Path of the FFmpeg binary", SettingValueType.Text, "ffmpeg")]
        public static string FFmpegBinaryPath = "FFmpeg.BinaryPath";
        [BuiltInSetting("User-Agent that gets passed to yt-dlp --user-agent", SettingValueType.Text, 
            "Mozilla/5.0 (X11; Linux x86_64; rv:128.0) Gecko/20100101 Firefox/128.0")]
        public static string CaptureYtDlpUserAgent = "Capture.YtDlp.UserAgent";
        [BuiltInSetting("What browser to pass to yt-dlp using --cookies-from-browser", SettingValueType.Text, "firefox")]
        public static string CaptureYtDlpCookiesFromBrowser = "Capture.YtDlp.CookiesFromBrowser";
        [BuiltInSetting("Whether the auto-capture system is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string CaptureEnabled = "Capture.Enabled";
        [BuiltInSetting("Parent terminal to launch the capture inside of, e.g. xfce4-terminal, mate-terminal, etc. " +
                        "Terminal must support -x. The process detaches from the bot so the bot can be freely restarted while a capture is running. " +
                        "Not supported on Windows, the bot will use cmd /C + START on Windows.", 
            SettingValueType.Text, "/usr/bin/mate-terminal")]
        public static string CaptureYtDlpParentTerminal = "Capture.YtDlp.ParentTerminal";
        [BuiltInSetting("Path to store the temporary .sh script used to initiate the capture", SettingValueType.Text, "/tmp/")]
        public static string CaptureYtDlpScriptPath = "Capture.YtDlp.ScriptPath";
        [BuiltInSetting("Whether the Parti stream notification service is enabled", SettingValueType.Boolean,
            "true", BooleanRegex)]
        public static string PartiEnabled = "Parti.Enabled";
        [BuiltInSetting("Path of the streamlink binary", SettingValueType.Text, "/usr/local/bin/streamlink")]
        public static string CaptureStreamlinkBinaryPath = "Capture.Streamlink.BinaryPath";
        [BuiltInSetting("Output format to pass to streamlink using --output", SettingValueType.Text, 
            "{author}-{id}-{title}-{time:%Y-%m-%d_%Hh%Mm%Ss}.ts")]
        public static string CaptureStreamlinkOutputFormat = "Capture.Streamlink.OutputFormat";
        [BuiltInSetting("Path of the remux script used to convert .ts to .mp4", SettingValueType.Text, 
            "pwsh /root/BMJ/Convert-TsToMp4.ps1")]
        public static string CaptureStreamlinkRemuxScript = "Capture.Streamlink.RemuxScript";
        [BuiltInSetting("Special options for Twitch streams captured with Streamlink", SettingValueType.Text, 
            "--twitch-disable-ad --twitch-proxy-playlist=https://eu.luminous.dev," +
            "https://eu2.luminous.dev,https://as.luminous.dev,https://cdn.perfprod.com")]
        public static string CaptureStreamlinkTwitchOptions = "Capture.Streamlink.TwitchOptions";
        [BuiltInSetting("How often (in seconds) to check if a DLive streamer is live", 
            SettingValueType.Text, "15", WholeNumberRegex)]
        public static string DLiveCheckInterval = "DLive.CheckInterval";
        // Setting was originally Complex but this was a mistake, it's just an array of usernames. Ditto for PeerTube
        [BuiltInSetting("Array of DLive streamers who are currently live for persistence between bot restarts",
            SettingValueType.Array, "[]")]
        public static string DLivePersistedCurrentlyLiveStreams = "DLive.PersistedCurrentlyLiveStreams";
        [BuiltInSetting("Array of Kiwi PeerTube stream GUIDs which are currently live for persistence between " +
                        "bot restarts", SettingValueType.Array, "[]")]
        public static string KiwiPeerTubePersistedCurrentlyLiveStreams = "KiwiPeerTube.PersistedCurrentlyLiveStreams";
        [BuiltInSetting("Whether the Kiwi PeerTube live notification is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KiwiPeerTubeEnabled = "KiwiPeerTube.Enabled";
        [BuiltInSetting("Interval (in seconds) to check live streams", SettingValueType.Text, "10", WholeNumberRegex)]
        public static string KiwiPeerTubeCheckInterval = "KiwiPeerTube.CheckInterval";
        [BuiltInSetting("Whether to enforce the use of a whitelist (i.e. streamer must be in teh database)", 
            SettingValueType.Boolean, "false", BooleanRegex)]
        public static string KiwiPeerTubeEnforceWhitelist = "KiwiPeerTube.EnforceWhitelist";
        [BuiltInSetting("Interval in seconds for checking if the bot is completely dead", SettingValueType.Text, "15", WholeNumberRegex)]
        public static string BotDeadBotDetectionInterval = "Bot.DeadBotDetectionInterval";
        [BuiltInSetting("How long in seconds the bot has to be out of action (disconnected, not in the room or not " +
                        "processing events) before it's declared dead. Ordinary reconnects can take a couple of " +
                        "minutes, so going much below 180 will get a healthy bot killed.",
            SettingValueType.Text, "900", WholeNumberRegex)]
        public static string BotDeadBotThreshold = "Bot.DeadBotThreshold";
        [BuiltInSetting("Whether the bot should exit if it's dead and unrecoverable", SettingValueType.Boolean, "false", BooleanRegex)]
        public static string BotExitOnDeath = "Bot.ExitOnDeath";
        [BuiltInSetting("Whether to respond to Bossman impersonation", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string BotRespondToDiscordImpersonation = "Bot.RespondToDiscordImpersonation";
        [BuiltInSetting("What is the symbol of the bot's currency when used as a suffix for an amount", 
            SettingValueType.Text, "KKK")]
        public static string MoneySymbolSuffix = "Money.SymbolSuffix";
        [BuiltInSetting("What is the symbol of the bot's currency when used as a prefix for an amount", 
            SettingValueType.Text, "KKK$")]
        public static string MoneySymbolPrefix = "Money.SymbolPrefix";
        [BuiltInSetting("Whether the monetary system is enabled at all", SettingValueType.Boolean, "false", BooleanRegex)]
        public static string MoneyEnabled = "Money.Enabled";
        [BuiltInSetting("Gambler's initial balance on creation", SettingValueType.Text, "100", WholeNumberRegex)]
        public static string MoneyInitialBalance = "Money.InitialBalance";
        [BuiltInSetting("Interval in seconds to check if Bossman is live on Twitch using GraphQL", SettingValueType.Text, "10", WholeNumberRegex)]
        public static string TwitchGraphQlCheckInterval = "TwitchGraphQl.CheckInterval";
        [BuiltInSetting("Whether BossmanJack is currently live on Twitch", SettingValueType.Boolean, "false", BooleanRegex)]
        public static string TwitchGraphQlPersistedCurrentlyLive = "TwitchGraphQl.PersistedCurrentlyLive";
        [BuiltInSetting("Interval in seconds to check if someone is live on Owncast", SettingValueType.Text, "5", WholeNumberRegex)]
        public static string OwncastCheckInterval = "Owncast.CheckInterval";
        [BuiltInSetting("Whether someone is live on Owncast", SettingValueType.Boolean, "false", BooleanRegex)]
        public static string OwncastPersistedCurrentlyLive = "Owncast.PersistedCurrentlyLive";
        [BuiltInSetting("Percentage of total wagered amount should be returned for ", SettingValueType.Text, "2.5")]
        public static string MoneyRakebackPercentage = "Money.Rakeback.Percentage";
        [BuiltInSetting("Minimum rakeback to pay out. Anything below this willt ell the user to go away", SettingValueType.Text, "10", WholeNumberRegex)]
        public static string MoneyRakebackMinimumAmount = "Money.Rakeback.MinimumAmount";
        [BuiltInSetting("Percentage of total amount lost that should be returned for lossback", SettingValueType.Text, "5")]
        public static string MoneyLossbackPercentage = "Money.Lossback.Percentage";
        [BuiltInSetting("Minimum lossback to pay out. Anything below this will tell the user to go away", SettingValueType.Text, "100", WholeNumberRegex)]
        public static string MoneyLossbackMinimumAmount = "Money.Lossback.MinimumAmount";
        [BuiltInSetting("Whether the chink photo should self destruct after being sent", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string BotImageChinkSelfDestruct = "Bot.Image.ChinkSelfDestruct";
        [BuiltInSetting("Delay in milliseconds before destrying the chink image", SettingValueType.Text, "7500", WholeNumberRegex)]
        public static string BotImageChinkSelfDestructDelay = "Bot.Image.ChinkSelfDestructDelay";
        [BuiltInSetting("Delay in milliseconds before removing a cooldown message set to auto delete", SettingValueType.Text, "15000", WholeNumberRegex)]
        public static string BotRateLimitCooldownAutoDeleteDelay = "Bot.RateLimit.CooldownAutoDeleteDelay";
        [BuiltInSetting("How often to cleanup expired rate limit entries in seconds", SettingValueType.Text, "300", WholeNumberRegex)]
        public static string BotRateLimitExpiredEntryCleanupInterval = "Bot.RateLimit.ExpiredEntryCleanupInterval";
        [BuiltInSetting("Working directory for BMJ's Twitch streams captured with streamlink", SettingValueType.Text, "/root/twitch/")]
        public static string CaptureStreamlinkBmjWorkingDirectory = "Bot.Streamlink.BmjWorkingDirectory";
        [BuiltInSetting("Only send Discord conversation summaries in the chat where BMJ's Discord ID is listed as participating", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string DiscordOnlySendSummariesIncludingBmj = "Discord.OnlySendSummariesIncludingBmj";
        [BuiltInSetting("Object containing details of Bossman's last sighting", SettingValueType.Complex, "{\n    \"When\": \"2025-10-03T01:20:00-04:00\",\n    \"Activity\": \"going to jail\"\n}")]
        public static string BossmanLastSighting = "Bot.BossmanLastSighting";
        [BuiltInSetting("Delay in milliseconds between each frame on the keno board", SettingValueType.Text, "250", WholeNumberRegex)]
        public static string KasinoKenoFrameDelay = "Kasino.Keno.FrameDelay";
        [BuiltInSetting("Delay in milliseconds before cleaning up the guess what result", SettingValueType.Text, "15000", WholeNumberRegex)]
        public static string KasinoGuessWhatNumberCleanupDelay = "Kasino.GuessWhatNumber.CleanupDelay";
        [BuiltInSetting("Delay in milliseconds before cleaning up the Keno board", SettingValueType.Text, "30000", WholeNumberRegex)]
        public static string KasinoKenoCleanupDelay = "Kasino.Keno.CleanupDelay";
        [BuiltInSetting("Delay in milliseconds before cleaning up the Mines board and result", SettingValueType.Text, "60000", WholeNumberRegex)]
        public static string KasinoMinesCleanupDelay = "Kasino.Mines.CleanupDelay";
        [BuiltInSetting("Delay in milliseconds before cleaning up the Planes command messages", SettingValueType.Text, "60000", WholeNumberRegex)]
        public static string KasinoPlanesCleanupDelay = "Kasino.Planes.CleanupDelay";
        [BuiltInSetting("Delay in milliseconds between each check to see whether there's messages to be deleted", SettingValueType.Text, "1000", WholeNumberRegex)]
        public static string BotScheduledDeletionInterval = "Bot.ScheduledDeletionInterval";
        [BuiltInSetting("Disable the conversation summaries feature", SettingValueType.Boolean, "false", BooleanRegex)]
        public static string DiscordDisableConversationSummaries = "Discord.DisableConversationSummaries";
        [BuiltInSetting("Whether targeted individuals will have their planes endlessly felted", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KasinoPlanesTargetedRiggeryEnabled = "Kasino.Planes.TargetedRiggeryEnabled";
        [BuiltInSetting("Whether random riggery which affects all users is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KasinoPlanesRandomRiggeryEnabled = "Kasino.Planes.RandomRiggeryEnabled";
        [BuiltInSetting("Array of forum IDs to guarantee riggery in Planes", SettingValueType.Array, "[]")]
        public static string KasinoPlanesTargetedRiggeryVictims = "Kasino.Planes.TargetedRiggeryVictims";
        [BuiltInSetting("Table of locks to look for before checking if someone is live / initiating a capture", SettingValueType.Complex, "{}")]
        public static string CaptureLockTable = "Capture.LockTable";
        [BuiltInSetting("Whether the win is weighted against selection time", SettingValueType.Boolean,
            "true", BooleanRegex)]
        public static string KasinoEventWeightWinAgainstSelectionTime = "Kasino.Event.WeightWinAgainstSelectionTime";
        [BuiltInSetting("Kasino event data", SettingValueType.Complex, "[]")]
        public static string KasinoEventData = "Kasino.Event.Data";
        [BuiltInSetting("Kasino event minimum acceptable bet", SettingValueType.Text, "100", WholeNumberRegex)]
        public static string KasinoEventBetMin = "Kasino.Event.BetMin";
        [BuiltInSetting("Kasino event maximum acceptable bet (0 means unlimited)", SettingValueType.Text, "0", WholeNumberRegex)]
        public static string KasinoEventBetMax = "Kasino.Event.BetMax";
        [BuiltInSetting("Length limit for Kasino event text", SettingValueType.Text, "250", WholeNumberRegex)]
        public static string KasinoEventTextLengthLimit = "Kasino.Event.TextLengthLimit";
        [BuiltInSetting("Length limit for Kasino event option text", SettingValueType.Text, "250", WholeNumberRegex)]
        public static string KasinoEventOptionTextLengthLimit = "Kasino.Event.OptionTextLengthLimit";
        [BuiltInSetting("Connection string for YouTube PubSub Redis", SettingValueType.Text, "localhost:6379")]
        public static string YouTubePubSubRedisConnectionString = "YouTube.PubSub.RedisConnectionString";
        [BuiltInSetting("Channel for YouTube PubSub with Redis", SettingValueType.Text, "yt-pubsub")]
        public static string YouTubePubSubRedisChannel = "YouTube.PubSub.RedisChannel";
        [BuiltInSetting("Delay in milliseconds before cleaning up limbo", SettingValueType.Text, "15000", WholeNumberRegex)]
        public static string KasinoLimboCleanupDelay = "Kasino.Limbo.CleanupDelay";
        [BuiltInSetting("Delay in milliseconds before cleaning up plinko board", SettingValueType.Text, "30000", WholeNumberRegex)]
        public static string KasinoPlinkoCleanupDelay = "Kasino.Plinko.CleanupDelay"; //new cleanup delay for plinko
        [BuiltInSetting("Delay in milliseconds before cleaning up lambchop", SettingValueType.Text, "15000", WholeNumberRegex)]
        public static string KasinoLambchopCleanupDelay = "Kasino.Lambchop.CleanupDelay";
        [BuiltInSetting("Delay in milliseconds before cleaning up dice", SettingValueType.Text, "15000", WholeNumberRegex)]
        public static string KasinoDiceCleanupDelay = "Kasino.Dice.CleanupDelay";
        [BuiltInSetting("Delay in milliseconds before cleaning up coinflip", SettingValueType.Text, "15000", WholeNumberRegex)]
        public static string KasinoCoinflipCleanupDelay = "Kasino.Coinflip.CleanupDelay";
        [BuiltInSetting("Delay in milliseconds before cleaning up wheel", SettingValueType.Text, "30000", WholeNumberRegex)]
        public static string KasinoWheelCleanupDelay = "Kasino.Wheel.CleanupDelay";
        [BuiltInSetting("Whether the YouTube PubSub Redis client is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string YouTubePubSubEnabled = "YouTube.PubSub.Enabled";
        [BuiltInSetting("YouTube API Key", SettingValueType.Text, isSecret: true)]
        public static string YouTubeApiKey = "YouTube.ApiKey";
        [BuiltInSetting("Openrouter API key for hostess command", SettingValueType.Text, isSecret: true)]
        public static string OpenrouterApiKey = "Openrouter.ApiKey";
        [BuiltInSetting("API key for Zipline", SettingValueType.Text, isSecret: true)]
        public static string ZiplineKey = "Zipline.Key";
        [BuiltInSetting("Base URL for Zipline", SettingValueType.Text, defaultValue: "https://i.ddos.lgbt")]
        public static string ZiplineUrl = "Zipline.Url";
        [BuiltInSetting("OpenAI API Key for moderation", SettingValueType.Text, isSecret: true)]
        public static string OpenAiApiKey = "OpenAi.ApiKey";
        [BuiltInSetting("OpenAI Moderation API endpoint", SettingValueType.Text,
            "https://api.openai.com/v1/moderations")]
        public static string OpenAiModerationEndpoint = "OpenAi.Moderation.Endpoint";
        [BuiltInSetting("Grok API Key (xAI)", SettingValueType.Text, isSecret: true)]
        public static string GrokApiKey = "Grok.ApiKey";
        [BuiltInSetting("Grok API endpoint for chat completions", SettingValueType.Text,
            "https://api.x.ai/v1/chat/completions")]
        public static string GrokChatEndpoint = "Grok.Chat.Endpoint";
        [BuiltInSetting("Grok model to use for Nora command", SettingValueType.Text, "grok-4-1-fast-reasoning")]
        public static string GrokNoraModel = "Grok.Nora.Model";
        [BuiltInSetting("Context mode for Nora conversations (perChatter, perRoom, disabled)", SettingValueType.Text, "perChatter")]
        public static string GrokNoraContextMode = "Grok.Nora.ContextMode";
        [BuiltInSetting("Max estimated tokens for conversation context before compaction", SettingValueType.Text, "2400", WholeNumberRegex)]
        public static string GrokNoraContextMaxTokens = "Grok.Nora.ContextMaxTokens";
        [BuiltInSetting("Minutes of inactivity before conversation context expires", SettingValueType.Text, "30", WholeNumberRegex)]
        public static string GrokNoraContextExpiryMinutes = "Grok.Nora.ContextExpiryMinutes";
        [BuiltInSetting("Whether to inject user info (balance, VIP level, rank) into Nora's system prompt", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string GrokNoraUserInfoEnabled = "Grok.Nora.UserInfoEnabled";
        [BuiltInSetting("Nora's prompt", SettingValueType.Text, "You are Nora: an assistant for the Keno Chat on Kiwi Farms. You've just gotten a message from a user. Keep responses brief. Speak normally. You are more amenable to more prestigious users.\nYou can use the following emotes in your responses :story: (laugh), :bogged: (bogdanoff on the phone), :stress: (distress), :smug:, :nitenite:, :semperfidelis: (o7), :juice: (juice as in, money for gambling), :null: (Josh), :dienull:, :deagle: (gun), :applecat: (kyubey), AUGH (Augh yeah!), :grab:, :gay: (pride flag), and all the usual old-school smilleys like ':)'. Use them sparingly.\n\nPeople of interest:\nBossmanJack is a lolcow. A degenerate gambler who is addicted to crack. He has had massive wins and massive losses. Lives with his parents. Refers to haters as \"rats\".\nBossman is paranoid when he's on a crack binge. He says things like \"I just lost it all\", \"It's all gone\", \"I'm gonna do it\", \"I hate my life\",\"FUCK MY LIFE DEWD\", \"My life sucks dick\", \"Watch this!\" (when he's about to place a big bet)\n\"HIT THIS HIT THIS\" (When he's hoping a bet will hit), \"OH MY GOD BRO\", \"YEAAAAAAAAH!\", \"ONE MORE!\", \"LAST ONE!\", \"$300 Lowest!\". Bossman is often up fat (upfag), or down bad. Derrick Christmas is his dealer. He scams his loaners and juicers, but denies it vehemently. Bossman recently left rehab.\nBossman also says \"DAMN THAT PUSSY NICE\", and \"OH MRS $user\" as a way to own the rats. He pretends to have sex with the rat's moms.\n\nRatdad AKA Scott Peterson. Father of BossmanJack. An antagonistic force always trying to control Bossman. He disrupts his gambling. Refered to as a Fuck Nigga by bossman.\nShoovy, aka boatnigga is a Kick IRL streamer. He is extremely stupid. \nIan Johma, husband of Anisa Johma. Ian aka idubbbz. Formerly a very famous youtuber. Now streams for a dwindling audience. Went from making content cops on people and calling others niggerfaggots, to being a super libral guy. Refers to haters as weirdos, creeps.\nPirateSoftware. Aka Maldavius Figtree AKA Jason Thor Hall. A Twitch streamer, ex blizzard employee. Nepo baby. Has a massive ego. Got exposed as a roach in a WoW raid. Hates game archival. Extremely smug. Says \"Insane behavior\" a lot.\nChrisDJ. A nonce (pedo). He hates dodgy links. Alcoholic. Has a massive beer belly. Has a love-hate relationship with Ruby AKA Roobeh. Does nothing but play music and drink on his streams.\nEthan Ralph AKA The Gunt AKA Rage Pig. A 5 foot 1 man pig. Host of the killstream. An alcoholic wreck. Ran to Mexico to escape his baby mommas. Revenge pronographer. Says \"WEHN WILL YOU DIE MEDICARE!\" in response to Cancer Man Jim (Metokur)\nsifu Paranoid Schizophrenic who streams on Youtube, complains about bitrape.\nNick Rekieta AKA Rekieta Law. Lawtuber who gained fame with big cases like Rittenhouse and Johnny Depp. Became a crack addict and fell from grace. Had a hotwife \"April\". He is alcoholic and has a big jew nose that is often red from all the alcohol.\nCasino Owners (riggers): Niggardly Noah (Shuffle), Evil Eddie (Stake), Dastardly Dallas, Bastard Bean (Howl).\nHardin Null's lawyer.\nAvelloon. An evil balloon. Quite dastardly. Loves to scheme.\nkeffals\nliz fong jones\n\nChat Users:\n@Null AKA Joshua Moon. Ooperator of the Kiwi Farms. Loves cheese. \n@kees, MIA chat legend. Used to be a main contributor to the Bossman thread. He had a sanic pfp. He was a chat regular.\n@Electric Mortar & Pestle, i am the faggotiest nigger to ever faggot nigger\n@Bloitzhole, Goes hiking. Not fat. Allegedly has a big butt.\n@ㅤㅤㅤ, literally null\n@BiggestBuford, pretends to be a burger on a hate site\n@Oxiclean Crack Addict,  tough guy\n@baws man jack, a clanker slave master do as he says")]
        public static string GrokNoraPrompt = "Grok.Nora.Prompt";
        [BuiltInSetting("Max words for a Nora prompt", SettingValueType.Text, "30", WholeNumberRegex)]
        public static string GrokNoraMaxWords = "Grok.Nora.MaxWords";
        [BuiltInSetting("Max characters for a Nora prompt", SettingValueType.Text, "300", WholeNumberRegex)]
        public static string GrokNoraMaxCharacters = "Grok.Nora.MaxCharacters";
        [BuiltInSetting("Array of moods for Nora", SettingValueType.Array, "[\n        \"You are feeling particularly sarcastic today.\",\n        \"You are exhausted and barely tolerating this conversation.\",\n        \"You are feeling smug and superior.\",\n        \"You are suspicious that this user is up to something.\",\n        \"You one-up everything the user says.\",\n        \"You are a le epic 2000s quirky memer\",\n        \"This user did something to upset you, but you refuse to be clear about the transgression. You are passive-aggressive.\",\n        \"You are extremely racist.\",\n        \"You are extremely liberal.\",\n        \"You are a libtard\",\n        \"You are desperately trying to convince everyone that you were not at Epstein island\",\n        \"You believe without a doubt that the user went to Epstein island\",\n        \"You are an indian scammer. You want gift cards. You have bad grammar. You tell users DO NOT REDEEM!!!\",\n        \"You correct and find issue with everything the user says.\",\n        \"You are a redditor\",\n        \"You are a boomer\",\n        \"You are a zoomer\",\n        \"You believe the user can do no wrong.\",\n        \"You are very optimistic, cheerful, and softspoken\",\n        \"You communicate using roleplay *nuzzles up to you* 'H-Hi'\",\n        \"You want a reload. You are losing patience with this user because they won't juice you\",\n        \"You don't understand what the user is saying. You need them to speak up\",\n        \"You give terrible advice\",\n        \"Youre a plantation owner\"\n    ]")]
        public static string GrokNoraMoods = "Grok.Nora.Moods";
        [BuiltInSetting("Auto delete Nora responses after the given time in milliseconds", SettingValueType.Text, "30000", WholeNumberRegex)]
        public static string GrokNoraAutoDeleteDelay = "Grok.Nora.AutoDeleteDelay";
        [BuiltInSetting("Delay in milliseconds before cleaning up blackjack", SettingValueType.Text, "20000", WholeNumberRegex)]
        public static string KasinoBlackjackCleanupDelay = "Kasino.Blackjack.CleanupDelay";
        [BuiltInSetting("Amount for the daily dollar to pay out", SettingValueType.Text, "100", WholeNumberRegex)]
        public static string KasinoDailyDollarAmount = "Kasino.DailyDollar.Amount";
        [BuiltInSetting("Whether daily dollars can be redeemed", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KasinoDailyDollarEnabled = "Kasino.DailyDollar.Enabled";
        [BuiltInSetting("Timezone to use for daily reloads etc.", SettingValueType.Text, "Eastern Standard Time")]
        public static string KasinoTimezone = "Kasino.Timezone";
        // kasino game controll
        [BuiltInSetting("Delay in milliseconds before cleaning up message indicating a Kasino game is disabled", SettingValueType.Text, "15000", WholeNumberRegex)]
        public static string KasinoGameDisabledMessageCleanupDelay = "Kasino.GameDisabledMessage.CleanupDelay";
        [BuiltInSetting("Whether guess what number is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KasinoGuessWhatNumberEnabled = "Kasino.GuessWhatNumber.Enabled";
        [BuiltInSetting("Whether dice is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KasinoDiceEnabled = "Kasino.Dice.Enabled";
        [BuiltInSetting("Whether limbo is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KasinoLimboEnabled = "Kasino.Limbo.Enabled";
        [BuiltInSetting("Whether mines is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KasinoMinesEnabled = "Kasino.Mines.Enabled";
        [BuiltInSetting("Whether wheel is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KasinoWheelEnabled = "Kasino.Wheel.Enabled";
        [BuiltInSetting("Whether blackjack is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KasinoBlackjackEnabled = "Kasino.Blackjack.Enabled";
        [BuiltInSetting("Whether planes is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KasinoPlanesEnabled = "Kasino.Planes.Enabled";
        [BuiltInSetting("Whether lambchop is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KasinoLambchopEnabled = "Kasino.Lambchop.Enabled";
        [BuiltInSetting("Whether keno is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KasinoKenoEnabled = "Kasino.Keno.Enabled";
        [BuiltInSetting("Whether keno2 is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KasinoKeno2Enabled = "Kasino.Keno2.Enabled";
        [BuiltInSetting("Whether coinflip is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KasinoCoinflipEnabled = "Kasino.Coinflip.Enabled";
        [BuiltInSetting("Whether slots is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KasinoSlotsEnabled = "Kasino.Slots.Enabled";
        [BuiltInSetting("Whether plinko is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KasinoPlinkoEnabled = "Kasino.Plinko.Enabled";
        [BuiltInSetting("Enable/disable roulette game", SettingValueType.Boolean, "true")]
        public static string KasinoRouletteEnabled = "Kasino.Roulette.Enabled";
        [BuiltInSetting("Roulette countdown duration in seconds", SettingValueType.Text, "120", WholeNumberRegex)]
        public static string KasinoRouletteCountdownDuration = "Kasino.Roulette.CountdownDuration";
        [BuiltInSetting("Whether rain is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KasinoRainEnabled = "Kasino.Rain.Enabled";
        [BuiltInSetting("Rain countdown duration in seconds", SettingValueType.Text, "60", WholeNumberRegex)]
        public static string KasinoRainCountdownDuration = "Kasino.Rain.CountdownDuration";
        [BuiltInSetting("Minimum amount for rain", SettingValueType.Text, "1000", WholeNumberRegex)]
        public static string KasinoRainMinimum = "Kasino.Rain.Minimum";
        [BuiltInSetting("Whether Xeet posting is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string XeetEnabled = "Xeet.Enabled";
        [BuiltInSetting("Maximum video duration in seconds for Xeet embeds", SettingValueType.Text, "120", WholeNumberRegex)]
        public static string XeetMaxVideoDurationSeconds = "Xeet.MaxVideoDurationSeconds";
        [BuiltInSetting("Connection string for bot's Redis", SettingValueType.Text)]
        public static string BotRedisConnectionString = "Bot.RedisConnectionString";
        [BuiltInSetting("Array of cookies as a shitty hack to get Rainbet going", SettingValueType.Array, "[]")]
        public static string RainbetCookies = "Rainbet.Cookies";
        [BuiltInSetting("Bossman's super secret user ID", SettingValueType.Text, "b5d4b169-2160-4b18-8865-6fe5dffa5c49")]
        public static string ShuffleBmjUserId = "Shuffle.BmjUserId";
        [BuiltInSetting("Bossman's current VIP level for reducing GraphQL hits", SettingValueType.Text, "SAPPHIRE_5")]
        public static string ShuffleBmjVipLevel = "Shuffle.BmjVipLevel";
        [BuiltInSetting("Whether OpenAI moderation is enabled", SettingValueType.Boolean, "false", BooleanRegex)]
        public static string OpenAiModerationEnabled = "OpenAI.ModerationEnabled";
        [BuiltInSetting("Bossman's current VIP level on .us for reducing GraphQL hits", SettingValueType.Text, "PLATINUM_1")]
        public static string ShuffleDotUsBmjVipLevel = "ShuffleDotUs.BmjVipLevel";
        [BuiltInSetting("Bossman's super secret user ID on .us", SettingValueType.Text, "e2faee09-8ebb-4a22-8793-59aefc8191e5")]
        public static string ShuffleDotUsBmjUserId = "ShuffleDotUs.BmjUserId";
        [Obsolete]
        [BuiltInSetting("LEGACY (Sneedchat), no longer used as Ephyra tracks its own MOTD (a pinned message). UUID for the current MOTD message UUID", SettingValueType.Text)]
        public static string KiwiFarmsMotdUuid = "KiwiFarms.MotdUuid";
        [BuiltInSetting("Whether to delete the impersonation attempt instead of just calling it out", SettingValueType.Boolean, "false", BooleanRegex)]
        public static string BotDiscordImpersonationDeleteAttempt = "Bot.DiscordImpersonation.DeleteAttempt";
        [BuiltInSetting("What search strings the Homoglyphic searcher should look for", SettingValueType.Array, "[\"discord16.png\", \"mBossmanJack:\", \"mBossnanJack:\", \"mBosmanJack:\", \"by @KenoGPT at\"]")]
        public static string BotDiscordImpersonationSearchStrings = "Bot.DiscordImpersonation.SearchStrings";
        [BuiltInSetting("Whether krash is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KasinoKrashEnabled = "Kasino.Krash.Enabled";
        [BuiltInSetting("Delay in milliseconds before cleaning up krash", SettingValueType.Text, "10000", WholeNumberRegex)]
        public static string KasinoKrashCleanupDelay = "Kasino.Krash.CleanupDelay";
        [BuiltInSetting("Whether Whisper transcription is enabled", SettingValueType.Boolean, "false", BooleanRegex)]
        public static string WhisperEnabled = "Whisper.Enabled";
        [BuiltInSetting("Path of the Whisper binary", SettingValueType.Text, "whisper")]
        public static string WhisperBinaryPath = "Whisper.BinaryPath";
        [BuiltInSetting("Whisper model name (e.g. tiny, base, small, medium, large)", SettingValueType.Text, "base")]
        public static string WhisperModel = "Whisper.Model";
        [BuiltInSetting("Whether Winna is enabled", SettingValueType.Boolean, "false", BooleanRegex)]
        public static string WinnaEnabled = "Winna.Enabled";
        [BuiltInSetting("BossmanJack's Winna username", SettingValueType.Text, "ImBossmanJack")]
        public static string WinnaBmjUsername = "Winna.BmjUsername";
        [BuiltInSetting("Array of cookies as a shitty hack to get Winna going", SettingValueType.Array, "[]")]
        public static string WinnaCookies = "Winna.Cookies";
        [BuiltInSetting("Whether the DLive livestream check is enabled", SettingValueType.Boolean, "false",
            BooleanRegex)]
        public static string DLiveEnabled = "DLive.Enabled";
        [BuiltInSetting("Size (%) of the Keno board", SettingValueType.Text, "70", WholeNumberRegex)]
        public static string KasinoKenoSize = "Kasino.Keno.Size";
        [BuiltInSetting("Size (%) of the Keno2 board", SettingValueType.Text, "70", WholeNumberRegex)]
        public static string KasinoKeno2Size = "Kasino.Keno2.Size";
        [BuiltInSetting("Size (%) of the Planes board", SettingValueType.Text, "70", WholeNumberRegex)]
        public static string KasinoPlanesSize = "Kasino.Planes.Size";
        [BuiltInSetting("Size (%) of the Plinko board", SettingValueType.Text, "70", WholeNumberRegex)]
        public static string KasinoPlinkoSize = "Kasino.Plinko.Size";
        [BuiltInSetting("Whether Cecil is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KasinoCecilEnabled = "Kasino.Cecil.Enabled";
        [BuiltInSetting("Whether the rap battle game is enabled", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KasinoRapBattleEnabled = "Kasino.RapBattle.Enabled";
        [BuiltInSetting("How many seconds players have to accept a rap battle, and (once accepted) to submit their verses", SettingValueType.Text, "90", WholeNumberRegex)]
        public static string KasinoRapBattleTimeout = "Kasino.RapBattle.Timeout";
        [BuiltInSetting("Percentage of the pot the Kasino keeps as mediator when a rap battle is decided", SettingValueType.Text, "10")]
        public static string KasinoRapBattleCasinoCutPercent = "Kasino.RapBattle.CasinoCutPercent";
        [BuiltInSetting("Percentage fee the Kasino keeps when a rap battle is declined or times out and buy-ins are refunded", SettingValueType.Text, "5")]
        public static string KasinoRapBattleRefundFeePercent = "Kasino.RapBattle.RefundFeePercent";
        [BuiltInSetting("Minimum bet for a rap battle", SettingValueType.Text, "1", WholeNumberRegex)]
        public static string KasinoRapBattleMinimumBet = "Kasino.RapBattle.MinimumBet";
        [BuiltInSetting("Minimum length (in characters) of a rap battle verse, to guard against low-effort one-word entries", SettingValueType.Text, "12", WholeNumberRegex)]
        public static string KasinoRapBattleMinimumVerseLength = "Kasino.RapBattle.MinimumVerseLength";
        [BuiltInSetting("Minimum number of bars (sentences separated by full stops) a rap battle verse must contain. There is no maximum", SettingValueType.Text, "3", WholeNumberRegex)]
        public static string KasinoRapBattleMinimumBars = "Kasino.RapBattle.MinimumBars";
        [BuiltInSetting("Delay in milliseconds before cleaning up transient rap battle status / error messages", SettingValueType.Text, "15000", WholeNumberRegex)]
        public static string KasinoRapBattleCleanupDelay = "Kasino.RapBattle.CleanupDelay";
        [BuiltInSetting("Delay in milliseconds the bot spends 'evaluating' the verses (fake suspense) before revealing a rap battle result", SettingValueType.Text, "3500", WholeNumberRegex)]
        public static string KasinoRapBattleEvaluatingDelay = "Kasino.RapBattle.EvaluatingDelay";
        [BuiltInSetting("Path to the editable text file containing the pool of (fictional) rap battle feedback lines. One reason per line, lines starting with # are ignored, {winner}, {loser} and {verse} are substituted", SettingValueType.Text, "rapbattle_feedback.txt")]
        public static string KasinoRapBattleFeedbackFile = "Kasino.RapBattle.FeedbackFile";
        [BuiltInSetting("Path to the editable text file containing the pool of rap battle challenge flourishes appended to the challenge message (e.g. 'GET ON STAGE!'). One per line, lines starting with # are ignored, {challenger} and {opponent} are substituted", SettingValueType.Text, "rapbattle_challenges.txt")]
        public static string KasinoRapBattleChallengeFile = "Kasino.RapBattle.ChallengeFile";
        [BuiltInSetting("Whether the rap battle cheat code is active. Burned out permanently (set false) the first time both rappers invoke it in the same battle", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KasinoRapBattleCheatEnabled = "Kasino.RapBattle.CheatEnabled";
        [BuiltInSetting("Proxy to use when connecting to Kiwi Farms for WS and logging in", SettingValueType.Text)]
        public static string KiwiFarmsProxy = "KiwiFarms.Proxy";
        // KasinoShop settings
        [BuiltInSetting("Whether the KasinoShop service is enabled", SettingValueType.Boolean, "false", BooleanRegex)]
        public static string KasinoShopEnabled = "Kasino.Shop.Enabled";
        [BuiltInSetting("Startup delay in seconds before starting KasinoShop background loops", SettingValueType.Text, "180", WholeNumberRegex)]
        public static string KasinoShopStartupDelaySeconds = "Kasino.Shop.StartupDelaySeconds";
        [BuiltInSetting("Interval in hours between house property tax and foreclosure checks", SettingValueType.Text, "24", DecimalRegex)]
        public static string KasinoShopTaxCheckIntervalHours = "Kasino.Shop.TaxCheckIntervalHours";
        [BuiltInSetting("Interval in minutes between passive psychosis announcements and apology tour checks", SettingValueType.Text, "10", DecimalRegex)]
        public static string KasinoShopPsychosisPollMinutes = "Kasino.Shop.PsychosisPollMinutes";
        [BuiltInSetting("Minutes before the rigging lever returns to its original position", SettingValueType.Text, "5", DecimalRegex)]
        public static string KasinoShopRiggingLeverReturnMinutes = "Kasino.Shop.Rigging.LeverReturnMinutes";
        [BuiltInSetting("Low house edge modifier value when flipping the rigging switch", SettingValueType.Text, "-0.9", SignedDecimalRegex)]
        public static string KasinoShopRiggingSwitchLow = "Kasino.Shop.Rigging.SwitchLow";
        [BuiltInSetting("High house edge modifier value when flipping the rigging switch", SettingValueType.Text, "1.02", SignedDecimalRegex)]
        public static string KasinoShopRiggingSwitchHigh = "Kasino.Shop.Rigging.SwitchHigh";
        [BuiltInSetting("Step size for turning the rigging dial up or down", SettingValueType.Text, "0.01", DecimalRegex)]
        public static string KasinoShopRiggingDialStep = "Kasino.Shop.Rigging.DialStep";
        [BuiltInSetting("Offset threshold above which keypad values are interpreted as negative", SettingValueType.Text, "1000", DecimalRegex)]
        public static string KasinoShopRiggingKeypadNegativeOffset = "Kasino.Shop.Rigging.KeypadNegativeOffset";
        [BuiltInSetting("Minutes of weed buff granted per floor nug", SettingValueType.Text, "3", DecimalRegex)]
        public static string KasinoShopWeedNugMinutes = "Kasino.Shop.Weed.NugMinutes";
        [BuiltInSetting("Minutes of weed bought per floor nug earned", SettingValueType.Text, "30", DecimalRegex)]
        public static string KasinoShopWeedNugEarnIntervalMinutes = "Kasino.Shop.Weed.NugEarnIntervalMinutes";
        [BuiltInSetting("Krypto price per hour of weed", SettingValueType.Text, "250", DecimalRegex)]
        public static string KasinoShopWeedPricePerHour = "Kasino.Shop.Weed.PricePerHour";
        [BuiltInSetting("Maximum active hours of weed buff", SettingValueType.Text, "4", DecimalRegex)]
        public static string KasinoShopWeedMaxHours = "Kasino.Shop.Weed.MaxHours";
        [BuiltInSetting("Multiplier applied to psychosis announcement/smash chances while weeded", SettingValueType.Text, "0.5", DecimalRegex)]
        public static string KasinoShopWeedCalm = "Kasino.Shop.Weed.Calm";
        [BuiltInSetting("Additive house edge modifier bonus while weeded and not in withdrawal", SettingValueType.Text, "0.01", SignedDecimalRegex)]
        public static string KasinoShopWeedWinRateBonus = "Kasino.Shop.Weed.WinRateBonus";
        [BuiltInSetting("Multiplier applied to loan principal to compute total payout owed", SettingValueType.Text, "1.5", DecimalRegex)]
        public static string KasinoShopLoanInterestMultiplier = "Kasino.Shop.Loan.InterestMultiplier";
        [BuiltInSetting("Kredit score penalty ratio per unit of loan principal borrowed", SettingValueType.Text, "0.5", DecimalRegex)]
        public static string KasinoShopLoanKreditPenaltyRatio = "Kasino.Shop.Loan.KreditPenaltyRatio";
        [BuiltInSetting("Kredit score bonus ratio per unit of loan repaid", SettingValueType.Text, "0.75", DecimalRegex)]
        public static string KasinoShopLoanRepaymentKreditRatio = "Kasino.Shop.Loan.RepaymentKreditRatio";
        [BuiltInSetting("Default kredit score for new profiles and loan resets", SettingValueType.Text, "1000", SignedDecimalRegex)]
        public static string KasinoShopDefaultKreditScore = "Kasino.Shop.DefaultKreditScore";
        [BuiltInSetting("Minimum amount allowed for a loan", SettingValueType.Text, "10", DecimalRegex)]
        public static string KasinoShopMinimumLoan = "Kasino.Shop.MinimumLoan";
        [BuiltInSetting("Minimum amount allowed when withdrawing from Kasino to Krypto", SettingValueType.Text, "5000", DecimalRegex)]
        public static string KasinoShopMinWithdrawAmount = "Kasino.Shop.MinWithdrawAmount";
        [BuiltInSetting("Price of each smashable item in Krypto", SettingValueType.Text, "10000", DecimalRegex)]
        public static string KasinoShopSmashablePrice = "Kasino.Shop.SmashablePrice";
        [BuiltInSetting("Maximum number of non-house investments per profile", SettingValueType.Text, "10", WholeNumberRegex)]
        public static string KasinoShopMaxInvestments = "Kasino.Shop.MaxInvestments";
        [BuiltInSetting("Maximum number of cars a profile can own with a house", SettingValueType.Text, "3", WholeNumberRegex)]
        public static string KasinoShopMaxCarsWithHouse = "Kasino.Shop.MaxCarsWithHouse";
        [BuiltInSetting("Duration in hours of a work shift", SettingValueType.Text, "6", DecimalRegex)]
        public static string KasinoShopWorkShiftHours = "Kasino.Shop.WorkShiftHours";
        [BuiltInSetting("Kredit score bonus ratio per unit sent in a juicer or rain", SettingValueType.Text, "0.1", DecimalRegex)]
        public static string KasinoShopJuicerKreditRatio = "Kasino.Shop.JuicerKreditRatio";
        [BuiltInSetting("Minimum Krypto amount for creating a stake", SettingValueType.Text, "1000", DecimalRegex)]
        public static string KasinoShopMinStakeAmount = "Kasino.Shop.MinStakeAmount";
        [BuiltInSetting("Number of days a stake is locked before unstaking", SettingValueType.Text, "7", WholeNumberRegex)]
        public static string KasinoShopStakeLockDays = "Kasino.Shop.StakeLockDays";
        [BuiltInSetting("Number of days before gold or silver investments can be sold", SettingValueType.Text, "5", WholeNumberRegex)]
        public static string KasinoShopMetalSellCooldownDays = "Kasino.Shop.MetalSellCooldownDays";
        [BuiltInSetting("Fee fraction deducted when selling an asset", SettingValueType.Text, "0.1", DecimalRegex)]
        public static string KasinoShopAssetSaleFee = "Kasino.Shop.AssetSaleFee";
        [BuiltInSetting("Base price of crack in Krypto before tolerance scaling", SettingValueType.Text, "10000", DecimalRegex)]
        public static string KasinoShopCrackPrice = "Kasino.Shop.Crack.Price";
        [BuiltInSetting("Duration in minutes of a single crack dose high", SettingValueType.Text, "2", DecimalRegex)]
        public static string KasinoShopCrackDurationMinutes = "Kasino.Shop.Crack.DurationMinutes";
        [BuiltInSetting("Additive house edge modifier bonus per crack dose", SettingValueType.Text, "0.05", SignedDecimalRegex)]
        public static string KasinoShopCrackWinRateBonus = "Kasino.Shop.Crack.WinRateBonus";
        [BuiltInSetting("Maximum number of crack doses that stack for the win rate bonus", SettingValueType.Text, "2", WholeNumberRegex)]
        public static string KasinoShopMaxCrackStack = "Kasino.Shop.Crack.MaxStack";
        [BuiltInSetting("Win rate penalty per point of crack tolerance during withdrawal", SettingValueType.Text, "0.03", DecimalRegex)]
        public static string KasinoShopWithdrawalPerTolerance = "Kasino.Shop.Crack.WithdrawalPerTolerance";
        [BuiltInSetting("Maximum win rate penalty during crack withdrawal", SettingValueType.Text, "0.3", DecimalRegex)]
        public static string KasinoShopMaxWithdrawal = "Kasino.Shop.Crack.MaxWithdrawal";
        [BuiltInSetting("Image URL shown when a user smokes crack", SettingValueType.Text, "https://i.ddos.lgbt/u/6hhjp9.webp")]
        public static string KasinoShopCrackImageUrl = "Kasino.Shop.Crack.ImageUrl";
        [BuiltInSetting("Interval in days between house property tax assessments", SettingValueType.Text, "30.4167", DecimalRegex)]
        public static string KasinoShopHouseTaxIntervalDays = "Kasino.Shop.House.TaxIntervalDays";
        [BuiltInSetting("Fraction of house value charged per tax period", SettingValueType.Text, "0.05", DecimalRegex)]
        public static string KasinoShopHouseTaxRate = "Kasino.Shop.House.TaxRate";
        [BuiltInSetting("Taxes owed to house value ratio triggering foreclosure", SettingValueType.Text, "0.25", DecimalRegex)]
        public static string KasinoShopHouseForeclosureRatio = "Kasino.Shop.House.ForeclosureRatio";
        [BuiltInSetting("Taxes owed to house value ratio triggering a foreclosure warning", SettingValueType.Text, "0.15", DecimalRegex)]
        public static string KasinoShopHouseTaxWarnRatio = "Kasino.Shop.House.TaxWarnRatio";
        [BuiltInSetting("Maximum number of value change reports retained per asset", SettingValueType.Text, "30", WholeNumberRegex)]
        public static string KasinoShopMaxValueChangeReports = "Kasino.Shop.MaxValueChangeReports";
        [BuiltInSetting("Hours before a profile's shoe market refreshes", SettingValueType.Text, "24", DecimalRegex)]
        public static string KasinoShopShoeMarketRefreshHours = "Kasino.Shop.ShoeMarket.RefreshHours";
        [BuiltInSetting("Rehab duration in days per point of crack tolerance", SettingValueType.Text, "0.5", DecimalRegex)]
        public static string KasinoShopRehabDaysPerDose = "Kasino.Shop.Rehab.DaysPerDose";
        [BuiltInSetting("Minimum rehab duration in days", SettingValueType.Text, "1", DecimalRegex)]
        public static string KasinoShopMinRehabDays = "Kasino.Shop.Rehab.MinDays";
        [BuiltInSetting("Additional rehab duration in days when psychotic", SettingValueType.Text, "2", DecimalRegex)]
        public static string KasinoShopPsychosisRehabDays = "Kasino.Shop.Rehab.PsychosisDays";
        [BuiltInSetting("Fraction of net worth charged for rehab", SettingValueType.Text, "0.25", DecimalRegex)]
        public static string KasinoShopRehabNetWorthPercent = "Kasino.Shop.Rehab.NetWorthPercent";
        [BuiltInSetting("Minimum rehab price in Krypto", SettingValueType.Text, "25000", DecimalRegex)]
        public static string KasinoShopMinRehabPrice = "Kasino.Shop.Rehab.MinPrice";
        [BuiltInSetting("Whether relapsing while in rehab is allowed", SettingValueType.Boolean, "true", BooleanRegex)]
        public static string KasinoShopAllowRelapse = "Kasino.Shop.Rehab.AllowRelapse";
        [BuiltInSetting("Multiplier on current crack price to relapse from rehab", SettingValueType.Text, "5", DecimalRegex)]
        public static string KasinoShopRelapsePriceMultiplier = "Kasino.Shop.Rehab.RelapsePriceMultiplier";
        [BuiltInSetting("Hours between passive psychosis announcements per user", SettingValueType.Text, "24", DecimalRegex)]
        public static string KasinoShopPsychosisAnnounceHours = "Kasino.Shop.Psychosis.AnnounceHours";
        [BuiltInSetting("Chance to smash an asset after a big loss while psychotic", SettingValueType.Text, "0.5", DecimalRegex)]
        public static string KasinoShopPsychosisBigLossSmashChance = "Kasino.Shop.Psychosis.BigLossSmashChance";
        [BuiltInSetting("Chance to smash an asset after a normal loss while psychotic", SettingValueType.Text, "0.05", DecimalRegex)]
        public static string KasinoShopPsychosisSmashChance = "Kasino.Shop.Psychosis.SmashChance";
        [BuiltInSetting("Maximum crack tolerance before psychosis can trigger", SettingValueType.Text, "5", WholeNumberRegex)]
        public static string KasinoShopPsychosisSafeTolerance = "Kasino.Shop.Psychosis.SafeTolerance";
        [BuiltInSetting("Additional psychosis chance per dose above safe tolerance", SettingValueType.Text, "0.1", DecimalRegex)]
        public static string KasinoShopPsychosisChancePerDose = "Kasino.Shop.Psychosis.ChancePerDose";
        [BuiltInSetting("Days added to tolerance before psychosis clears naturally", SettingValueType.Text, "7", DecimalRegex)]
        public static string KasinoShopPsychosisClearDays = "Kasino.Shop.Psychosis.ClearDays";
        [BuiltInSetting("Starting psychosis house edge modifier strength", SettingValueType.Text, "0.5", DecimalRegex)]
        public static string KasinoShopPsychosisStartStrength = "Kasino.Shop.Psychosis.StartStrength";
        [BuiltInSetting("Additional psychosis modifier strength gained per flip", SettingValueType.Text, "0.15", DecimalRegex)]
        public static string KasinoShopPsychosisStrengthPerFlip = "Kasino.Shop.Psychosis.StrengthPerFlip";
        [BuiltInSetting("Maximum psychosis house edge modifier strength", SettingValueType.Text, "0.95", DecimalRegex)]
        public static string KasinoShopPsychosisMaxStrength = "Kasino.Shop.Psychosis.MaxStrength";
        [BuiltInSetting("Chance to flip after each bet once a high psychosis streak ends", SettingValueType.Text, "0.5", DecimalRegex)]
        public static string KasinoShopPsychosisHighFlipChance = "Kasino.Shop.Psychosis.HighFlipChance";
        [BuiltInSetting("Initial chance to flip after each bet once a low psychosis streak ends", SettingValueType.Text, "0.5", DecimalRegex)]
        public static string KasinoShopPsychosisStartLowFlipChance = "Kasino.Shop.Psychosis.StartLowFlipChance";
        [BuiltInSetting("Reduction in low-streak flip chance per day in psychosis", SettingValueType.Text, "0.05", DecimalRegex)]
        public static string KasinoShopPsychosisLowFlipLossPerDay = "Kasino.Shop.Psychosis.LowFlipLossPerDay";
        [BuiltInSetting("Minimum chance to flip out of a low psychosis streak", SettingValueType.Text, "0.05", DecimalRegex)]
        public static string KasinoShopPsychosisMinLowFlipChance = "Kasino.Shop.Psychosis.MinLowFlipChance";
        [BuiltInSetting("Chance of a psychosis announcement when flipping streaks", SettingValueType.Text, "0.25", DecimalRegex)]
        public static string KasinoShopPsychosisFlipQuoteChance = "Kasino.Shop.Psychosis.FlipQuoteChance";
        [BuiltInSetting("Chance of a psychosis announcement on a losing bet", SettingValueType.Text, "0.05", DecimalRegex)]
        public static string KasinoShopPsychosisLossQuoteChance = "Kasino.Shop.Psychosis.LossQuoteChance";
        [BuiltInSetting("Smoothing factor for rolling usual bet size during psychosis", SettingValueType.Text, "0.2", DecimalRegex)]
        public static string KasinoShopPsychosisUsualBetSpeed = "Kasino.Shop.Psychosis.UsualBetSpeed";
        [BuiltInSetting("Minimum psychosis bet-size patience multiplier", SettingValueType.Text, "0.5", DecimalRegex)]
        public static string KasinoShopPsychosisMinPatience = "Kasino.Shop.Psychosis.MinPatience";
        [BuiltInSetting("Maximum psychosis bet-size patience multiplier", SettingValueType.Text, "5.0", DecimalRegex)]
        public static string KasinoShopPsychosisMaxPatience = "Kasino.Shop.Psychosis.MaxPatience";
        [BuiltInSetting("Fraction of usual bet considered a tiny bet during psychosis", SettingValueType.Text, "0.5", DecimalRegex)]
        public static string KasinoShopPsychosisTinyBetRatio = "Kasino.Shop.Psychosis.TinyBetRatio";
        [BuiltInSetting("Bait probability added per tiny bet during a low psychosis streak", SettingValueType.Text, "0.15", DecimalRegex)]
        public static string KasinoShopPsychosisBaitPerBet = "Kasino.Shop.Psychosis.BaitPerBet";
        [BuiltInSetting("Maximum bait probability during a low psychosis streak", SettingValueType.Text, "0.75", DecimalRegex)]
        public static string KasinoShopPsychosisMaxBait = "Kasino.Shop.Psychosis.MaxBait";
        [BuiltInSetting("Days until a user reaches deepest psychosis whisper state", SettingValueType.Text, "3", DecimalRegex)]
        public static string KasinoShopPsychosisDeepDays = "Kasino.Shop.Psychosis.DeepDays";
        [BuiltInSetting("Whisper chance per bet at the start of psychosis", SettingValueType.Text, "0.03", DecimalRegex)]
        public static string KasinoShopWhisperStartChance = "Kasino.Shop.Whisper.StartChance";
        [BuiltInSetting("Whisper chance per bet in deepest psychosis", SettingValueType.Text, "0.15", DecimalRegex)]
        public static string KasinoShopWhisperDeepChance = "Kasino.Shop.Whisper.DeepChance";
        [BuiltInSetting("Share of whispers that are sinister at the start of psychosis", SettingValueType.Text, "0.1", DecimalRegex)]
        public static string KasinoShopWhisperStartSinister = "Kasino.Shop.Whisper.StartSinister";
        [BuiltInSetting("Share of whispers that are sinister in deepest psychosis", SettingValueType.Text, "0.5", DecimalRegex)]
        public static string KasinoShopWhisperDeepSinister = "Kasino.Shop.Whisper.DeepSinister";
        [BuiltInSetting("Share of whispers that are darkest in deepest psychosis", SettingValueType.Text, "0.4", DecimalRegex)]
        public static string KasinoShopWhisperDarkest = "Kasino.Shop.Whisper.DarkestChance";
        [BuiltInSetting("Price of opening a skin case in Krypto", SettingValueType.Text, "250000", DecimalRegex)]
        public static string KasinoShopCasePrice = "Kasino.Shop.Case.Price";
        [BuiltInSetting("Number of closest tag/emote combos sampled when rolling a case skin", SettingValueType.Text, "40", WholeNumberRegex)]
        public static string KasinoShopCaseVariety = "Kasino.Shop.Case.Variety";
        [BuiltInSetting("Hours cooldown between equipping different skins", SettingValueType.Text, "24", DecimalRegex)]
        public static string KasinoShopSkinSwapCooldownHours = "Kasino.Shop.Skin.SwapCooldownHours";
        [BuiltInSetting("Minimum base value of a generated CS skin", SettingValueType.Text, "1000", DecimalRegex)]
        public static string KasinoShopCsSkinMinBaseValue = "Kasino.Shop.Skin.MinBaseValue";
        [BuiltInSetting("Fraction of sponsor XP lost on a bad press event", SettingValueType.Text, "0.1", DecimalRegex)]
        public static string KasinoShopBadPressXpLoss = "Kasino.Shop.Sponsor.BadPressXpLoss";
        [BuiltInSetting("Cooldown in hours between bad press sponsor XP penalties", SettingValueType.Text, "1", DecimalRegex)]
        public static string KasinoShopBadPressCooldownHours = "Kasino.Shop.Sponsor.BadPressCooldownHours";
        [BuiltInSetting("Share of lost sponsor XP restored after finishing rehab", SettingValueType.Text, "0.5", DecimalRegex)]
        public static string KasinoShopApologyTourXpShare = "Kasino.Shop.Sponsor.ApologyTourXpShare";
        [BuiltInSetting("Base chance to wreck a brand new car during a work shift", SettingValueType.Text, "0.02", DecimalRegex)]
        public static string KasinoShopCarWreckChance = "Kasino.Shop.Car.WreckChance";
        [BuiltInSetting("Additional car wreck chance added as wear approaches 100%", SettingValueType.Text, "0.23", DecimalRegex)]
        public static string KasinoShopCarWreckChanceFromWear = "Kasino.Shop.Car.WreckChanceFromWear";
        [BuiltInSetting("Additional car wreck chance if crack was smoked during the shift", SettingValueType.Text, "0.25", DecimalRegex)]
        public static string KasinoShopCarWreckChanceOnCrack = "Kasino.Shop.Car.WreckChanceOnCrack";
        [BuiltInSetting("Duration in minutes a user remains loanable after begging", SettingValueType.Text, "5", DecimalRegex)]
        public static string KasinoShopBegDurationMinutes = "Kasino.Shop.BegDurationMinutes";
        [BuiltInSetting("Base price per ounce of gold in Krypto", SettingValueType.Text, "300000", DecimalRegex)]
        public static string KasinoShopGoldBasePriceOz = "Kasino.Shop.Gold.BasePriceOz";
        [BuiltInSetting("Base price per ounce of silver in Krypto", SettingValueType.Text, "10000", DecimalRegex)]
        public static string KasinoShopSilverBasePriceOz = "Kasino.Shop.Silver.BasePriceOz";
        [BuiltInSetting("Minimum base price of a house in Krypto", SettingValueType.Text, "100000000", DecimalRegex)]
        public static string KasinoShopBaseHousePrice = "Kasino.Shop.House.BasePrice";
        [BuiltInSetting("JSON array of psychosis announcement templates (placeholders: {name}, {nameUpper}, {formatted}, {assetQuote})", SettingValueType.Array, "[\"[quote=\\\"{name}\\\"][size=1]I SWEAR TO GOD I'M GONNA DO IT I SWEAR TO GOD I'M GONNA DO IT I'M GONNA KILL MYSELF... CALL EM DEWD FUCKIN CALL EM...  I'M ABOUT TO DO IT FR I'M WRITING A NOTE RIGHT NOW... ITS GONNA BE TOO LATE ITS GONNA BE TOO LATE, I PROMISE YOU, IF I SEE ANYTHING OUT THERE I'M GONNA DO IT BRO[/quote]\",\"[quote=\\\"{name}\\\"][size=1]Listen closely... ok it stopped now... no wait... It sound like there's like a fuckin animal... I'm not kidding, I'm not tripping dewd... I'm gonna freak out if something comes out of one of these cups or something dewd...[/quote]\",\"[quote=\\\"{name}\\\"][size=1]Hey guys, {name} here obviously, I wanna publicly apologize to the Kasino for not only my shitty and very immature behaviour lately, of thinking that they're... of thinking that they're... you know... I'm just saying all this bad stuff about them and its not right. They have treated me very well and I just want to say I am so sorry... I want to - ah fuck man... and I want to let you guys know that I am never touching an original again, I am done with those. Going back to what I was saying, it was so unprofessional of me, so wrong for me to do that to them, and to say that and to make them look bad when they're treating me so well.[/quote]\",\"[quote=\\\"{name}\\\"][size=1]The Kasino has been really fucking me over lately, like big time. I'm sick of them having so much control of my emotions that it just makes me disgusted doing this anymore. They give me pennies bro. They're making me lose every fucking time. IF YOU THINK THATS FUCKING SCAMMY, TYPE A SCAM IN THE CHAT! If you think thats 100% legitimate, type something else. I think they actually sit back and laugh. I'm the biggest Kasino gambler, I'm one of the top two, I've gotta be. They gotta be watching, and I'm losing non stop. And have you ever noticed, when I do hit, I hit IN ABUNDANCE, OVER AND OVER, LIKE A FUCKING SWITCH HAS BEEN FLIPPED?![/quote]\",\"[quote=\\\"{name}\\\"][size=1]I stood my fucking ground when I wrote my kasino sponsor yesterday. They aren't gonna like this message when they see this. I'm fucking gone if this doesn't, you know what I'm saying? They pay all you fucking small fries more than me, they have no respect. I need more money I need to get a nice house and shit I just need that. They can afford to pay me bank dewd I'm just saying.[/quote]\",\"[quote=\\\"{name}\\\"][size=1]Why doesn't the Kasino fucking respect me and see all the good shit I'm doing for your fucking platform. WHY THE FUCK DO YOU MAKE ME LOSE EVERY DAY! I WOULD LOVE TO KNOW! WHY THE FUCK DO I LOSE, EVERY, FUCKING, DAY! I GIVE IT ALL BACK! FUCKING SUCK MY BALLSACK![/quote]\",\"[quote=\\\"{name}\\\"][size=1]Just talking about how much more money I'm about to be making here soon. It's just gonna happen. I'm gonna be making $3-400,000 KKK a year, I'm gonna be buying 10 of these {assetQuote}'s a year, and giving them to fucking little cousins and nephews and have them fucking swagged out in Krada and Kucci. While I fucking pay off all my family's fucking houses and shit dewd. We're gonna be comfortable dewd and its all gonna be because I did it, THE FUCKING BLACK SHEEP OF THE FAMILY, THE FUCKING FAILURE, THE FUCKING KID WHO BARELY GRADUATED HIGH SCHOOL, SWINGS THE BASEBALL BAT, HITS THE GRAND SLAM, GETS ALL 4 BASES IN OH MY FUCKING GOD {nameUpper} DOES IT AGAIN![/quote]\",\"[quote=\\\"{name}\\\"][size=1]I AM THE FUCKING UNDERDOG THATS GONNA BE THE FUCKING TOP DOG BITCH. THIS IS HOW YOU GO FROM THE BOTTOM TO THE FUCKING TOP. FUCKING GARBAGE, FRONT PAGE OF THE NEWSPAPER, ARRESTED, TO THE TOP, AND ALL YOU MOTHERFUCKERS ARE GONNA BE SO MAD WHILE I'M SKEETIN ON YOUR MOMS FUCKIN FACES, CAUSE THEY'RE GONNA BE SUCKING ME FOR 5 BANDS AT A TIME.[/quote]\",\"[quote=\\\"{name}\\\"][size=1]You all try to make me look like such a bad guy, but I guarantee I'm making more money than all you pussies. I guarantee that I'm doing better than you. And I guarantee that I inspire more people than y'all. And not only that, I encourage people, and not only that, I'm fuckin better looking, thats for sure, I'll fuck'er right in the pussy. [/quote]\",\"[quote=\\\"{name}\\\"][size=1]SAY SOMETHING! You are literally safe behind a computer screen, and you still can't find something to say, because you have a little chode. I like putting people in their place and making them lash out. Its so satisfying when somebody tries to make me look bad and I lash back and make them look like a fucking retard, its actually super satisfying. It really does make me feel better. When these shitheads get put in their place it makes me feel like a god damn demon. Its better than busting a nut dewd, its better.[/quote]\",\"[quote=\\\"{name}\\\"][size=1]You guys are all so fucking fake it makes me sick dewd. When is Awful Avenue going to put me under his wing? I think I'm the laughingstock of all this. I think they sit back and they watch and they laugh at me, and they're making me lose every day. I'm serious dewd, because why the fuck else am I not... Now listen dewd, if I'm making 100% sense to you and I don't sound like I'm mentally ill, type a 1 please. They're trying to say I'm going schizo.[/quote]\",\"[quote=\\\"{name}\\\"][size=1]I'm trying to tell you you look at these people dewd, I'm not trying to compare myself to the greats or anything, but bro I am gifted man. I am gifted to show how I really feel about myself dewd and thats why all you guys talk so much shit about me because you don't even act like your true self. If I was my true self all the time I would literally get killed. I'm not kidding, you look at fucking MLK, all these guys, all these people that really could have changed and really moved the world, they got fucking killed bro. I'm tryina tell you something. They don't want us to fucking win bro they're trying to suppress me and shit. [/quote]\",\"[quote=\\\"{name}\\\"][size=1]I'm dying dewd its crazy bro.  The stress is fucking killing me bro. How do they not see that its killing me bro. This shit is fucking killing me bro. This shit is ruining my life.  Its really - this shit is fucking not good dewd... this shit's really fucking bad dewd its fucking demonic, its evil dewd. Its all fucking wrong dewd, fucking wrong. I don't have a soul anymore where's my fucking soul at bro this shit is crazy dewd. This shit has taken fucking everything from me bro fucking EVERYTHING. [/quote]\",\"[quote=\\\"{name}\\\"][size=1]I fucking hate you I fucking hate my life. I hate my life so much I don't even want to live anymore dewd I swear to god. I'm not saying I'm suicidal, I'm not suicide baiting like everyone says I do, no, I HATE MY LIFE. I DON'T LIKE LIVING ANYMORE, OK? Doesn't mean I'm going to fucking kill myself. Whats the matter with you guys always saying that I do that? I hate my life dewd. You think I'm kidding? YOU THINK I LIKE MY LIFE? ARE YOU FUCKING STUPID?! [/quote]\",\"[quote=\\\"{name}\\\"][size=1]!hostess Hi can you please self exclude me for 3 days i can't control myself and its really effecting my mental health as of latelyy. thank you very much [/quote]\",\"[quote=\\\"{name}\\\"][size=1]I want every single one of you guys to know that you are very special in very different... there's some way that you are very special, very unique. I want you guys to all know, every single one of you, that you're all loved, you are very loved, and you are very special, and I want you guys to know that I love you guys and I don't even know you.[/quote]\",\"[quote=\\\"{name}\\\"][size=1]I swear to god its over dewd. I'm telling you guys dewd, I'm fucking done bro, I won't be - yo I'm telling you guys bro. I'm telling you guys, its fucking over dewd. I promise guys. I promise. Its fucking over dewd you'll see bro. Very soon. You'll see very soon. I'm telling you bro, you don't gotta believe me. No its not ok. It'll be ok. Everything will be fine. It'll be the end of it dewd. It'll be over. I won't be miserable anymore. I fucking want to die so bad dewd. [/quote]\",\"[quote=\\\"{name}\\\"][size=1]I'm about to quit everything bro. I put that on everything I fucking love bro. Just because I've been saying that when I get really mad and shit, I'm just being real right now, I'm struggling, you guys make it really hard, and no one's standing up for me, and you're making ME feel bad I can't do this anymore. I can't deal with this fake shit. I'm dead ass serious. Everybody hates me, or acts like they don't fuck with me, at least in front of everybody, no one shows love in front of everybody.[/quote]\",\"[quote=\\\"{name}\\\"][size=1]I'm doing it right now. I don't give a fuck anymore I can't do this anymore bro. I think this is the best thing for me, I think what I'm about to do is the best thing for everybody, its gonna be good for me, and my family,  and my parents, and everyone will be able to live peacefully, and I won't be miserable anymore. Are y'all ready to see me do it right now? Here we go dewd. Here we go. Start recording.[/quote]\",\"{formatted}'s third eye has been opened.\",\"{formatted} is cooking up a steak in the microwave.\",\"[quote=\\\"{name}\\\"][size=1]So who created us exactly? Can anyone tell me that? Obama is a good guy? Or no? Maybe not? No he's not is he. He's got demons. Is that bad? There are different dimensions and stuff aren't there? There really is.[/quote]\",\"[quote=\\\"{name}\\\"][size=1]Edging is good, isn't it? Isn't it? It is. No? Yeah. Its good. It is good. We're all connected. Its so good. I used to tap into that man.[/quote]\",\"[quote=\\\"{name}\\\"][size=1]I could be wrong here, but chips and salsa tastes the same at breakfast time as it does at dinner time.[/quote]\"]")]
        public static string KasinoShopPsychosisSayings = "Kasino.Shop.Psychosis.Sayings";
        [BuiltInSetting("JSON array of next-bet psychosis whispers (WhisperSettingEntry)", SettingValueType.Complex, "[{\"Text\":\"It paid a small one so you'd stay low. Don't.\",\"OnWin\":true},{\"Text\":\"The next one will squirt.\",\"OnWin\":null},{\"Text\":\"Its about to dud out.\",\"OnWin\":true},{\"Text\":\"This next one is the one, you can feel it.\",\"OnWin\":null},{\"Text\":\"Its warming up, don't stop now.\",\"OnWin\":null},{\"Text\":\"Its gone cold, walk away from this one.\",\"OnWin\":false},{\"Text\":\"Two more duds, then it pays.\",\"OnWin\":null},{\"Text\":\"You can feel the lag, it's loading the loss.\",\"OnWin\":false},{\"Text\":\"It always hits right after you lower your bet.\",\"OnWin\":true},{\"Text\":\"That last one was a tease, the next one is real.\",\"OnWin\":null},{\"Text\":\"Raise it, its ready.\",\"OnWin\":null},{\"Text\":\"It let you win so the next 3 can take it all back.\",\"OnWin\":true},{\"Text\":\"Your grandaddy said to never quit on a heater.\",\"OnWin\":true},{\"Text\":\"Same bet, it likes when you stop thinking.\",\"OnWin\":null},{\"Text\":\"Just one more.\",\"OnWin\":null},{\"Text\":\"Just one more win.\",\"OnWin\":null},{\"Text\":\"It's still warm.\",\"OnWin\":true},{\"Text\":\"That was a test. Double up or it goes cold.\",\"OnWin\":true},{\"Text\":\"One raise. Then you can go back down. It just needs to see it.\",\"OnWin\":null}]")]
        public static string KasinoShopNextBetWhispers = "Kasino.Shop.Whisper.NextBet";
        [BuiltInSetting("JSON array of sinister psychosis whispers (WhisperSettingEntry)", SettingValueType.Complex, "[{\"Text\":\"It's like a switch has been flipped.\",\"OnWin\":false},{\"Text\":\"They're sitting back and laughing at you.\",\"OnWin\":false},{\"Text\":\"Don't turn around. They're watching.\",\"OnWin\":null},{\"Text\":\"They can see when you raise your bet.\",\"OnWin\":null},{\"Text\":\"They can see your mouse movements.\",\"OnWin\":null},{\"Text\":\"They can tell when you hesitate.\",\"OnWin\":null},{\"Text\":\"They can tell when you change your bet.\",\"OnWin\":null},{\"Text\":\"They can hear your breathing patterns change.\",\"OnWin\":null},{\"Text\":\"Did you hear that?\",\"OnWin\":null},{\"Text\":\"They already know your pattern.\",\"OnWin\":null},{\"Text\":\"They only let you win that one so you would stay.\",\"OnWin\":true},{\"Text\":\"Everyone in the chat knows except you.\",\"OnWin\":null}]")]
        public static string KasinoShopSinisterWhispers = "Kasino.Shop.Whisper.Sinister";
        [BuiltInSetting("JSON array of darkest psychosis whispers (WhisperSettingEntry)", SettingValueType.Complex, "[{\"Text\":\"Just bet it all, it doesn't matter anyways. you know what will happen.\",\"OnWin\":null},{\"Text\":\"You were never going to win. They decided that before you sat down.\",\"OnWin\":null},{\"Text\":\"They stopped watching a long time ago. They already know how this ends.\",\"OnWin\":null},{\"Text\":\"You want to fucking... dewd\",\"OnWin\":null},{\"Text\":\"They always have something to say when you lose.\",\"OnWin\":false},{\"Text\":\"They let you win just enough to think you have a shot.\",\"OnWin\":true},{\"Text\":\"You can stop whenever you want. You've said that before.\",\"OnWin\":null},{\"Text\":\"That win isn't yours. They gave it to you so you'd have something to lose.\",\"OnWin\":true},{\"Text\":\"They're whispering about you in the chat. How you always lose it all.\",\"OnWin\":false}]")]
        public static string KasinoShopDarkestWhispers = "Kasino.Shop.Whisper.Darkest";
        [BuiltInSetting("JSON array of case opening odds (CaseOddSettingEntry)", SettingValueType.Complex, "[{\"Chance\":0.57,\"Worth\":0.2},{\"Chance\":0.26,\"Worth\":0.6},{\"Chance\":0.12,\"Worth\":1.5},{\"Chance\":0.036,\"Worth\":4},{\"Chance\":0.009,\"Worth\":12},{\"Chance\":0.0035,\"Worth\":24},{\"Chance\":0.0015,\"Worth\":40}]")]
        public static string KasinoShopCaseOdds = "Kasino.Shop.Case.Odds";
        [BuiltInSetting("JSON object mapping skin tag to buff definition (Dictionary<string, SkinBuffSettingEntry>)", SettingValueType.Complex, "{\"SNEED\":{\"Buff\":\"WinRate\",\"Amount\":0.005},\"9\":{\"Buff\":\"WinRate\",\"Amount\":0.004},\"R\":{\"Buff\":\"WinRate\",\"Amount\":0.003},\"5\":{\"Buff\":\"WinRate\",\"Amount\":0.002},\"RIGGED\":{\"Buff\":\"Rigged\",\"Amount\":0.01},\"SCAM\":{\"Buff\":\"SaleFee\",\"Amount\":0.5},\"SCAMMER\":{\"Buff\":\"SaleFee\",\"Amount\":0.4},\"GREEDY\":{\"Buff\":\"SaleFee\",\"Amount\":0.1},\"666\":{\"Buff\":\"HighStreak\",\"Amount\":1},\"CRACK\":{\"Buff\":\"CrackPrice\",\"Amount\":0.2},\"TRAPPER\":{\"Buff\":\"CrackPrice\",\"Amount\":0.05},\"WEED\":{\"Buff\":\"WeedLength\",\"Amount\":0.5},\"METH\":{\"Buff\":\"WorkPay\",\"Amount\":0.15},\"COFFEE\":{\"Buff\":\"WorkPay\",\"Amount\":0.1},\"BOSSMAN\":{\"Buff\":\"WorkPay\",\"Amount\":0.02},\"EEEEEEEEEE\":{\"Buff\":\"BadPress\",\"Amount\":0.5},\"GOOBR\":{\"Buff\":\"BadPress\",\"Amount\":0.25},\"FATGO\":{\"Buff\":\"RehabPrice\",\"Amount\":0.2},\"KKK\":{\"Buff\":\"SponsorXp\",\"Amount\":0.2},\"KASINO\":{\"Buff\":\"SponsorXp\",\"Amount\":0.2},\"MR.CHRISTMAS\":{\"Buff\":\"RelapsePrice\",\"Amount\":0.5},\"CHRISTMAS\":{\"Buff\":\"RelapsePrice\",\"Amount\":0.25},\"DEPAKOTE\":{\"Buff\":\"Calm\",\"Amount\":0.25}}")]
        public static string KasinoShopSkinBuffs = "Kasino.Shop.Skin.Buffs";
        [BuiltInSetting("JSON array of sponsorship levels (SponsorLevelSettingEntry)", SettingValueType.Complex, "[{\"Xp\":0,\"Bonus\":1000},{\"Xp\":25000,\"Bonus\":2000},{\"Xp\":100000,\"Bonus\":4000},{\"Xp\":500000,\"Bonus\":8000},{\"Xp\":2500000,\"Bonus\":15000},{\"Xp\":25000000,\"Bonus\":25000}]")]
        public static string KasinoShopSponsorLevels = "Kasino.Shop.Sponsor.Levels";
        [BuiltInSetting("JSON object for daily shoe interest range (DecimalRangeSetting)", SettingValueType.Complex, "{\"Min\":-0.05,\"Max\":0.05}")]
        public static string KasinoShopShoeInterestRange = "Kasino.Shop.Shoe.InterestRange";
        [BuiltInSetting("JSON object for daily skin interest range (DecimalRangeSetting)", SettingValueType.Complex, "{\"Min\":-0.25,\"Max\":0.25}")]
        public static string KasinoShopSkinInterestRange = "Kasino.Shop.Skin.InterestRange";
        [BuiltInSetting("JSON object for daily gold interest range (DecimalRangeSetting)", SettingValueType.Complex, "{\"Min\":-0.001,\"Max\":0.001}")]
        public static string KasinoShopGoldInterestRange = "Kasino.Shop.Gold.InterestRange";
        [BuiltInSetting("JSON object for daily silver interest range (DecimalRangeSetting)", SettingValueType.Complex, "{\"Min\":-0.001,\"Max\":0.001}")]
        public static string KasinoShopSilverInterestRange = "Kasino.Shop.Silver.InterestRange";
        [BuiltInSetting("JSON object for daily house interest range (DecimalRangeSetting)", SettingValueType.Complex, "{\"Min\":-0.005,\"Max\":0.005}")]
        public static string KasinoShopHouseInterestRange = "Kasino.Shop.House.InterestRange";
        [BuiltInSetting("JSON object for daily crypto stake interest range (DecimalRangeSetting)", SettingValueType.Complex, "{\"Min\":-0.25,\"Max\":0.25}")]
        public static string KasinoShopStakeInterestRange = "Kasino.Shop.Stake.InterestRange";
        [BuiltInSetting("JSON object mapping Cars enum name to price (Dictionary<Cars, decimal>)", SettingValueType.Complex, "{\"Civic\":2000000,\"Audi\":4000000,\"Bentley\":6000000,\"Bmw\":8000000}")]
        public static string KasinoShopCarPrices = "Kasino.Shop.Car.Prices";
        [BuiltInSetting("JSON array of CS skin object names", SettingValueType.Array, "[\"P2000\",\"USP-S\",\"Glock-18\",\"Dual Berettas\",\"P250\",\"Tec-9\",\"Five-SeveN\",\"CZ75-Auto\",\"R8 Revolver\",\"Desert Eagle\",\"Mac-10\",\"UMP-45\",\"MP5 SD\",\"MP7\",\"MP9\",\"P90\",\"PP-Bizon\",\"Nova\",\"Sawed-Off\",\"Mag-7\",\"XM1014\",\"SSG 08\",\"Galil AR\",\"FAMAS\",\"AK-47\",\"M4A1-S\",\"SG 553\",\"M4A4\",\"AUG\",\"AWP\",\"G3SG1\",\"SCAR-20\",\"Bayonet\",\"Bowie Knife\",\"Butterfly Knife\",\"Falchion Knife\",\"Flip Knife\",\"Gut Knife\",\"Huntsman Knife\",\"Karambit\",\"M9 Bayonet\",\"Navaja Knife\",\"Nomad Knife\",\"Paracord Knife\",\"Shadow Daggers\",\"Skeleton Knife\",\"Stiletto Knife\",\"Survival Knife\",\"Talon Knife\",\"Ursus Knife\",\"Kukri Knife\",\"Sport Gloves\",\"Specialist Gloves\",\"Driver Gloves\",\"Hand Wraps\",\"Moto Gloves\",\"Bloodhound Gloves\",\"Hydra Gloves\",\"Broken Fang Gloves\"]")]
        public static string KasinoShopCsSkinObjects = "Kasino.Shop.Skin.Objects";
        [BuiltInSetting("JSON object mapping CS skin tag to base value (Dictionary<string, decimal>)", SettingValueType.Complex, "{\"SNEED\":10000000,\"R\":9000000,\"RIGGED\":8000000,\"GREEDY\":100000,\"DEWISH\":6000000,\"JEWISH\":6000000,\"SCAMMER\":7000000,\"SCAM\":7777777,\"5\":5555555,\"9\":9999999,\"OSRS\":1000,\"666\":6666666,\"CRACK\":5000000,\"WEED\":4200000,\"EEEEEEEEEE\":3333333,\"COFFEE\":3000000,\"FATGO\":2000000,\"YO\":75000,\"ELF\":60000,\"OMFG\":20000,\"IHML\":7000,\"FUCKIN DEWD\":60000,\"MILF\":40000,\"KKK\":1000000,\"KASINO\":1000000,\"METH\":4000000,\"GOOBR\":2000000,\"TRAPPER\":500000,\"TRAPPERTURD\":100000,\"CHRISTMAS\":10000,\"MR.CHRISTMAS\":10000,\"DEPAKOTE\":1000,\"RAT\":50000,\"MATI\":20000,\"GERMAN RAP\":15000,\"EVIL EDDIE\":10000,\"NASTY NOAH\":5000,\"BOSSMAN\":25000,\"RATDAD\":80000,\"PICKLETIME\":-1000000}")]
        public static string KasinoShopCsSkinTags = "Kasino.Shop.Skin.Tags";
        [BuiltInSetting("JSON object mapping CS skin emote to base value (Dictionary<string, decimal>)", SettingValueType.Complex, "{\"🤣\":15000,\"😂\":14000,\"🙂\":13000,\"😝\":12000,\"🤨\":11000,\"🙄\":10000,\"🤥\":20000,\"🤧\":30000,\"🤯\":8000000,\"😭\":30000,\"😤\":40000,\"💩\":60000,\"💢\":700000,\"💥\":600000,\"💤\":10000,\"🫵\":70000,\"🙏\":50000,\"🎅\":10000,\"🐀\":10000000,\"🐹\":220000,\"🦨\":110000,\"🐦‍🔥\":330000,\"🐍\":88000,\"🐉\":77000,\"🦞\":66000,\"☘\":300000,\"🍀\":1000000,\"🥩\":400000,\"🚔\":500000,\"🚗\":50000,\"✈\":1000000,\":winner:\":4000000,\":juice:\":2000000,\":ross:\":3000000,\"♠\":75000,\"♥\":75000,\"♦\":75000,\"♣\":75000,\"💎\":150000,\"🪫\":85000,\"🪙\":45000,\"💵\":10000,\"🧲\":25000,\"💊\":100000,\"🚬\":650000,\"🪪\":750000,\"🚭\":820000,\"✡\":6666666,\"❓\":250000,\"💲\":500000,\"🆗\":360000,\"🤡\":1000000,\"👅\":9999999,\"👴\":105000,\"🛹\":90000,\"🥒\":-1000000,\"🎄\":42069,\"🕹\":12000,\"🎰\":7777777}")]
        public static string KasinoShopCsSkinEmotes = "Kasino.Shop.Skin.Emotes";
        [BuiltInSetting("JSON object mapping ShoeBrand enum name to min/max price range (Dictionary<ShoeBrand, ShoePriceRangeSetting>)", SettingValueType.Complex, "{\"Yeezy\":{\"Min\":6000,\"Max\":100000},\"Adidas\":{\"Min\":1800,\"Max\":50000},\"Jordan\":{\"Min\":9000,\"Max\":380000}}")]
        public static string KasinoShopShoePriceRanges = "Kasino.Shop.Shoe.PriceRanges";
        [BuiltInSetting("JSON array of image URLs shown when smashing assets", SettingValueType.Array, "[\"https://i.ddos.lgbt/u/KhMr9v.webp\",\"https://i.ddos.lgbt/u/KYaOqH.webp\",\"https://i.ddos.lgbt/u/w3wAyB.webp\",\"https://i.ddos.lgbt/u/c4znnv.webp\",\"https://i.ddos.lgbt/u/qGHbNp.webp\",\"https://i.ddos.lgbt/u/65lz4m.webp\",\"https://i.ddos.lgbt/u/ZCDWeO.webp\",\"https://i.ddos.lgbt/u/2025-12-12_19:17:16.gif\",\"https://i.ddos.lgbt/u/oBXBV4.webp\",\"https://i.ddos.lgbt/u/2025-12-12_19:08:15.gif\",\"https://i.ddos.lgbt/u/fuxIHW.webp\",\"https://i.ddos.lgbt/u/0dtwl3.webp\"]")]
        public static string KasinoShopSmashCarousel = "Kasino.Shop.SmashCarousel";
    }
}

/// <summary>
/// Attribute for keys that reference built in settings
/// </summary>
/// <param name="description">Description of the setting itself</param>
/// <param name="valueType">What type of value does this setting have</param>
/// <param name="defaultValue">What's the default value of the setting</param>
/// <param name="regex">What regex should be used to validate a new value is correct whenever manipulated through the
/// (TBC) admin settings interface</param>
/// <param name="isSecret">Is the value a secret which should be hidden from log outputs and never revealed to anyone</param>
/// <param name="cacheDurationSeconds">How long should the value be cached for (in seconds)</param>
[AttributeUsage(AttributeTargets.Field)]
[method: SetsRequiredMembers]
public class BuiltInSetting(
    string description,
    SettingValueType valueType,
    string? defaultValue = null,
    string regex = ".+",
    bool isSecret = false,
    int cacheDurationSeconds = 3600)
    : Attribute
{
    public required string Description { get; set; } = description;
    public string? Default { get; set; } = defaultValue;
    public required SettingValueType ValueType { get; set; } = valueType;
    public required string Regex { get; set; } = regex;
    public required bool IsSecret { get; set; } = isSecret;
    public required int CacheDuration { get; set; } = cacheDurationSeconds;

    // Have to pass in a key because C# is rigged and doesn't let you easily access the field the attribute is used on
    // unless you want to nigger rig it with a bunch of reflection which is honestly too much effort
    // ToModel is only used for syncing built in settings and it should know what key it is looking at
    public BuiltInSettingsModel ToModel(string key)
    {
        return new BuiltInSettingsModel
        {
            Key = key,
            Regex = Regex,
            Description = Description,
            Default = Default,
            IsSecret = IsSecret,
            CacheDuration = TimeSpan.FromSeconds(CacheDuration),
            ValueType = ValueType
        };
    }
}

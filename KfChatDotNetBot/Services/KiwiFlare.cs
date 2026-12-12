using System.Buffers.Binary;
using System.Net;
using System.Net.WebSockets;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using EphyraChatClient;
using HtmlAgilityPack;
using NLog;

namespace KfChatDotNetBot.Services;

// Shoutout y a t s for making the original Go implementation I adapted for this
// https://github.com/y-a-t-s/firebird
/// <summary>
/// Solver for Tartarus (ttrs), the "Checking your browser" page the forum answers with (as a 203, or a 401 saying
/// challenge_required if what was sent had a body) until you have a ttrs_clearance cookie. It's a proof of work,
/// done with either SHA-256 or Argon2id depending on what the page asks for, which these days is followed by a
/// bandwidth challenge
/// </summary>
public class KiwiFlare(string kfDomain, string? proxy = null, CancellationToken? cancellationToken = null)
{
    /// <summary>Name of the cookie a solved challenge earns</summary>
    public const string ClearanceCookieName = "ttrs_clearance";
    // The page gives no time limit for the proof of work, so this is ours
    private static readonly TimeSpan SolveTimeout = TimeSpan.FromMinutes(5);
    // What the browser allows for the bandwidth challenge if the offer doesn't come with a timeout of its own
    private static readonly TimeSpan DefaultBandwidthTimeout = TimeSpan.FromMinutes(2);
    // Number.MAX_SAFE_INTEGER, the browser picks its first nonce from below this
    private const long MaxSafeInteger = 9007199254740991;
    // What the page's worker salts every Argon2id hash with. The challenge's own salt goes in the password
    private static readonly byte[] Argon2Salt = "tartarus-pow-v1!"u8.ToArray();
    // What the worker assumes when the page asks for Argon2id without saying how expensive
    private const int DefaultArgon2MemoryCost = 256;
    private const int DefaultArgon2TimeCost = 1;
    private const int DefaultArgon2Parallelism = 1;
    // Every worker thread needs the Argon2 memory cost to itself. This is the most they get between them, fewer
    // threads are used if that's what it takes
    private const long MaxArgon2MemoryKib = 1024 * 1024;
    private const int MaxDifficulty = 32;

    private readonly Logger _logger = LogManager.GetCurrentClassLogger();
    private readonly CancellationToken _ctx = cancellationToken ?? CancellationToken.None;

    private HttpClientHandler GetHttpClientHandler()
    {
        var handler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All };
        if (proxy != null)
        {
            handler.Proxy = new WebProxy(proxy);
            handler.UseProxy = true;
        }

        return handler;
    }

    /// <summary>
    /// Ask ttrs for a challenge. It hands a fresh one to anybody who asks at /.ttrs/challenge, cleared or not. Should
    /// that not produce one, the front page is loaded without any cookies instead, which is where they used to come from
    /// </summary>
    /// <returns>Null if neither came back as a challenge page</returns>
    public async Task<KiwiFlareChallengeModel?> GetChallenge()
    {
        using var client = new HttpClient(GetHttpClientHandler());
        client.Timeout = TimeSpan.FromSeconds(10);
        var challenge = await ReadChallenge(client, $"https://{kfDomain}{EphyraChallenge.ChallengePath}");
        if (challenge != null) return challenge;
        _logger.Info($"{EphyraChallenge.ChallengePath} didn't return a challenge page, trying the front page instead");
        return await ReadChallenge(client, $"https://{kfDomain}/");
    }

    private async Task<KiwiFlareChallengeModel?> ReadChallenge(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url, _ctx);
        var document = new HtmlDocument();
        document.LoadHtml(await response.Content.ReadAsStringAsync(_ctx));
        // The challenge's parameters are attributes of the html element. What marks the page as a challenge is that
        // they're there, its id (ttrs) is only for the stylesheet
        var challengeData = document.DocumentNode.SelectSingleNode("//html[@data-ttrs-challenge]");
        if (challengeData == null)
        {
            _logger.Info($"{url} returned {(int)response.StatusCode} and it isn't a challenge page, there's no html element with data-ttrs-challenge");
            return null;
        }

        string? Attribute(string name)
        {
            var value = challengeData.GetAttributeValue(name, null)?.Trim();
            return string.IsNullOrEmpty(value) ? null : WebUtility.HtmlDecode(value);
        }

        // Same as the worker: anything that isn't a positive number is taken to be the default
        int Cost(string name, int fallback) => int.TryParse(Attribute(name), out var cost) && cost > 0 ? cost : fallback;

        var salt = Attribute("data-ttrs-challenge") ?? throw new Exception("data-ttrs-challenge attribute is empty");
        if (!int.TryParse(Attribute("data-ttrs-difficulty"), out var difficulty) || difficulty is < 0 or > MaxDifficulty)
        {
            throw new Exception($"data-ttrs-difficulty attribute is missing or makes no sense: {Attribute("data-ttrs-difficulty")}");
        }

        var challenge = new KiwiFlareChallengeModel
        {
            Salt = salt,
            Difficulty = difficulty,
            // The browser takes it to be sha256 if the page doesn't say, which is how pages from before argon2id look
            Algorithm = Attribute("data-ttrs-algorithm")?.ToLowerInvariant() ?? KiwiFlareChallengeModel.Sha256,
            Argon2MemoryCost = Cost("data-ttrs-argon2-m-cost", DefaultArgon2MemoryCost),
            Argon2TimeCost = Cost("data-ttrs-argon2-t-cost", DefaultArgon2TimeCost),
            Argon2Parallelism = Cost("data-ttrs-argon2-p-cost", DefaultArgon2Parallelism),
            WantsMonocle = Attribute("data-ttrs-monocle-key") != null
        };
        _logger.Info($"Got ttrs challenge parameters. Salt = {salt}, Difficulty = {difficulty}, Algorithm = {challenge.Algorithm}" +
                     (challenge.Algorithm == KiwiFlareChallengeModel.Argon2Id
                         ? $", Argon2 m = {challenge.Argon2MemoryCost} KiB, t = {challenge.Argon2TimeCost}, p = {challenge.Argon2Parallelism}"
                         : string.Empty));
        if (challenge.WantsMonocle)
        {
            // A browser would run Spur's Monocle and send its assessment along with the answer. It also carries on
            // without one if Monocle doesn't load, which is the only option we've got
            _logger.Warn("Challenge page wants a Monocle assessment. Can't produce one, so the answer will go in without it and may get refused");
        }

        return challenge;
    }

    // Same test as the page's worker: the first 32 bits of the hash have to start with at least this many zero bits
    private static bool TestHash(ReadOnlySpan<byte> hash, int difficulty)
    {
        return BitOperations.LeadingZeroCount(BinaryPrimitives.ReadUInt32BigEndian(hash)) >= difficulty;
    }

    // One of these runs on every thread taking part. They share a counter, so between them every nonce from the
    // starting point up gets tried exactly once
    private static long? ChallengeWorker(KiwiFlareChallengeModel challenge, NonceCounter counter, CancellationToken ct)
    {
        // What gets hashed is the salt with the nonce written out in decimal straight after it
        var salt = Encoding.UTF8.GetBytes(challenge.Salt);
        var input = new byte[salt.Length + 20];
        salt.CopyTo(input, 0);
        Span<byte> hash = stackalloc byte[32];
        var argon2 = challenge.Algorithm == KiwiFlareChallengeModel.Argon2Id
            ? new Argon2id(challenge.Argon2MemoryCost, challenge.Argon2TimeCost, challenge.Argon2Parallelism)
            : null;
        while (!ct.IsCancellationRequested && !counter.Solved)
        {
            var nonce = Interlocked.Increment(ref counter.Next);
            if (!nonce.TryFormat(input.AsSpan(salt.Length), out var digits)) continue;
            var message = input.AsSpan(0, salt.Length + digits);
            if (argon2 != null) argon2.Hash(message, Argon2Salt, hash);
            else SHA256.HashData(message, hash);
            if (!TestHash(hash, challenge.Difficulty)) continue;
            counter.Solved = true;
            return nonce;
        }

        return null;
    }

    private class NonceCounter
    {
        public long Next;
        public volatile bool Solved;
    }

    /// <summary>
    /// Do the proof of work: find a nonce which hashes together with the salt to something with enough leading zeroes
    /// </summary>
    public async Task<KiwiFlareChallengeSolutionModel> SolveChallenge(KiwiFlareChallengeModel challenge)
    {
        // Leave a core for the rest of the bot, it's got a chat to keep up with while this is going on
        var threads = Math.Clamp(Environment.ProcessorCount - 1, 1, 16);
        switch (challenge.Algorithm)
        {
            case KiwiFlareChallengeModel.Sha256:
                break;
            case KiwiFlareChallengeModel.Argon2Id:
                if (challenge.Argon2MemoryCost > MaxArgon2MemoryKib || challenge.Argon2MemoryCost < 8L * challenge.Argon2Parallelism)
                {
                    throw new NotSupportedException(
                        $"ttrs wants argon2id with a memory cost of {challenge.Argon2MemoryCost:N0} KiB and {challenge.Argon2Parallelism} lane(s), not doing that");
                }

                threads = (int)Math.Clamp(MaxArgon2MemoryKib / challenge.Argon2MemoryCost, 1, threads);
                break;
            default:
                throw new NotSupportedException($"ttrs wants the proof of work done with {challenge.Algorithm}, only sha256 and argon2id are implemented");
        }

        var start = DateTime.UtcNow;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_ctx);
        cts.CancelAfter(SolveTimeout);
        // Like the browser, start somewhere random and count up from there. Well short of the top so that counting up
        // never leaves the range a browser could have come up with
        var counter = new NonceCounter { Next = Random.Shared.NextInt64(MaxSafeInteger / 2) };
        _logger.Debug($"Looking for a nonce on {threads} thread(s), starting from {counter.Next}");
        var workers = Enumerable.Range(0, threads).Select(_ => Task.Factory.StartNew(
            () => ChallengeWorker(challenge, counter, cts.Token), CancellationToken.None, TaskCreationOptions.LongRunning,
            TaskScheduler.Default)).ToList();
        try
        {
            await Task.WhenAll(workers);
        }
        catch (Exception e) when (workers.Any(worker => worker is { IsCompletedSuccessfully: true, Result: not null }))
        {
            // One of them fell over (most likely couldn't get the memory Argon2 wants) but another found the answer,
            // and one answer is all that's needed
            _logger.Warn(e, "A proof of work thread died, the challenge got solved without it");
        }
        finally
        {
            // Whatever happened, don't leave the others grinding away
            await cts.CancelAsync();
        }

        var nonce = workers.Where(worker => worker.IsCompletedSuccessfully).Select(worker => worker.Result)
            .FirstOrDefault(result => result != null);

        if (nonce == null)
        {
            _ctx.ThrowIfCancellationRequested();
            _logger.Error($"Gave up on the challenge as it wasn't solved within {SolveTimeout.TotalMinutes} minutes");
            throw new TimeoutException($"Challenge wasn't solved within {SolveTimeout.TotalMinutes} minutes");
        }

        var elapsed = DateTime.UtcNow - start;
        _logger.Info($"Hash passed the test, nonce: {nonce}. Took {elapsed.TotalMilliseconds:N0} ms on {threads} thread(s)");
        return new KiwiFlareChallengeSolutionModel { Nonce = nonce.Value, Salt = challenge.Salt };
    }

    /// <summary>
    /// Hand the solution in. If ttrs answers that with a bandwidth challenge, that gets done as well and the solution
    /// is handed in a second time along with the receipt for it
    /// </summary>
    /// <returns>Value for the ttrs_clearance cookie</returns>
    public async Task<string> SubmitAnswer(KiwiFlareChallengeSolutionModel solution)
    {
        var (answer, clearance) = await PostAnswer(solution);
        if (clearance != null) return clearance;
        if (answer.Next != "bandwidth")
        {
            _logger.Error($"ttrs didn't accept our solution with reason: {answer.Reason}");
            throw new Exception($"ttrs didn't accept our solution with reason: {answer.Reason}");
        }

        if (string.IsNullOrEmpty(answer.Token) || answer.BandwidthSize is null or <= 0 || answer.BandwidthTimeoutSecs is <= 0)
        {
            throw new Exception("ttrs returned an invalid bandwidth offer");
        }

        var timeout = answer.BandwidthTimeoutSecs == null
            ? DefaultBandwidthTimeout
            : TimeSpan.FromSeconds(answer.BandwidthTimeoutSecs.Value);
        var receipt = await RunBandwidthChallenge(answer.Token, answer.BandwidthSize.Value, timeout);
        (answer, clearance) = await PostAnswer(solution, receipt);
        if (clearance != null) return clearance;
        // It only gets offered the once. The browser gives up here too
        _logger.Error($"ttrs didn't accept our solution after the bandwidth challenge. Reason: {answer.Reason}, next: {answer.Next}");
        throw new Exception($"ttrs didn't accept our solution after the bandwidth challenge. Reason: {answer.Reason}, next: {answer.Next}");
    }

    private async Task<(KiwiFlareAnswerModel Answer, string? Clearance)> PostAnswer(
        KiwiFlareChallengeSolutionModel solution, string? bandwidthReceipt = null)
    {
        var handler = GetHttpClientHandler();
        // The clearance comes back as a cookie, which is read straight off the header instead of going through a
        // cookie container so it doesn't matter what domain it was set for
        handler.UseCookies = false;
        handler.AllowAutoRedirect = false;
        using var client = new HttpClient(handler);
        client.Timeout = TimeSpan.FromSeconds(10);
        var formData = new List<KeyValuePair<string, string>>
        {
            new("salt", solution.Salt),
            new("nonce", solution.Nonce.ToString())
        };
        if (bandwidthReceipt != null) formData.Add(new KeyValuePair<string, string>("bandwidth_receipt", bandwidthReceipt));

        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{kfDomain}{EphyraChallenge.ChallengePath}");
        request.Content = new FormUrlEncodedContent(formData);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.TryAddWithoutValidation("Origin", $"https://{kfDomain}");
        request.Headers.Referrer = new Uri($"https://{kfDomain}/");
        using var response = await client.SendAsync(request, _ctx);
        var body = await response.Content.ReadAsStringAsync(_ctx);
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            // What the browser reloads the page for
            throw new Exception($"ttrs says the challenge has expired or is invalid: {body}");
        }

        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            // Not a matter of the answer being wrong, it's us it doesn't want. The body's action says why:
            // monocle_unavailable (it insists on the Monocle assessment we can't give it) or monocle_blocked (it got
            // one, or went by the address, and didn't like what it saw). Solving another challenge won't change that
            string? action = null;
            try
            {
                using var refusal = JsonDocument.Parse(body);
                if (refusal.RootElement.ValueKind == JsonValueKind.Object &&
                    refusal.RootElement.TryGetProperty("action", out var value) && value.ValueKind == JsonValueKind.String)
                {
                    action = value.GetString();
                }
            }
            catch (JsonException)
            {
                // No reason given then
            }

            throw new KiwiFlareRefusedException(action, $"ttrs refused us when submitting the answer ({action ?? "no reason given"}): {body}");
        }

        if (response.StatusCode != HttpStatusCode.OK)
        {
            // 413 is too much data
            throw new Exception($"ttrs returned {(int)response.StatusCode} when submitting the answer: {body}");
        }

        KiwiFlareAnswerModel? answer;
        try
        {
            answer = JsonSerializer.Deserialize<KiwiFlareAnswerModel>(body);
        }
        catch (JsonException e)
        {
            throw new Exception($"Couldn't make sense of what ttrs returned when submitting the answer: {body}", e);
        }

        if (answer == null) throw new Exception("ttrs returned null when submitting the answer");
        if (!answer.Success) return (answer, null);

        var setCookies = response.Headers.TryGetValues("Set-Cookie", out var values) ? values.ToList() : [];
        _logger.Debug($"Set-Cookie header -> {JsonSerializer.Serialize(setCookies)}");
        var prefix = $"{ClearanceCookieName}=";
        var header = setCookies.FirstOrDefault(cookie => cookie.StartsWith(prefix));
        if (header == null) throw new Exception($"ttrs accepted our solution but didn't set {ClearanceCookieName}");
        var token = header[prefix.Length..].Split(';')[0];
        _logger.Debug($"Parsed token from the header: {token}");
        return (answer, token);
    }

    /// <summary>
    /// The bandwidth challenge: ttrs sends a pile of junk down a WebSocket to see that we can actually take it, then
    /// wants proof that it all arrived
    /// </summary>
    /// <param name="token">Token from the bandwidth offer</param>
    /// <param name="size">How many bytes the offer said to expect. Only used for reporting progress</param>
    /// <param name="timeout">How long to give it before giving up</param>
    /// <returns>Receipt to hand in with the answer</returns>
    private async Task<string> RunBandwidthChallenge(string token, long size, TimeSpan timeout)
    {
        _logger.Info($"ttrs wants a bandwidth challenge done, {size:N0} bytes to receive within {timeout.TotalSeconds:N0} seconds");
        var start = DateTime.UtcNow;
        using var socket = new ClientWebSocket();
        if (proxy != null) socket.Options.Proxy = new WebProxy(proxy);
        socket.Options.SetRequestHeader("Origin", $"https://{kfDomain}");
        // Browsers don't send keepalives off their own bat, so neither do we
        socket.Options.KeepAliveInterval = TimeSpan.Zero;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_ctx);
        cts.CancelAfter(timeout);
        try
        {
            // proof=sha256 picks the scheme below. Without it ttrs expects one BLAKE2b hash over the whole stream,
            // which only exists for browsers that have no Web Crypto
            await socket.ConnectAsync(
                new Uri($"wss://{kfDomain}/.ttrs/captcha/bandwidth?token={Uri.EscapeDataString(token)}&proof=sha256"),
                cts.Token);

            // The proof is the SHA-256 of the SHA-256 of every binary message, in the order they arrived. A message
            // can turn up in several pieces, it's the whole message that gets hashed
            using var proof = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var message = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var text = new MemoryStream();
            var buffer = new byte[64 * 1024];
            long received = 0;
            var lastReported = 0;
            var proofSent = false;
            while (true)
            {
                var result = await socket.ReceiveAsync(buffer.AsMemory(), cts.Token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    throw new Exception($"ttrs closed the bandwidth WebSocket before completion ({(int?)socket.CloseStatus} {socket.CloseStatusDescription}), got {received:N0} bytes");
                }

                if (result.MessageType == WebSocketMessageType.Binary)
                {
                    message.AppendData(buffer.AsSpan(0, result.Count));
                    received += result.Count;
                    if (result.EndOfMessage) proof.AppendData(message.GetHashAndReset());
                    var percent = (int)Math.Min(100, received * 100 / size);
                    if (percent < lastReported + 25) continue;
                    lastReported = percent - percent % 25;
                    _logger.Debug($"Bandwidth challenge: {received:N0} of {size:N0} bytes ({percent}%)");
                    continue;
                }

                text.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage) continue;
                var json = Encoding.UTF8.GetString(text.GetBuffer(), 0, (int)text.Length);
                text.SetLength(0);
                KiwiFlareBandwidthMessageModel? status;
                try
                {
                    status = JsonSerializer.Deserialize<KiwiFlareBandwidthMessageModel>(json);
                }
                catch (JsonException)
                {
                    // Browser ignores anything it can't parse
                    _logger.Debug($"Ignoring a message from the bandwidth WebSocket which isn't JSON: {json}");
                    continue;
                }

                switch (status?.Status)
                {
                    case "verify" when !proofSent:
                        proofSent = true;
                        var answer = JsonSerializer.Serialize(new Dictionary<string, string>
                            { ["proof"] = Convert.ToHexStringLower(proof.GetHashAndReset()) });
                        _logger.Debug($"Received {received:N0} bytes in {(DateTime.UtcNow - start).TotalSeconds:N1} seconds, sending the proof");
                        await socket.SendAsync(Encoding.UTF8.GetBytes(answer), WebSocketMessageType.Text, true, cts.Token);
                        break;
                    case "ok":
                        if (status.Next != "challenge" || string.IsNullOrEmpty(status.Token))
                        {
                            throw new Exception($"Bandwidth challenge did not return a receipt: {json}");
                        }

                        _logger.Info($"Bandwidth challenge done in {(DateTime.UtcNow - start).TotalSeconds:N1} seconds");
                        return status.Token;
                    case "fail":
                        throw new Exception($"Bandwidth challenge failed: {status.Message ?? json}");
                }
            }
        }
        catch (OperationCanceledException) when (!_ctx.IsCancellationRequested)
        {
            _logger.Error($"Bandwidth challenge timed out after {timeout.TotalSeconds:N0} seconds");
            throw new TimeoutException($"Bandwidth challenge timed out after {timeout.TotalSeconds:N0} seconds");
        }
    }
}

public class KiwiFlareChallengeModel
{
    public const string Sha256 = "sha256";
    public const string Argon2Id = "argon2id";

    public required string Salt { get; set; }
    /// <summary>How many zero bits the hash has to start with, 0 to 32</summary>
    public required int Difficulty { get; set; }
    /// <summary>sha256 or argon2id</summary>
    public required string Algorithm { get; set; }
    /// <summary>Memory in KiB for every hash. Only matters for argon2id, as do the next two</summary>
    public int Argon2MemoryCost { get; set; } = 256;
    public int Argon2TimeCost { get; set; } = 1;
    public int Argon2Parallelism { get; set; } = 1;
    /// <summary>The page loads Spur's Monocle and would send its assessment in with the answer</summary>
    public bool WantsMonocle { get; set; }
}

/// <summary>
/// ttrs answered a correct solution with a 403: it's made up its mind about us, and another go won't change it
/// </summary>
public class KiwiFlareRefusedException(string? action, string message) : Exception(message)
{
    /// <summary>monocle_unavailable or monocle_blocked, null if it didn't say</summary>
    public string? Action { get; } = action;
}

public class KiwiFlareChallengeSolutionModel
{
    public required string Salt { get; set; }
    public required long Nonce { get; set; }
}

/// <summary>
/// What ttrs answers a submitted solution with. Either success (the clearance cookie comes with it), or the offer of
/// a bandwidth challenge which has to be done first
/// </summary>
public class KiwiFlareAnswerModel
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }
    [JsonPropertyName("reason")]
    public string? Reason { get; set; }
    /// <summary>bandwidth if that's what has to happen next</summary>
    [JsonPropertyName("next")]
    public string? Next { get; set; }
    /// <summary>Token to open the bandwidth WebSocket with</summary>
    [JsonPropertyName("token")]
    public string? Token { get; set; }
    [JsonPropertyName("bandwidth_size")]
    public long? BandwidthSize { get; set; }
    [JsonPropertyName("bandwidth_timeout_secs")]
    public long? BandwidthTimeoutSecs { get; set; }
}

/// <summary>
/// The text messages ttrs sends down the bandwidth WebSocket
/// </summary>
public class KiwiFlareBandwidthMessageModel
{
    /// <summary>verify (send the proof now), ok or fail</summary>
    [JsonPropertyName("status")]
    public string? Status { get; set; }
    [JsonPropertyName("next")]
    public string? Next { get; set; }
    /// <summary>The receipt when status is ok</summary>
    [JsonPropertyName("token")]
    public string? Token { get; set; }
    [JsonPropertyName("message")]
    public string? Message { get; set; }
}

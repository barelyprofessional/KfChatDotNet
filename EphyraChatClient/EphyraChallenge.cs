using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EphyraChatClient;

/// <summary>
/// Telling when an answer isn't from the forum or the chat host at all but from Tartarus (KiwiFlare), the thing in
/// front of both of them, wanting its challenge solved first. It says so in two ways depending on what was asked:
/// a GET or HEAD gets a 203 with the challenge page as its body, and anything that carries a body (POST, PUT, PATCH,
/// DELETE) gets a 401 with {"error":"challenge_required","challenge_url":"/.ttrs/challenge"} and a
/// WWW-Authenticate: Tartarus header, so what was being posted isn't lost to a page nobody is going to read
/// </summary>
public static partial class EphyraChallenge
{
    /// <summary>Where Tartarus hands out challenges (a GET always gets a fresh one) and takes the answers (POST)</summary>
    public const string ChallengePath = "/.ttrs/challenge";
    public const int ChallengePageStatusCode = 203;

    /// <summary>
    /// Whether a response is Tartarus asking for its challenge to be solved. Reads the body of a 401 to find out, so
    /// the response must have been buffered (which it is unless you asked HttpClient for headers only)
    /// </summary>
    public static async Task<bool> IsChallengeAsync(HttpResponseMessage response, CancellationToken ct = default)
    {
        if ((int)response.StatusCode == ChallengePageStatusCode) return true;
        if (response.StatusCode != HttpStatusCode.Unauthorized) return false;
        if (HasChallengeHeader(response)) return true;
        try
        {
            return IsChallengeRequiredBody(await response.Content.ReadAsStringAsync(ct));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// The same test for when the status and body have already been read. Without the response there's no header to
    /// go by, so a 401 is only recognised from its body
    /// </summary>
    public static bool IsChallenge(HttpStatusCode status, string? body)
    {
        if ((int)status == ChallengePageStatusCode) return true;
        return status == HttpStatusCode.Unauthorized && IsChallengeRequiredBody(body);
    }

    private static bool HasChallengeHeader(HttpResponseMessage response)
    {
        // Not the parsed collection: what follows the scheme isn't something the parser is guaranteed to like
        return response.Headers.NonValidated.TryGetValues("WWW-Authenticate", out var values) &&
               values.Any(value => TartarusSchemeRegex().IsMatch(value));
    }

    private static bool IsChallengeRequiredBody(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return false;
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                   document.RootElement.TryGetProperty("error", out var error) &&
                   error.ValueKind == JsonValueKind.String && error.GetString() == "challenge_required";
        }
        catch (JsonException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"^\s*Tartarus\b", RegexOptions.IgnoreCase)]
    private static partial Regex TartarusSchemeRegex();
}

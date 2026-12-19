using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WonderStreamDeckAddon;

internal static class SpotifyOAuthFlow
{
    public const string DefaultRedirectUri = "http://127.0.0.1:8888/callback";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static async Task<string> GetRefreshTokenAsync(string clientId, string? redirectUri, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            throw new InvalidOperationException("Enter your Spotify Client ID first.");

        string effectiveRedirectUri = string.IsNullOrWhiteSpace(redirectUri)
            ? DefaultRedirectUri
            : redirectUri.Trim();

        if (!Uri.TryCreate(effectiveRedirectUri, UriKind.Absolute, out var parsedRedirect)
            || !parsedRedirect.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
            || !parsedRedirect.IsLoopback
            || parsedRedirect.IsDefaultPort)
        {
            throw new InvalidOperationException(
                $"Invalid Redirect URI '{effectiveRedirectUri}'. Use a loopback HTTP URI with an explicit port, such as {DefaultRedirectUri}");
        }

        IPAddress bindAddress = IPAddress.TryParse(parsedRedirect.Host, out var ip)
            ? ip
            : IPAddress.Loopback;

        using var listener = new TcpListener(bindAddress, parsedRedirect.Port);
        listener.Start();

        string verifier = Base64Url(RandomNumberGenerator.GetBytes(64));
        string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        string state = Base64Url(RandomNumberGenerator.GetBytes(32));
        string authorizeUrl = "https://accounts.spotify.com/authorize"
            + $"?client_id={Uri.EscapeDataString(clientId.Trim())}"
            + "&response_type=code"
            + $"&redirect_uri={Uri.EscapeDataString(effectiveRedirectUri)}"
            + "&scope=user-read-playback-state%20user-modify-playback-state"
            + "&code_challenge_method=S256"
            + $"&code_challenge={Uri.EscapeDataString(challenge)}"
            + $"&state={Uri.EscapeDataString(state)}";

        Process.Start(new ProcessStartInfo(authorizeUrl) { UseShellExecute = true });

        while (true)
        {
            using TcpClient client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            using NetworkStream stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
            string? requestLine = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(requestLine)) continue;

            string[] requestParts = requestLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync(ct).ConfigureAwait(false))) { }

            if (requestParts.Length != 3 || !requestParts[0].Equals("GET", StringComparison.Ordinal))
                continue;

            var callbackUri = new Uri($"{parsedRedirect.GetLeftPart(UriPartial.Authority)}{requestParts[1]}");
            if (!string.Equals(callbackUri.AbsolutePath, parsedRedirect.AbsolutePath, StringComparison.Ordinal))
            {
                WriteResponse(stream, "Waiting for Spotify callback...", statusCode: 404, statusText: "Not Found");
                continue;
            }

            try
            {
                string? returnedState = ReadQueryValue(callbackUri, "state");
                string? code = ReadQueryValue(callbackUri, "code");
                string? error = ReadQueryValue(callbackUri, "error");

                if (!string.Equals(returnedState, state, StringComparison.Ordinal))
                    throw new InvalidOperationException("Spotify authorization state did not match. Please try again.");
                if (!string.IsNullOrWhiteSpace(error))
                    throw new InvalidOperationException($"Spotify authorization was declined or failed ({error}).");
                if (string.IsNullOrWhiteSpace(code))
                    throw new InvalidOperationException("Spotify did not return an authorization code.");

                using var request = new HttpRequestMessage(HttpMethod.Post, "https://accounts.spotify.com/api/token")
                {
                    Content = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["client_id"] = clientId.Trim(),
                        ["grant_type"] = "authorization_code",
                        ["code"] = code,
                        ["redirect_uri"] = effectiveRedirectUri,
                        ["code_verifier"] = verifier
                    })
                };

                using var response = await Http.SendAsync(request, ct).ConfigureAwait(false);
                string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    throw new InvalidOperationException($"Spotify token exchange failed ({(int)response.StatusCode}): {body}");

                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("refresh_token", out var refreshTokenEl)
                    || refreshTokenEl.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(refreshTokenEl.GetString()))
                    throw new InvalidOperationException("Spotify did not return a refresh token. Please authorize again.");

                WriteResponse(stream, "Spotify connected. You can close this browser tab and return to Wonder Widgets.");
                return refreshTokenEl.GetString()!;
            }
            catch (Exception ex)
            {
                WriteResponse(stream, WebUtility.HtmlEncode(ex.Message));
                throw;
            }
        }
    }

    private static string? ReadQueryValue(Uri uri, string name)
    {
        foreach (string part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] pair = part.Split('=', 2);
            if (WebUtility.UrlDecode(pair[0]).Equals(name, StringComparison.Ordinal))
                return pair.Length == 2 ? WebUtility.UrlDecode(pair[1]) : "";
        }
        return null;
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static void WriteResponse(NetworkStream stream, string message, int statusCode = 200, string statusText = "OK")
    {
        byte[] content = Encoding.UTF8.GetBytes($"<!doctype html><meta charset=\"utf-8\"><title>Wonder Widgets</title><p>{message}</p>");
        byte[] headers = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {statusCode} {statusText}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {content.Length}\r\nConnection: close\r\n\r\n");
        stream.Write(headers);
        stream.Write(content);
    }
}

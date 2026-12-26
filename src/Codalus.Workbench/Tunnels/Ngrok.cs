using System.Text.Json;
using System.Text.Json.Nodes;
using Codalus.Workbench.Localization;

namespace Codalus.Workbench.Tunnels;

/// <summary>
/// ngrok's tunnels (ADR 0148) through the user's own <c>ngrok</c> and account: the agent keeps its authtoken in its own
/// configuration, which the IDE never reads or asks for. The account's domain gives the same URL each time.
/// </summary>
public static class Ngrok
{
    public const string ProviderId = "ngrok";

    public const string ToolSetting = "tunnels.ngrok";

    /// <summary>
    /// The command line of a tunnel to <paramref name="local"/>. With listed people, <paramref name="policy"/> is the
    /// file of <see cref="Policy"/>: an agent that doesn't know it refuses to start, so the tunnel is never open to anyone
    /// instead. The log's level is given, as the user's configuration can hide the line with the address. ngrok doesn't check a local HTTPS certificate unless it's told to.
    /// </summary>
    public static IReadOnlyList<string> Arguments(Uri local, IReadOnlyList<string> emails, string policy)
    {
        List<string> arguments = ["http", local.GetLeftPart(UriPartial.Authority), "--log", "stdout", "--log-format", "json", "--log-level", "info"];
        if (emails.Count > 0)
        {
            arguments.AddRange(["--traffic-policy-file", policy]);
        }

        return arguments;
    }

    /// <summary>
    /// The traffic policy that lets in the people listed: a sign-in with Google through ngrok's own application, then a
    /// refusal for every other address. Empty when anyone may come in.
    /// </summary>
    public static string Policy(IReadOnlyList<string> emails)
    {
        if (emails.Count == 0)
        {
            return string.Empty;
        }

        const string Email = "actions.ngrok.oauth.identity.email";
        static string Quote(string text) => "'" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal) + "'";

        // Google gives an address as its owner registered it: as typed here, or in lower case.
        var allowed = emails.SelectMany(e => new[] { e, e.ToLowerInvariant() }).Distinct(StringComparer.Ordinal)
            .Select(e => e.StartsWith("*@", StringComparison.Ordinal) ? $"{Email}.endsWith({Quote(e[1..])})" : $"{Email} == {Quote(e)}");
        return new JsonObject
        {
            ["on_http_request"] = new JsonArray(
                new JsonObject
                {
                    ["actions"] = new JsonArray(new JsonObject { ["type"] = "oauth", ["config"] = new JsonObject { ["provider"] = "google" } }),
                },
                new JsonObject
                {
                    ["expressions"] = new JsonArray($"!({string.Join(" || ", allowed)})"),
                    ["actions"] = new JsonArray(new JsonObject { ["type"] = "deny", ["config"] = new JsonObject { ["status_code"] = 403 } }),
                }),
        }.ToJsonString();
    }

    /// <summary>A line of its JSON log; one that isn't JSON (a usage error, the reason it ends) is a message as it is.</summary>
    public static TunnelToolLine Read(string line)
    {
        if (line.StartsWith('{'))
        {
            try
            {
                using var json = JsonDocument.Parse(line);
                string? Text(string name) => json.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                var message = Text("msg") ?? string.Empty;
                if (Text("lvl") is "eror" or "error" or "crit")
                {
                    var error = Text("err") is { Length: > 0 } text && text is not ("nil" or "<nil>") ? OneLine(text) : null;
                    return new TunnelToolLine(error is null ? message : message.Length > 0 ? message + ": " + error : error, true, null, false);
                }

                var address = message.StartsWith("started ", StringComparison.Ordinal) && Uri.TryCreate(Text("url"), UriKind.Absolute, out var url) && url.Scheme == "https" ? url : null;
                return new TunnelToolLine(address is null ? message : message + " " + address, false, address, address is not null);
            }
            catch (JsonException)
            {
            }
        }

        return new TunnelToolLine(OneLine(line.StartsWith("ERROR:", StringComparison.Ordinal) ? line["ERROR:".Length..] : line), true, null, false);
    }

    /// <summary>An agent without the account's authtoken, or with one that isn't valid, says how to give it one; the rest is in ngrok's words.</summary>
    public static string Explain(string words) =>
        words.Contains("ERR_NGROK_4018", StringComparison.Ordinal) || words.Contains("ERR_NGROK_105", StringComparison.Ordinal) || words.Contains("ERR_NGROK_107", StringComparison.Ordinal)
            ? Localizer.Get("msg.tunnels.ngrokSignIn", "ngrok isn't connected to your account. Copy your authtoken from https://dashboard.ngrok.com/get-started/your-authtoken and run 'ngrok config add-authtoken <token>' in a terminal.")
            : words;

    private static string OneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

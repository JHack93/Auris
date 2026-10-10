using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Auris.PodTestBench.Host;

/// <summary>One command's answer: <c>{"ok":true,"result":…}</c> or <c>{"ok":false,"error":"…"}</c>, one JSON line.</summary>
public sealed record CommandResult(bool Ok, JsonNode? Result = null, string? Error = null)
{
    public static CommandResult Success(JsonNode? result = null) => new(true, result);

    public static CommandResult Failure(string error) => new(false, null, error);

    public string ToJsonLine() =>
        (Ok ? new JsonObject { ["ok"] = true, ["result"] = Result?.DeepClone() } : new JsonObject { ["ok"] = false, ["error"] = Error })
            .ToJsonString(Json.Options);
}

internal static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static readonly JsonSerializerOptions Indented = new(Options) { WriteIndented = true };
}

/// <summary>Splitting a command line: words separated by spaces, double quotes keeping spaces in one word (<c>Alias="Desk mic"</c>).</summary>
internal static class CommandLine
{
    public static List<string> Tokenize(string line)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        var any = false;

        // A driver writing UTF-8 to stdin puts a byte-order mark before the first command.
        foreach (var c in line.TrimStart('﻿'))
        {
            if (c == '"')
            {
                quoted = !quoted;
                any = true;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    any = false;
                }
            }
            else
            {
                current.Append(c);
                any = true;
            }
        }

        if (quoted)
        {
            throw new BenchException("unclosed quote");
        }

        if (any)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }

    /// <summary>Joins arguments back into one line, quoting those with spaces: what <c>ctl</c> sends.</summary>
    public static string Join(IEnumerable<string> args) =>
        string.Join(' ', args.Select(a => a.Contains(' ') && !a.Contains('"') ? QuoteValue(a) : a));

    // name=some text → name="some text", so the field name stays outside the quotes; a bare word with spaces is quoted whole.
    private static string QuoteValue(string arg)
    {
        var eq = arg.IndexOf('=');
        return eq > 0 && !arg[..eq].Contains(' ') ? $"{arg[..(eq + 1)]}\"{arg[(eq + 1)..]}\"" : $"\"{arg}\"";
    }

    /// <summary>Removes the <c>name=value</c> options among <paramref name="names"/> from <paramref name="tokens"/>.</summary>
    public static Dictionary<string, string> TakeOptions(List<string> tokens, params string[] names)
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = tokens.Count - 1; i >= 0; i--)
        {
            var eq = tokens[i].IndexOf('=');
            if (eq > 0 && names.Contains(tokens[i][..eq], StringComparer.OrdinalIgnoreCase))
            {
                options[tokens[i][..eq]] = tokens[i][(eq + 1)..];
                tokens.RemoveAt(i);
            }
        }

        return options;
    }

    /// <summary>Decimal, or hex with <c>0x</c>.</summary>
    public static long Number(string text, string what)
    {
        var hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return long.TryParse(hex ? text[2..] : text, hex ? NumberStyles.HexNumber : NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new BenchException($"{what} must be a number (decimal or 0x hex); got '{text}'");
    }

    public static bool OnOff(string text, string what) => text.ToLowerInvariant() switch
    {
        "on" or "true" or "yes" or "1" => true,
        "off" or "false" or "no" or "0" => false,
        _ => throw new BenchException($"{what} is on or off; got '{text}'"),
    };

    public static byte[] Hex(string text)
    {
        var clean = text.Replace(" ", "").Replace("-", "").Replace(":", "");
        try
        {
            return Convert.FromHexString(clean);
        }
        catch (FormatException)
        {
            throw new BenchException($"'{text}' is not hex bytes");
        }
    }
}

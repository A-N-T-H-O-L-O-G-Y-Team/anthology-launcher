using System.Text;
using System.Text.RegularExpressions;

namespace Anthology.Launcher;

public static class RelayChatWire
{
    // Reserve room for nick!user@host added by the server to the 512-byte IRC line.
    public const int MaximumOutgoingBytes = 380;
    public static IReadOnlyList<string> Messages(string target, string faction, string display, string text)
    {
        if (!Regex.IsMatch(target, @"^(#[A-Za-z0-9_-]{1,50}|[A-Za-z_\[\]\\`^{}|][A-Za-z0-9_\-\[\]\\`^{}|]{0,29})$"))
            throw new InvalidOperationException("Недопустимый адресат IRC.");
        var cleanFaction = Anthology.Mo2.Core.RelayGameNames.NormalizeFaction(faction);
        var name = Clean(display).Replace('☺','_').Replace('☻','_').Replace('★','_');
        if (name.Length > 48) name = name[..48];
        var prefix = $"PRIVMSG {target} :{cleanFaction}☺{name}★";
        var budget = MaximumOutgoingBytes - Encoding.UTF8.GetByteCount(prefix) - 2;
        var result = new List<string>(); var part = new StringBuilder(); var bytes = 0;
        foreach (var rune in Clean(text).EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > budget)
            { result.Add(prefix + part); part.Clear(); bytes = 0; }
            part.Append(rune.ToString()); bytes += rune.Utf8SequenceLength;
        }
        if (part.Length > 0) result.Add(prefix + part);
        return result;
    }
    public static string Clean(string? value) => new string((value ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
    public static string BoundLine(string line)
    {
        var result = new StringBuilder();
        var bytes = 2; // CRLF
        foreach (var rune in Clean(line).EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > MaximumOutgoingBytes) break;
            result.Append(rune.ToString());
            bytes += rune.Utf8SequenceLength;
        }
        return result.ToString();
    }
}

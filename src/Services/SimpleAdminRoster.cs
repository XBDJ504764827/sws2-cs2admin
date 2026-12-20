using System.Globalization;
using System.Text.RegularExpressions;
using SwiftlyS2.Shared.SteamAPI;
using Sws2Cs2Admin.Configuration;
using Sws2Cs2Admin.Contracts;

namespace Sws2Cs2Admin.Services;

internal static partial class SimpleAdminRoster
{
    public const string FileName = "admins_simple.ini";

    private static readonly Dictionary<char, string[]> Flags = new()
    {
        ['b'] = [AdminPermissions.Menu, AdminPermissions.Who, AdminPermissions.Spectate],
        ['c'] = [AdminPermissions.Kick],
        ['d'] = [AdminPermissions.Ban, AdminPermissions.BansView],
        ['e'] = [AdminPermissions.Unban, AdminPermissions.BansView],
        ['f'] = [AdminPermissions.Slay, AdminPermissions.Slap, AdminPermissions.Respawn, AdminPermissions.Freeze],
        ['g'] = [AdminPermissions.ChangeMap],
        ['h'] = [AdminPermissions.MapControl],
        ['i'] = [AdminPermissions.Reload],
        ['j'] = [AdminPermissions.Mute, AdminPermissions.Gag, AdminPermissions.Silence],
        ['o'] = [AdminPermissions.Audit],
        ['z'] = [AdminPermissions.All]
    };

    [GeneratedRegex(@"^""(?<id>[^""]+)""\s+""(?<access>[^""]+)""\s*(?://.*)?$")]
    private static partial Regex EntryPattern();

    public static Dictionary<ulong, AdminEntry> Parse(IEnumerable<string> lines, IEnumerable<string> groups)
    {
        var knownGroups = groups.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<ulong, AdminEntry>();
        var lineNumber = 0;
        foreach (var raw in lines)
        {
            lineNumber++;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal)) continue;

            var match = EntryPattern().Match(line);
            if (!match.Success) throw Error("Expected two quoted fields: SteamID and access.");
            var identity = match.Groups["id"].Value.Trim();
            var steamId = ParseIdentity(identity) ?? throw Error("Invalid SteamID or SteamID64.");
            var entry = new AdminEntry { Name = identity };
            if (!result.TryAdd(steamId, entry)) throw Error("Duplicate Steam account.");

            var access = match.Groups["access"].Value.Trim();
            var separator = access.IndexOf(':');
            if (separator >= 0)
            {
                if (!int.TryParse(access.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out var immunity))
                    throw Error("Invalid immunity level.");
                entry.Immunity = immunity;
                access = access[(separator + 1)..].Trim();
            }

            if (access.StartsWith('@'))
            {
                var group = access[1..].Trim();
                if (group.Length == 0 || !knownGroups.Contains(group)) throw Error("Unknown group in admins.jsonc.");
                entry.Groups.Add(group);
            }
            else
            {
                if (access.Length == 0) throw Error("Missing permission flags.");
                foreach (var flag in access)
                {
                    if (!Flags.TryGetValue(flag, out var permissions)) throw Error($"Unknown permission flag '{flag}'.");
                    entry.Permissions.AddRange(permissions);
                }
            }
        }
        return result;

        FormatException Error(string message) => new($"{FileName}:{lineNumber}: {message}");
    }

    private static ulong? ParseIdentity(string identity)
    {
        const ulong individualBase = 76561197960265728UL;
        if (identity.Length == 17 && ulong.TryParse(identity, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            return id is > individualBase and <= individualBase + uint.MaxValue ? id : null;
        }

        // Steam2 encodes the account ID as 2 * Y + X. Reject overflow before Swiftly converts it.
        if (!identity.StartsWith("STEAM_0:", StringComparison.Ordinal) && !identity.StartsWith("STEAM_1:", StringComparison.Ordinal))
            return null;
        var account = identity.AsSpan(identity.LastIndexOf(':') + 1);
        if (!int.TryParse(account, NumberStyles.None, CultureInfo.InvariantCulture, out _)) return null;
        var steamId = SteamIdParser.ParseToSteamId64(identity);
        return steamId > individualBase ? steamId : null;
    }
}

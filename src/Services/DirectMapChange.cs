using Sws2Cs2MapManager.Contracts;

namespace Sws2Cs2Admin.Services;

internal static class DirectMapChange
{
    public static (MapInfo? Exact, MapInfo[] Candidates) Resolve(IReadOnlyList<MapInfo> maps, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return (null, []);

        var exact = maps.Where(map =>
            map.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
            || (map.Kind == MapKind.Local && map.Value.Equals(name, StringComparison.OrdinalIgnoreCase)))
            .Take(2).ToArray();

        // Partial names always require a click, even when only one map matches.
        if (exact.Length == 1) return (exact[0], []);
        if (exact.Length > 1) return (null, []);
        return (null, maps.Where(map => map.Name.Contains(name, StringComparison.OrdinalIgnoreCase)).ToArray());
    }
}

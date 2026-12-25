using Sws2Cs2MapManager.Contracts;

namespace Sws2Cs2Admin.Services;

internal static class DirectMapChange
{
    // The console has no picker. Reject ambiguous names without materializing partial matches.
    public static MapInfo? Resolve(IReadOnlyList<MapInfo> maps, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;

        MapInfo? exact = null;
        foreach (var map in maps)
        {
            if (!map.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                && !(map.Kind == MapKind.Local && map.Value.Equals(name, StringComparison.OrdinalIgnoreCase))) continue;
            if (exact is not null) return null;
            exact = map;
        }
        return exact;
    }
}

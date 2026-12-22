using SwiftlyS2.Shared;
using Sws2Cs2Admin.Contracts;
using Sws2Cs2Admin.Services;
using Sws2Cs2MapManager.Configuration;
using Sws2Cs2MapManager.Contracts;
using Sws2Cs2MapManager.Services;

var checks = 0;
var core = new FakeCore();
core.Engine.Installed.Add("de_dust2");
using var manager = new MapManagerService(core, new MapManagerSettings(),
[
    new ConfiguredMap { Name = "Dust II", MapName = "de_dust2" },
    new ConfiguredMap { Name = "kz_asteroid_beach", WorkshopId = "3771237485" },
    new ConfiguredMap { Name = "Duplicate", MapName = "de_inferno" },
    new ConfiguredMap { Name = "DUPLICATE", WorkshopId = "456" }
]);
var resets = 0;
manager.MapChangeControlChanged += (_, _) => resets++;
MapChangeRequestStatus Change(string name) =>
    DirectMapChange.Resolve(manager.GetMaps(), name) is { } map
        ? manager.ForceChange(map.Id, "admin:123").Status
        : MapChangeRequestStatus.MapNotFound;

var searchMaps = new[] { "kz_awesome", "KZ_Atlas", "kz_amber", "kz_ash", "kz_arc", "kz_asteroid_beach",
    "old_kz_arc", "kz_beta" }.Select((name, i) => new MapInfo($"map:{i}", name, MapKind.Local, $"file_{i}")).ToArray();
var matches = MapSearch.NameMatches(searchMaps, "KZ_a");
Check(DirectMapChange.Resolve(searchMaps, "KZ_a") is null && matches.SequenceEqual(searchMaps.Take(7)),
    "Name fragments match anywhere in catalog order across pages");
var partial = MapSearch.NameMatches(searchMaps, "ARC");
Check(DirectMapChange.Resolve(searchMaps, "ARC") is null && partial.SequenceEqual([searchMaps[4], searchMaps[6]]),
    "Suffixes match without regard to case");
var one = MapSearch.NameMatches(searchMaps, "stero");
Check(DirectMapChange.Resolve(searchMaps, "stero") is null && one.Single() == searchMaps[5], "A single partial match still requires a click");
var full = DirectMapChange.Resolve([.. searchMaps, new MapInfo("map:z", "kz_a", MapKind.Local, "z")], "KZ_A");
Check(full?.Id == "map:z", "A unique complete name takes priority");
foreach (var query in new[] { "", "   ", "no_match", "file_", "map:", "37712" })
{
    var result = DirectMapChange.Resolve(searchMaps, query);
    Check(result is null && (string.IsNullOrWhiteSpace(query) || MapSearch.NameMatches(searchMaps, query).Length == 0), $"No picker for '{query}'");
}

var grotto = new MapInfo("map:kz_grotto", "kz_grotto", MapKind.Local, "kz_grotto");
var tt = MapSearch.NameMatches([grotto, new MapInfo("map:tt", "kz_beta", MapKind.Local, "tt_beta"),
    new MapInfo("workshop:23", "kz_liTTle", MapKind.Workshop, "23")], "tt");
Check(tt.Select(map => map.Name).SequenceEqual(["kz_grotto", "kz_liTTle"]),
    "!map tt finds every matching display name and ignores partial IDs and file names");

Check(!PermissionMatcher.Matches([AdminPermissions.MapControl, AdminPermissions.Menu], AdminPermissions.ChangeMap),
    "Menu and cancel privileges alone do not include map changes");
Check(PermissionMatcher.Matches([AdminPermissions.All], AdminPermissions.ChangeMap)
    && PermissionMatcher.Matches([AdminPermissions.All], AdminPermissions.MapControl), "Owner has both permissions");

manager.ScheduleChange("workshop:456", 5, "rtv");
var choice = MapSearch.NameMatches(manager.GetMaps(), "roid").Single();
Check(choice.Id == "workshop:3771237485" && manager.GetChangeState().Source == "rtv" && resets == 0,
    "Opening or dismissing the picker does not interrupt an RTV countdown");
foreach (var name in new[] { "kz_a", "missing", "duplicate", "de_dust2;quit", "3771237485" })
{
    Check(Change(name) == MapChangeRequestStatus.MapNotFound, $"Reject non-unique or unknown name '{name}'");
}
Check(manager.GetChangeState().Source == "rtv" && resets == 0 && core.Engine.Commands.Count == 0,
    "Rejected requests leave the original countdown alone");
Check(Change("dUsT II") == MapChangeRequestStatus.ChangeStarted && resets == 1
    && core.Engine.Commands.SequenceEqual(["changelevel de_dust2"]), "Full display name replaces countdown immediately");
core.Scheduler.RunNext(ignoreCancellation: true);
Check(core.Engine.Commands.Count == 1, "Old countdown cannot override the direct change");

manager.SetChangesPaused(true, "Owner");
Check(Change("de_dust2") == MapChangeRequestStatus.ChangeStarted && manager.GetChangeState().IsPaused
    && core.Engine.Commands.Count == 2, "A forced change skips pause without resuming ordinary requests");
manager.SetChangesPaused(false, "Owner");
var before = resets;
Check(manager.ForceChange(choice.Id, "admin:123").Status == MapChangeRequestStatus.DownloadStarted && resets == before + 1
    && manager.GetChangeState().Source == "admin:123" && core.Engine.Commands.Last() == "mm_download_addon 3771237485",
    "Clicking a search result clears active ballots and requests its Workshop download immediately");
Check(Change("kz_asteroid_beach") == MapChangeRequestStatus.DownloadAlreadyPending
    && core.Engine.Commands.Count == 3 && resets == before + 2, "Repeat requests preserve the running download");
core.Event.Downloaded("3771237485");
core.Scheduler.RunNext();
core.Scheduler.RunNext();
Check(core.Engine.Commands.Last() == "host_workshop_map 3771237485", "Downloaded map uses the catalog ID");
Check(Change("de_dust2") == MapChangeRequestStatus.ChangeStarted && core.Engine.Commands.Last() == "changelevel de_dust2",
    "A local file name works even with a different display name");
core.Scheduler.Work.Clear();
manager.ScheduleChange("workshop:456", 0, "rtv");
core.Event.Downloaded("456"); // Already queued before the administrator took over.
var oldDownload = core.Scheduler.Work[0].Token;
Check(Change("kz_asteroid_beach") == MapChangeRequestStatus.DownloadStarted && oldDownload.IsCancellationRequested,
    "A new !map supersedes a different download");
core.Scheduler.RunNext(ignoreCancellation: true);
core.Scheduler.RunNext(ignoreCancellation: true);
core.Event.Downloaded("456"); // A late notification for the old destination.
Check(manager.GetChangeState() is { IsForced: true, PendingMap.Id: "workshop:3771237485" }
    && !core.Engine.Commands.Contains("host_workshop_map 456") && core.Scheduler.Work.Count == 1,
    "Neither queued nor late download notifications can issue the old change");
core.Event.Downloaded("3771237485");
Check(Change("Dust II") == MapChangeRequestStatus.ChangeStarted, "A later !map can replace another forced request");
var issued = core.Engine.Commands.Count;
while (core.Scheduler.Work.Count > 0) core.Scheduler.RunNext(ignoreCancellation: true);
Check(core.Engine.Commands.Count == issued && core.Engine.Commands.Last() == "changelevel de_dust2",
    "Only the latest target can change the map");
Console.WriteLine($"Passed {checks} direct map change checks.");

void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    checks++;
}

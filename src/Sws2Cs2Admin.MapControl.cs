using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared.Commands;
using SwiftlyS2.Shared.Players;
using Sws2Cs2Admin.Contracts;
using Sws2Cs2Admin.Services;
using Sws2Cs2MapManager.Contracts;
using Sws2Cs2MapManager.Shared;
using Sws2Cs2Menus.Contracts;

namespace Sws2Cs2Admin;

public partial class Sws2Cs2Admin
{
    private IMenuDefinition BuildMapManagementMenu(IPlayer player)
    {
        var text = Core.Translation.GetPlayerLocalizer(player);
        var state = _mapManager?.GetChangeState();
        var status = state is null ? text["cs2admin.menu.mapmanager.unavailable"]
            : state.IsPaused && !state.IsForced ? text["cs2admin.mapcontrol.paused_by", state.PausedBy ?? "-"]
            : state.PendingMap is null ? text["cs2admin.mapcontrol.idle"]
            : text["cs2admin.mapcontrol.pending", state.PendingMap.Name, state.Source ?? "-",
                state.IsDownloading ? text["cs2admin.mapcontrol.downloading"]
                    : Math.Max(0, (int)Math.Ceiling((state.ScheduledAt!.Value - DateTimeOffset.UtcNow).TotalSeconds)) + "s"];
        var canControl = _mapManager is not null && _admins.HasPermission(player, AdminPermissions.MapControl);
        return _menus!.CreateMenu(text["cs2admin.menu.maps"])
            .Id("admin.mapcontrol")
            .Comment(status)
            .PageSize(5)
            .ShowBack()
            .ShowClose()
            .CloseOnSelect(false)
            .AddOption(option => option.Id("maps").Text(text["cs2admin.mapcontrol.browse"])
                .Disabled(_mapManager is null || !_admins.HasPermission(player, AdminPermissions.ChangeMap))
                .OnSelected(context =>
                {
                    if (_admins.HasPermission(context.Player, AdminPermissions.ChangeMap))
                        context.Service.OpenSubMenu(context.Player, BuildMapsMenu(context.Player, text));
                }))
            .AddOption(option => option.Id("cancel-map").Text(text["cs2admin.mapcontrol.cancel"])
                .Comment(text["cs2admin.mapcontrol.cancel_hint"])
                .Disabled(!canControl)
                .OnSelected(context =>
                {
                    ControlMapChange(AdminActor.FromPlayer(context.Player), "cancel");
                    RefreshMapControls(context.Player);
                }))
            .AddOption(option => option.Id("pause-maps").Text(text["cs2admin.mapcontrol.pause"])
                .Comment(text["cs2admin.mapcontrol.pause_hint"])
                .Disabled(!canControl || state!.IsPaused)
                .OnSelected(context =>
                {
                    ControlMapChange(AdminActor.FromPlayer(context.Player), "pause");
                    RefreshMapControls(context.Player);
                }))
            .AddOption(option => option.Id("resume-maps").Text(text["cs2admin.mapcontrol.resume"])
                .Disabled(!canControl || !state!.IsPaused)
                .OnSelected(context =>
                {
                    ControlMapChange(AdminActor.FromPlayer(context.Player), "resume");
                    RefreshMapControls(context.Player);
                }))
            .AddOption("refresh", text["cs2admin.mapcontrol.refresh"], context => RefreshMapControls(context.Player))
            .Build();
    }

    private void RefreshMapControls(IPlayer player)
    {
        if (_menus is not { IsAvailable: true }) return;
        if (_menus.GetCurrentMenu(player)?.Id == "admin.mapcontrol")
            _menus.ReplaceCurrent(player, BuildMapManagementMenu(player));
    }

    [Command("map", false, "", "Force a change to a configured map by name or ID")]
    public void MapCommand(ICommandContext context)
    {
        if (!AuthorizeMapCommand(context, out var actor)) return;
        var localizer = Localizer(context);
        var name = JoinArgs(context.Args, 0);
        if (name.Length == 0)
        {
            Reply(context, localizer, "cs2admin.usage.map");
            return;
        }
        if (_mapManager is not { } manager)
        {
            Reply(context, localizer, "cs2admin.menu.mapmanager.unavailable");
            return;
        }

        if (actor.Player is { } player)
        {
            SearchMaps(player, manager, name);
            return;
        }

        // Server console has no HUD and accepts only an unambiguous configured name.
        var exact = DirectMapChange.Resolve(manager.GetMaps(), name);
        if (exact is not null) ForceMap(actor, exact, context);
        else
        {
            _audit.Log(actor, "map.force", details: $"{name} (MapNotFound)", success: false);
            Reply(context, localizer, "cs2admin.action.map.exact_name");
        }
    }

    private bool AuthorizeMapCommand(ICommandContext context, out AdminActor actor)
    {
        actor = AdminActor.Console;
        if (context.IsSentByPlayer && context.Sender is not { IsValid: true, IsFakeClient: false, SteamID: > 0 })
            return false;
        actor = Actor(context);
        return CheckPermission(context, actor, AdminPermissions.ChangeMap);
    }

    [Command("addmap", false, "", "Add a map name and Workshop ID to the configured catalog")]
    public void AddMapCommand(ICommandContext context)
    {
        if (!AuthorizeMapCommand(context, out var actor)) return;
        var args = context.Args;
        var name = args.Length >= 2 ? string.Join(' ', args[..^1]).Trim() : "";
        if (!WorkshopInput.ValidName(name) || !WorkshopInput.TryNormalizeId(args[^1], out var id))
        {
            Reply(context, Localizer(context), "cs2admin.usage.addmap");
            return;
        }
        if (_mapManager is not { } manager)
        {
            Reply(context, Localizer(context), "cs2admin.menu.mapmanager.unavailable");
            return;
        }
        var slot = actor.Player?.PlayerID;
        manager.AddWorkshopMap(name, id, result =>
        {
            if (!_loaded || manager != _mapManager) return;
            _audit.Log(actor, "map.add", details: $"{name} {id} ({result.Status})", success: result.Status == MapAddStatus.Added);
            var key = result.Status switch
            {
                MapAddStatus.Added => "cs2admin.addmap.added",
                MapAddStatus.DuplicateName => "cs2admin.addmap.name_exists",
                MapAddStatus.DuplicateId => "cs2admin.addmap.id_exists",
                MapAddStatus.Busy => "cs2admin.addmap.busy",
                MapAddStatus.Invalid => "cs2admin.usage.addmap",
                _ => "cs2admin.addmap.failed"
            };
            if (slot is null)
                Core.Logger.LogInformation("{Message}", Core.Localizer[key, result.Name, result.Value]);
            else if (Core.PlayerManager.GetPlayer(slot.Value) is { IsValid: true } current && current.SteamID == actor.SteamId)
                ReplyMapChange(current, Core.Translation.GetPlayerLocalizer(current), key, result.Name, result.Value);
        });
    }

    [Command("wmap", false, "", "Directly host a numeric Workshop ID without changing the map catalog")]
    public void WorkshopMapCommand(ICommandContext context)
    {
        if (!AuthorizeMapCommand(context, out var actor)) return;
        if (context.Args.Length != 1 || !WorkshopInput.TryNormalizeId(context.Args[0], out var id))
        {
            Reply(context, Localizer(context), "cs2admin.usage.wmap");
            return;
        }
        if (_mapManager is not { } manager)
        {
            Reply(context, Localizer(context), "cs2admin.menu.mapmanager.unavailable");
            return;
        }
        var result = manager.ForceWorkshopChange(id, actor.IsConsole ? "admin:console" : $"admin:{actor.SteamId}");
        var issued = result.Status == MapChangeRequestStatus.ChangeStarted;
        _audit.Log(actor, "map.workshop", details: $"{id} ({result.Status})", success: issued);
        if (issued && actor.IsConsole) Reply(context, Core.Localizer, "cs2admin.wmap.issued", id);
        else if (!issued && (actor.IsConsole || result.Map is null))
            Reply(context, Localizer(context), "cs2admin.wmap.failed", id);
    }

    private readonly MapSearchPicker _mapSearches = new(MenuLayout.MapChangePicker, "admin.map.force",
        "cs2admin.menu.map.matches", "cs2admin.menu.failed");

    private void SearchMaps(IPlayer player, IMapManagerService manager, string query)
    {
        var menus = _menus;
        _mapSearches.Open(Core, player, manager, menus, query,
            _hudReady?.Invoke() == true,
            () => _loaded && manager == _mapManager && menus == _menus,
            current => _admins.HasPermission(current, AdminPermissions.ChangeMap),
            SelectForcedMap);
    }

    private void SelectForcedMap(IPlayer player, MapChoice choice)
    {
        var actor = AdminActor.FromPlayer(player);
        if (!_admins.HasPermission(player, AdminPermissions.ChangeMap))
        {
            _audit.Log(actor, "permission.denied", details: AdminPermissions.ChangeMap, success: false);
            ReplyMapChange(player, Core.Translation.GetPlayerLocalizer(player), "cs2admin.no_permission");
            return;
        }

        if (_mapManager?.SelectMap(choice) is { } map) ForceMap(actor, map);
        else player.SendChat(Core.Translation.GetPlayerLocalizer(player)["mapsearch.expired"]);
    }

    private void ForceMap(AdminActor actor, MapInfo map, ICommandContext? command = null)
    {
        void Send(string key, params object[] args)
        {
            if (command is not null) Reply(command, Localizer(command), key, args);
            else if (actor.Player is { } player) ReplyMapChange(player, Core.Translation.GetPlayerLocalizer(player), key, args);
        }

        if (_mapManager is not { } manager)
        {
            Send("cs2admin.menu.mapmanager.unavailable");
            return;
        }

        var source = actor.IsConsole ? "admin:console" : $"admin:{actor.SteamId}";
        // ForceChange validates the stable ID against the live catalog before replacing a pending change.
        var result = manager.ForceChange(map.Id, source);
        var accepted = result.Status is MapChangeRequestStatus.ChangeStarted or MapChangeRequestStatus.DownloadStarted
            or MapChangeRequestStatus.DownloadAlreadyPending or MapChangeRequestStatus.Scheduled;
        _audit.Log(actor, "map.force", details: $"{map.Id} ({result.Status})", success: accepted);
        if (accepted && command is not null && actor.Player is { } player
            && _menus?.GetCurrentMenu(player)?.Layout == MenuLayout.MapChangePicker)
            _menus.Close(player);

        // The shared progress handler broadcasts actual changes, downloads and engine failures.
        switch (result.Status)
        {
            case MapChangeRequestStatus.MapNotFound:
                Send("cs2admin.action.map.not_found");
                break;
            case MapChangeRequestStatus.Paused:
                Send("cs2admin.mapcontrol.paused");
                break;
            case MapChangeRequestStatus.Busy:
                Send("cs2admin.action.map.busy");
                break;
            case MapChangeRequestStatus.DownloadAlreadyPending:
                Send("cs2admin.action.map.download_pending", result.Map?.Name ?? map.Name);
                break;
            case MapChangeRequestStatus.Failed when result.Map is null:
                Send("cs2admin.menu.mapmanager.unavailable");
                break;
        }
    }

    [Command("cancelmap", false, "", "Cancel the pending managed map change")]
    public void CancelMapCommand(ICommandContext context) => ControlMapChange(Actor(context), "cancel");

    [Command("pausemaps", false, "", "Pause map changes and cancel pending work")]
    public void PauseMapsCommand(ICommandContext context) => ControlMapChange(Actor(context), "pause");

    [Command("resumemaps", false, "", "Resume accepting map changes without reviving cancelled work")]
    public void ResumeMapsCommand(ICommandContext context) => ControlMapChange(Actor(context), "resume");

    private void ControlMapChange(AdminActor actor, string action)
    {
        var localizer = actor.Player is null ? Core.Localizer : Core.Translation.GetPlayerLocalizer(actor.Player);
        void Send(string key)
        {
            if (actor.Player is null) Core.Logger.LogInformation("{Message}", localizer[key]);
            else ReplyMapChange(actor.Player, localizer, key);
        }
        if (!actor.IsConsole && !_admins.HasPermission(actor.SteamId, AdminPermissions.MapControl))
        {
            _audit.Log(actor, "map." + action + ".denied");
            Send("cs2admin.no_permission");
            return;
        }
        if (_mapManager is null)
        {
            Send("cs2admin.menu.mapmanager.unavailable");
            return;
        }
        if (action == "cancel")
        {
            Send(_mapManager.CancelPendingChange() ? "cs2admin.mapcontrol.cancel_success" : "cs2admin.mapcontrol.nothing");
        }
        else
        {
            var paused = action == "pause";
            if (_mapManager.GetChangeState().IsPaused == paused)
            {
                Send(paused ? "cs2admin.mapcontrol.paused" : "cs2admin.mapcontrol.idle");
                return;
            }
            _mapManager.SetChangesPaused(paused, actor.Name);
            BroadcastMapMessage(paused ? "cs2admin.mapcontrol.pause_success" : "cs2admin.mapcontrol.resume_success", actor.Name);
        }
        _audit.Log(actor, "map." + action);
    }
}

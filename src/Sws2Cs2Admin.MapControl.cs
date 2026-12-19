using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared.Commands;
using SwiftlyS2.Shared.Players;
using Sws2Cs2Admin.Contracts;
using Sws2Cs2Admin.Services;
using Sws2Cs2MapManager.Contracts;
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

    [Command("map", false, "", "Force a map change by full name or choose from matching map names")]
    public void MapCommand(ICommandContext context)
    {
        if (context.IsSentByPlayer && context.Sender is not { IsValid: true, IsFakeClient: false, SteamID: > 0 })
        {
            return;
        }

        var actor = Actor(context);
        if (!CheckPermission(context, actor, AdminPermissions.ChangeMap))
        {
            return;
        }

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

        var (exact, candidates) = DirectMapChange.Resolve(manager.GetMaps(), name);
        if (exact is not null)
        {
            ForceMap(actor, exact, context);
            return;
        }

        if (actor.Player is not { } player || candidates.Length == 0)
        {
            _audit.Log(actor, "map.force", details: $"{name} (MapNotFound)", success: false);
            Reply(context, localizer, "cs2admin.action.map.exact_name");
            return;
        }

        if (_menus is not { IsAvailable: true } menus)
        {
            Reply(context, localizer, "cs2admin.menu.unavailable");
            return;
        }

        var builder = menus.CreateMenu(localizer["cs2admin.menu.map.matches", name, candidates.Length])
            .Id($"admin.map.force.{player.PlayerID}.{Guid.NewGuid():N}")
            .Layout(MenuLayout.MapChangePicker)
            .PageSize(5)
            .ShowBack(false)
            .ShowClose()
            .CloseOnSelect();

        var duplicates = candidates.GroupBy(map => map.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var map in candidates)
        {
            builder.AddOption(option => option
                .Id($"map-{map.Id}")
                .Text(duplicates.Contains(map.Name) ? $"{map.Name} ({map.Value})" : map.Name)
                .Tag(new MapMenuOptionAppearance(map.CkzNubTier, map.CkzProTier, map.VnlNubTier, map.VnlProTier, map.Id))
                .OnSelected(selection => SelectForcedMap(selection, actor.SteamId, map)));
        }

        var result = menus.Open(player, builder.Build());
        if (result != MenuOpenResult.Opened)
            Reply(context, localizer, "cs2admin.menu.failed", result.ToString());
    }

    private void SelectForcedMap(MenuOptionContext selection, ulong owner, MapInfo map)
    {
        var player = selection.Player;
        if (!_loaded || !player.IsValid || player.IsFakeClient || player.SteamID != owner
            || _menus?.GetCurrentMenu(player)?.Id != selection.Menu.Id) return;

        var actor = AdminActor.FromPlayer(player);
        if (!_admins.HasPermission(player, AdminPermissions.ChangeMap))
        {
            _audit.Log(actor, "permission.denied", details: AdminPermissions.ChangeMap, success: false);
            ReplyMapChange(player, Core.Translation.GetPlayerLocalizer(player), "cs2admin.no_permission");
            return;
        }

        ForceMap(actor, map);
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

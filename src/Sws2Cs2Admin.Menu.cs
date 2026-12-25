using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.Translation;
using Sws2Cs2Admin.Contracts;
using Sws2Cs2Admin.Models;
using Sws2Cs2Admin.Services;
using Sws2Cs2MapManager.Contracts;
using Sws2Cs2Menus.Contracts;

namespace Sws2Cs2Admin;

/// <summary>
/// Admin panel built with the shared sws2-cs2menus service.
/// </summary>
public partial class Sws2Cs2Admin
{
    private IMenuDefinition BuildAdminMenu(IPlayer admin)
    {
        var localizer = Core.Translation.GetPlayerLocalizer(admin);
        var canManagePlayers = HasAnyPermission(admin, AdminPermissions.Kick, AdminPermissions.Slay,
            AdminPermissions.Slap, AdminPermissions.Respawn, AdminPermissions.Freeze, AdminPermissions.Mute,
            AdminPermissions.Gag, AdminPermissions.Silence, AdminPermissions.Ban, AdminPermissions.Spectate);

        return _menus!.CreateMenu(localizer["cs2admin.menu.title"])
            .Id("admin.root")
            .Layout(MenuLayout.Sidebar)
            .Comment(localizer["cs2admin.menu.comment"])
            .PageSize(4)
            .ShowBack(false)
            .ShowClose()
            .CloseOnSelect(false)
            .AddOption(option => option
                .Id("players")
                .Text(localizer["cs2admin.menu.players"])
                .Comment(localizer["cs2admin.menu.players.comment"])
                .Disabled(!canManagePlayers)
                .OnSelected(context => context.Service.OpenSubMenu(context.Player,
                    BuildPlayersMenu(context.Player, AdminActor.FromPlayer(context.Player), localizer))))
            .AddOption(option => option
                .Id("maps")
                .Text(localizer["cs2admin.menu.maps"])
                .Comment(localizer["cs2admin.menu.maps.comment"])
                .Disabled(!HasAnyPermission(admin, AdminPermissions.ChangeMap, AdminPermissions.MapControl))
                .OnSelected(context =>
                {
                    if (HasAnyPermission(context.Player, AdminPermissions.ChangeMap, AdminPermissions.MapControl))
                    {
                        context.Service.OpenSubMenu(context.Player, BuildMapManagementMenu(context.Player));
                    }
                }))
            .AddOption(option => option.Id("bans")
                .Text(localizer["cs2admin.menu.bans"])
                .Disabled(!_admins.HasPermission(admin, AdminPermissions.BansView))
                .OnSelected(context => context.Service.OpenSubMenu(context.Player, BuildBanFilters(context.Player))))
            .AddOption(option => option.Id("server")
                .Text(localizer["cs2admin.menu.server"])
                .OnSelected(context => context.Service.OpenSubMenu(context.Player,
                    BuildServerMenu(context.Player, AdminActor.FromPlayer(context.Player), localizer))))
            .Build();
    }

    private IMenuDefinition BuildPlayersMenu(IPlayer admin, AdminActor actor, ILocalizer localizer)
    {
        var builder = _menus!.CreateMenu(localizer["cs2admin.menu.players"])
            .Id($"admin.players.{admin.PlayerID}")
            .Comment(localizer["cs2admin.menu.players.help"])
            .PageSize(_settings.Menu.PageSize)
            .ShowBack()
            .ShowClose()
            .CloseOnSelect(false);

        var players = Core.PlayerManager.GetAllValidPlayers()
            .Where(player => !player.IsFakeClient)
            .OrderBy(player => player.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (players.Length == 0)
        {
            builder.AddOption(option => option
                .Id("empty")
                .Text(localizer["cs2admin.menu.no_players"])
                .Disabled());
            return builder.Build();
        }

        foreach (var target in players)
        {
            var canTarget = _admins.CanTarget(actor, target);
            var canObserve = _admins.HasPermission(admin, AdminPermissions.Spectate)
                && target.IsAlive && target.SteamID != admin.SteamID;
            builder.AddOption(option => option
                .Id($"target-{target.PlayerID}")
                .Text($"{target.Name} [{TargetResolver.TeamName(target)}]")
                .Comment(canTarget ? $"#{target.PlayerID}  ·  {target.SteamID}" : localizer[canObserve ? "cs2admin.menu.protected.spectate" : "cs2admin.menu.protected"])
                .Disabled(!canTarget && !canObserve)
                .OnSelected(context =>
                {
                    if (canTarget || canObserve)
                    {
                        context.Service.OpenSubMenu(context.Player, BuildPlayerActionMenu(admin, actor, target, localizer));
                    }
                }));
        }

        return builder.Build();
    }

    private IMenuDefinition BuildPlayerActionMenu(
        IPlayer admin,
        AdminActor actor,
        IPlayer target,
        ILocalizer localizer)
    {
        var builder = _menus!.CreateMenu($"{localizer["cs2admin.menu.actions"]}: {target.Name}")
            .Id($"admin.actions.{admin.PlayerID}.{target.PlayerID}")
            .Comment($"#{target.PlayerID} | {target.SteamID}")
            .PageSize(_settings.Menu.PageSize)
            .ShowBack()
            .ShowClose()
            .CloseOnSelect(false);

        var canTarget = _admins.CanTarget(actor, target);
        var targetSteam = target.SteamID;
        builder.AddOption(option => option.Id("spectate")
            .Text(localizer["cs2admin.menu.action.spectate"])
            .Comment(localizer["cs2admin.menu.action.spectate.help"])
            .Hidden(!_admins.HasPermission(admin, AdminPermissions.Spectate))
            .Disabled(!target.IsAlive || targetSteam == admin.SteamID)
            .OnSelected(context =>
            {
                if (_actions.Spectate(AdminActor.FromPlayer(context.Player), target, targetSteam))
                    context.Service.Close(context.Player);
            }));

        builder.AddOption(option => option
            .Id("kick")
            .Text(localizer["cs2admin.menu.action.kick"])
            .Tag(new MenuOptionAppearance("", Destructive: true))
            .Hidden(!canTarget || !_admins.HasPermission(admin, AdminPermissions.Kick))
            .OnSelected(context => context.Service.OpenSubMenu(
                context.Player,
                BuildKickConfirmMenu(admin, actor, target, localizer))));

        builder.AddOption(option => option
            .Id("ban")
            .Text(localizer["cs2admin.menu.action.ban"])
            .Tag(new MenuOptionAppearance("", Destructive: true))
            .Hidden(!canTarget || !_admins.HasPermission(admin, AdminPermissions.Ban))
            .OnSelected(context => context.Service.OpenSubMenu(
                context.Player,
                BuildBanDurationMenu(admin, actor, target, localizer))));

        builder.AddOption(option => option
            .Id("slay")
            .Text(localizer["cs2admin.menu.action.slay"])
            .Hidden(!canTarget || !_admins.HasPermission(admin, AdminPermissions.Slay))
            .OnSelected(context => _actions.Slay(actor, target)));

        builder.AddOption(option => option
            .Id("slap")
            .Text(localizer["cs2admin.menu.action.slap"])
            .Hidden(!canTarget || !_admins.HasPermission(admin, AdminPermissions.Slap))
            .OnSelected(context => _actions.Slap(actor, target, 10)));

        builder.AddOption(option => option
            .Id("respawn")
            .Text(localizer["cs2admin.menu.action.respawn"])
            .Hidden(!canTarget || !_admins.HasPermission(admin, AdminPermissions.Respawn))
            .OnSelected(context => _actions.Respawn(actor, target)));

        builder.AddOption(option => option
            .Id("freeze")
            .Text(localizer["cs2admin.menu.action.freeze"])
            .Hidden(!canTarget || !_admins.HasPermission(admin, AdminPermissions.Freeze))
            .OnSelected(context => _actions.Freeze(actor, target, 5)));

        var commDuration = _settings.Comms.DefaultDurationMinutes > 0
            ? TimeSpan.FromMinutes(_settings.Comms.DefaultDurationMinutes)
            : (TimeSpan?)null;

        builder.AddOption(option => option
            .Id("mute")
            .Text(localizer["cs2admin.menu.action.mute"])
            .Hidden(!canTarget || !_admins.HasPermission(admin, AdminPermissions.Mute))
            .OnSelected(context => _actions.Mute(actor, target, commDuration, localizer["cs2admin.menu.reason.comm"])));

        builder.AddOption(option => option
            .Id("gag")
            .Text(localizer["cs2admin.menu.action.gag"])
            .Hidden(!canTarget || !_admins.HasPermission(admin, AdminPermissions.Gag))
            .OnSelected(context => _actions.Gag(actor, target, commDuration, localizer["cs2admin.menu.reason.comm"])));

        builder.AddOption(option => option
            .Id("silence")
            .Text(localizer["cs2admin.menu.action.silence"])
            .Hidden(!canTarget || !_admins.HasPermission(admin, AdminPermissions.Silence))
            .OnSelected(context => _actions.Silence(actor, target, commDuration, localizer["cs2admin.menu.reason.comm"])));


        return builder.Build();
    }

    private IMenuDefinition BuildKickConfirmMenu(IPlayer admin, AdminActor actor, IPlayer target, ILocalizer localizer)
    {
        var builder = _menus!.CreateMenu(localizer["cs2admin.action.kick.confirm", target.Name])
            .Id($"admin.kick.confirm.{admin.PlayerID}.{target.PlayerID}")
            .Layout(MenuLayout.Confirmation)
            .Comment(localizer["cs2admin.menu.kick.warning", target.Name, target.SteamID])
            .PageSize(_settings.Menu.PageSize)
            .ShowBack()
            .ShowClose()
            .CloseOnSelect();

        builder.AddOption(option => option
            .Id("confirm")
            .Text(localizer["cs2admin.menu.action.kick.confirm"])
            .Tag(new MenuOptionAppearance("", Destructive: true))
            .Hidden(!_admins.HasPermission(admin, AdminPermissions.Kick))
            .OnSelected(context => _actions.Kick(actor, target, localizer["cs2admin.menu.reason.kick"])));

        builder.AddOption(option => option
            .Id("cancel")
            .Text(localizer["cs2admin.menu.action.kick.cancel"])
            .OnSelected(context => context.Service.Back(context.Player)));

        return builder.Build();
    }

    private IMenuDefinition BuildBanDurationMenu(
        IPlayer admin,
        AdminActor actor,
        IPlayer target,
        ILocalizer localizer)
    {
        var builder = _menus!.CreateMenu($"{localizer["cs2admin.menu.action.ban"]}: {target.Name}")
            .Id($"admin.ban.{admin.PlayerID}.{target.PlayerID}")
            .PageSize(_settings.Menu.PageSize)
            .ShowBack()
            .ShowClose()
            .CloseOnSelect(false);

        AddBanDuration(builder, admin, actor, target, localizer, "30s", TimeSpan.FromSeconds(30));
        AddBanDuration(builder, admin, actor, target, localizer, "60s", TimeSpan.FromSeconds(60));
        AddBanDuration(builder, admin, actor, target, localizer, "1h", TimeSpan.FromHours(1));
        AddBanDuration(builder, admin, actor, target, localizer, "1d", TimeSpan.FromDays(1));
        AddBanDuration(builder, admin, actor, target, localizer, "3d", TimeSpan.FromDays(3));
        AddBanDuration(builder, admin, actor, target, localizer, "7d", TimeSpan.FromDays(7));
        AddBanDuration(builder, admin, actor, target, localizer, "30d", TimeSpan.FromDays(30));
        AddBanDuration(builder, admin, actor, target, localizer, "perm", null);

        return builder.Build();
    }

    private void AddBanDuration(
        IMenuBuilder builder,
        IPlayer admin,
        AdminActor actor,
        IPlayer target,
        ILocalizer localizer,
        string id,
        TimeSpan? duration)
    {
        builder.AddOption(option => option
            .Id($"duration-{id}")
            .Text(localizer[$"cs2admin.menu.duration.{id}"])
            .Hidden(!_admins.HasPermission(admin, AdminPermissions.Ban))
            .OnSelected(context => context.Service.OpenSubMenu(
                context.Player,
                BuildBanConfirmMenu(admin, actor, target, localizer, duration))));
    }

    private IMenuDefinition BuildBanConfirmMenu(
        IPlayer admin,
        AdminActor actor,
        IPlayer target,
        ILocalizer localizer,
        TimeSpan? duration)
    {
        var durationText = FormatMenuBanDuration(duration, localizer);
        var builder = _menus!.CreateMenu(localizer["cs2admin.action.ban.confirm", target.Name])
            .Id($"admin.ban.confirm.{admin.PlayerID}.{target.PlayerID}.{duration?.TotalMinutes ?? 0}")
            .Layout(MenuLayout.Confirmation)
            .Comment(localizer["cs2admin.menu.ban.warning", target.Name, durationText])
            .PageSize(_settings.Menu.PageSize)
            .ShowBack()
            .ShowClose()
            .CloseOnSelect();

        builder.AddOption(option => option
            .Id("confirm")
            .Text(localizer["cs2admin.menu.action.ban.confirm"])
            .Tag(new MenuOptionAppearance("", Destructive: true))
            .Hidden(!_admins.HasPermission(admin, AdminPermissions.Ban))
            .OnSelected(context => { _ = _actions.BanAsync(actor, target, duration, localizer["cs2admin.menu.reason.ban"]); }));

        builder.AddOption(option => option
            .Id("cancel")
            .Text(localizer["cs2admin.menu.action.ban.cancel"])
            .OnSelected(context => context.Service.Back(context.Player)));

        return builder.Build();
    }

    private IMenuDefinition BuildMapsMenu(IPlayer admin, ILocalizer localizer)
    {
        var builder = _menus!.CreateMenu(localizer["cs2admin.menu.maps"])
            .Id($"admin.maps.{admin.PlayerID}")
            .Layout(MenuLayout.MapPicker)
            .Comment(localizer["cs2admin.menu.maps.help"])
            .PageSize(_settings.Menu.PageSize)
            .ShowBack()
            .ShowClose()
            .CloseOnSelect(false);

        if (_mapManager is null)
        {
            builder.AddOption(option => option
                .Id("unavailable")
                .Text(localizer["cs2admin.menu.mapmanager.unavailable"])
                .Disabled());
            return builder.Build();
        }

        var maps = _mapManager.GetMaps();
        if (maps.Count == 0)
        {
            builder.AddOption(option => option
                .Id("empty")
                .Text(localizer["cs2admin.menu.no_maps"])
                .Disabled());
            return builder.Build();
        }

        foreach (var map in maps)
        {
            var unknownTier = localizer["cs2admin.menu.map.tier_unknown"];
            var tiers = localizer["cs2admin.menu.map.tiers",
                map.CkzNubTier?.ToString() ?? unknownTier, map.CkzProTier?.ToString() ?? unknownTier,
                map.VnlNubTier?.ToString() ?? unknownTier, map.VnlProTier?.ToString() ?? unknownTier];
            builder.AddOption(option => option
                .Id($"map-{map.Id}")
                .Text(map.Name)
                .Comment($"{tiers} · {(map.Kind == MapKind.Workshop ? $"Workshop ID: {map.Value}" : map.Value)}")
                .Tag(new MapMenuOptionAppearance(map.CkzNubTier, map.CkzProTier,
                    map.VnlNubTier, map.VnlProTier, map.Id))
                .OnSelected(context => context.Service.OpenSubMenu(
                    context.Player,
                    BuildMapConfirmMenu(admin, map, localizer))));
        }

        return builder.Build();
    }

    private IMenuDefinition BuildMapConfirmMenu(IPlayer admin, MapInfo map, ILocalizer localizer)
    {
        var builder = _menus!.CreateMenu(localizer["cs2admin.action.map.confirm", map.Name])
            .Id($"admin.map.confirm.{admin.PlayerID}.{map.Id.Replace(':', '-')}")
            .Layout(MenuLayout.Confirmation)
            .Comment(localizer["cs2admin.menu.map.warning", map.Name, map.Value])
            .PageSize(_settings.Menu.PageSize)
            .ShowBack()
            .ShowClose()
            .CloseOnSelect();

        builder.AddOption(option => option
            .Id("confirm")
            .Text(localizer["cs2admin.menu.action.map.confirm"])
            .OnSelected(context => ChangeMapWithCountdown(admin, map, localizer)));

        builder.AddOption(option => option
            .Id("cancel")
            .Text(localizer["cs2admin.menu.action.map.cancel"])
            .OnSelected(context => context.Service.Back(context.Player)));

        return builder.Build();
    }

    private void ChangeMapWithCountdown(IPlayer admin, MapInfo map, ILocalizer localizer)
    {
        if (!admin.IsValid || !_admins.HasPermission(admin, AdminPermissions.ChangeMap))
        {
            ReplyMapChange(admin, localizer, "cs2admin.no_permission");
            return;
        }

        BroadcastMapCountdown(admin, map, 3, localizer);
    }

    private void BroadcastMapCountdown(IPlayer admin, MapInfo map, int secondsRemaining, ILocalizer localizer)
    {
        if (_mapManager is null) { ReplyMapChange(admin, localizer, "cs2admin.menu.mapmanager.unavailable"); return; }
        var result = _mapManager.ScheduleChange(map.Id, secondsRemaining, "admin:" + admin.SteamID);
        if (result.Status == MapChangeRequestStatus.Paused) ReplyMapChange(admin, localizer, "cs2admin.mapcontrol.paused");
        else if (result.Status == MapChangeRequestStatus.Busy) ReplyMapChange(admin, localizer, "cs2admin.action.map.busy");
        else if (result.Status == MapChangeRequestStatus.MapNotFound) ReplyMapChange(admin, localizer, "cs2admin.action.map.not_found");
    }

    private void OnMapChangeProgressed(object? sender, MapChangeProgressEventArgs args)
    {
        if (args.Progress == MapChangeProgress.CountdownStarted && _mapManager?.GetChangeState().Source != "rtv")
        {
            foreach (var player in Core.PlayerManager.GetAllValidPlayers())
            {
                var translation = Core.Translation.GetPlayerLocalizer(player);
                player.SendChat($"{translation["cs2admin.prefix"]} {translation["cs2admin.action.map.countdown", args.Map.Name, args.DelaySeconds]}");
            }
        }
        if (args.Progress == MapChangeProgress.WorkshopCommandIssued)
        {
            BroadcastMapMessage("cs2admin.wmap.issued", args.Map.Value);
            return;
        }
        var messageKey = args.Progress switch
        {
            MapChangeProgress.DownloadStarted => "cs2admin.action.map.download_started",
            MapChangeProgress.ChangeIssued => "cs2admin.action.map.change_started",
            MapChangeProgress.Failed => "cs2admin.action.map.failed",
            MapChangeProgress.Cancelled => "cs2admin.mapcontrol.cancelled",
            _ => null
        };

        if (messageKey is not null)
        {
            BroadcastMapMessage(messageKey, args.Progress == MapChangeProgress.Failed
                ? args.Error ?? args.Map.Name
                : args.Map.Name);
        }
    }

    private void BroadcastMapMessage(string key, string mapName)
    {
        foreach (var player in Core.PlayerManager.GetAllValidPlayers())
        {
            var localizer = Core.Translation.GetPlayerLocalizer(player);
            player.SendChat($"{localizer["cs2admin.prefix"]} {localizer[key, mapName]}");
        }
    }

    private void ReplyMapChange(IPlayer admin, ILocalizer localizer, string key, params object[] args)
    {
        if (!admin.IsValid)
        {
            return;
        }

        var message = args.Length == 0 ? localizer[key] : localizer[key, args];
        admin.SendChat($"{localizer["cs2admin.prefix"]} {message}");
    }

    private IMenuDefinition BuildServerMenu(IPlayer admin, AdminActor actor, ILocalizer localizer)
    {
        var builder = _menus!.CreateMenu(localizer["cs2admin.menu.server"])
            .Id($"admin.server.{admin.PlayerID}")
            .PageSize(_settings.Menu.PageSize)
            .ShowBack()
            .ShowClose()
            .CloseOnSelect(false);

        builder.AddOption(option => option.Id("status").Text(localizer["cs2admin.server.status"])
            .Comment($"{Core.Engine.GlobalVars.MapName} · {Core.PlayerManager.GetAllValidPlayers().Count()} players").Disabled());
        builder.AddOption(option => option.Id("myinfo").Text(localizer["cs2admin.menu.myinfo"])
            .OnSelected(context => context.Service.OpenSubMenu(context.Player, BuildMyInfoMenu(context.Player, localizer))));
        builder.AddOption(option => option
            .Id("reload")
            .Text(localizer["cs2admin.menu.reload"])
            .Hidden(!_admins.HasPermission(admin, AdminPermissions.Reload))
            .OnSelected(context =>
            {
                if (!_admins.HasPermission(context.Player, AdminPermissions.Reload)) return;
                var success = _admins.Reload();
                context.Player.SendChat($"{localizer["cs2admin.prefix"]} {localizer[success ? "cs2admin.reload.success" : "cs2admin.reload.failed"]}");
            }));

        builder.AddOption(option => option
            .Id("audit")
            .Text(localizer["cs2admin.menu.audit"])
            .Comment(_audit.GetLogDirectory())
            .Hidden(!_admins.HasPermission(admin, AdminPermissions.Audit))
            .Disabled());

        return builder.Build();
    }

    private IMenuDefinition BuildMyInfoMenu(IPlayer admin, ILocalizer localizer)
    {
        var builder = _menus!.CreateMenu(localizer["cs2admin.menu.myinfo"])
            .Id($"admin.myinfo.{admin.PlayerID}")
            .PageSize(_settings.Menu.PageSize)
            .ShowBack()
            .ShowClose()
            .CloseOnSelect(false);

        var info = _admins.GetAdmin(admin.SteamID);

        builder.AddOption(option => option
            .Id("steamid")
            .Text($"{localizer["cs2admin.menu.info.steamid"]}: {admin.SteamID}")
            .Disabled());

        builder.AddOption(option => option
            .Id("immunity")
            .Text($"{localizer["cs2admin.menu.info.immunity"]}: {info?.Immunity ?? 0}")
            .Disabled());

        builder.AddOption(option => option
            .Id("groups")
            .Text($"{localizer["cs2admin.menu.info.groups"]}: {(info == null ? "-" : string.Join(", ", info.Groups))}")
            .Disabled());

        builder.AddOption(option => option
            .Id("permissions")
            .Text($"{localizer["cs2admin.menu.info.permissions"]}: {_admins.GetPermissions(admin.SteamID).Count}")
            .Comment(string.Join(", ", _admins.GetPermissions(admin.SteamID).OrderBy(value => value)))
            .Disabled());

        return builder.Build();
    }

    private bool HasAnyPermission(IPlayer player, params string[] nodes)
    {
        return nodes.Any(node => _admins.HasPermission(player.SteamID, node));
    }

    private string FormatMenuBanDuration(TimeSpan? duration, ILocalizer localizer)
    {
        if (duration is null)
        {
            return localizer["cs2admin.menu.duration.perm"];
        }

        var durationKey = duration.Value.TotalSeconds switch
        {
            30 => "30s",
            60 => "60s",
            3600 => "1h",
            86400 => "1d",
            259200 => "3d",
            604800 => "7d",
            2592000 => "30d",
            _ => null
        };

        return durationKey is null
            ? DurationParser.Format(duration)
            : localizer[$"cs2admin.menu.duration.{durationKey}"];
    }

    private string FormatBanExpiry(BanRecord ban, ILocalizer localizer)
    {
        return ban.ExpiresAt is null
            ? localizer["cs2admin.duration.permanent"]
            : DurationParser.Format(ban.ExpiresAt - DateTimeOffset.UtcNow);
    }
}

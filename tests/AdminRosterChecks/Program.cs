using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.Services;
using Sws2Cs2Admin.Configuration;
using Sws2Cs2Admin.Contracts;
using Sws2Cs2Admin.Services;

var checks = 0;
void Check(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException(label);
    checks++;
}

const ulong owner = 76561197960265761; // STEAM_1:1:16
const ulong moderator = owner + 1;
const ulong operatorId = owner + 2;
var dir = Directory.CreateTempSubdirectory("roster-tests-");
try
{
    var ini = Path.Combine(dir.FullName, SimpleAdminRoster.FileName);
    var json = Path.Combine(dir.FullName, "admins.jsonc");
    var config = Stub.For<IPluginConfigurationService>((method, args) =>
        method == "GetConfigPath" ? Path.Combine(dir.FullName, (string)args![0]!) : throw new NotSupportedException(method));
    var core = Stub.For<ISwiftlyCore>((method, _) => method switch
    {
        "get_Logger" => NullLogger.Instance,
        "get_Configuration" => config,
        _ => throw new NotSupportedException(method)
    });
    var admins = new AdminService(core, new AdminSettings { UseSwiftlyPermissions = false });
    var reloads = 0;
    admins.Reloaded += (_, _) => reloads++;
    var template = Path.Combine(AppContext.BaseDirectory, "admins_simple.template.ini");
    Check(SimpleAdminRoster.Parse(File.ReadLines(template), []).Count == 0, "The public template never grants access");
    File.Copy(template, ini);
    File.Copy(Path.Combine(AppContext.BaseDirectory, "admins.template.jsonc"), json);
    Check(admins.Reload() && !admins.IsAdmin(owner), "First launch uses empty templates");

    File.WriteAllText(ini, """
        // ignored
        "STEAM_1:1:16"      "99:z" // owner

        "STEAM_0:0:17"      "98:bcdefgh" // 中文备注 "z"
        "76561197960265763" "g"// @Owner 99:z
        """.Replace("      ", "\t"), System.Text.Encoding.UTF8);
    Check(admins.Reload(), "Steam2 and SteamID64, tabs, comments, UTF-8 BOM");
    Check(admins.IsAdmin(owner) && admins.GetImmunity(owner) == 99 && admins.HasPermission(owner, AdminPermissions.ImmunityBypass), "99:z");
    Check(admins.GetImmunity(moderator) == 98, "Explicit immunity");
    foreach (var node in new[] { AdminPermissions.Menu, AdminPermissions.Who, AdminPermissions.Spectate, AdminPermissions.Kick,
        AdminPermissions.Ban, AdminPermissions.BansView, AdminPermissions.Unban, AdminPermissions.Slay, AdminPermissions.Slap,
        AdminPermissions.Freeze, AdminPermissions.Respawn, AdminPermissions.ChangeMap, AdminPermissions.MapControl })
        Check(admins.HasPermission(moderator, node), $"bcdefgh includes {node}");
    Check(!admins.HasPermission(moderator, AdminPermissions.Reload) && !admins.HasPermission(moderator, AdminPermissions.ImmunityBypass),
        "Comments cannot grant extra rights");
    Check(admins.GetPermissions(operatorId).SequenceEqual([AdminPermissions.ChangeMap])
        && admins.GetAdmin(operatorId)?.Name == operatorId.ToString(), "g grants only map change, comments do not rename");
    Check(admins.GetImmunity(operatorId) == 0, "No immunity prefix");
    var target = Stub.For<IPlayer>((method, _) => method == "get_SteamID" ? owner : throw new NotSupportedException(method));
    Check(!admins.CanTarget(new AdminActor(moderator, "mod", false, null), target), "98 cannot target 99");
    admins.ApplySettings(new AdminSettings { UseSwiftlyPermissions = false, DefaultImmunity = 12 });
    Check(admins.GetImmunity(operatorId) == 12 && admins.GetAdmin(operatorId)?.Immunity == 12, "Default changes apply without roster reload");

    Check(SimpleAdminRoster.Parse(["\"76561202255233023\" \"g\""], []).ContainsKey(76561202255233023UL),
        "SteamID64 accepts the full nonzero 32-bit account range");
    var before = reloads;
    foreach (var bad in new[] { "nickname", "!127.0.0.1", "STEAM_1:2:16", "STEAM_1:0:0", "STEAM_0:1:2147483664", "76561197960265727", "76561202255233024" })
        ExpectInvalid($"\"{bad}\" \"99:z\"");
    foreach (var bad in new[] { "-1:z", "9x:b", "10:", "2147483648:g", "g?", "@missing", "z:99", " " })
        ExpectInvalid($"\"{owner}\" \"{bad}\"");
    ExpectInvalid($"\"{owner}\" \"g\" \"extra\"");
    ExpectInvalid($"\"{owner}\" \"g\"\n\"STEAM_0:1:16\" \"z\"");
    void ExpectInvalid(string line)
    {
        File.WriteAllText(ini, $"\"{operatorId}\" \"z\"\n" + line);
        Check(!admins.Reload() && reloads == before && admins.GetImmunity(owner) == 99
            && !admins.HasPermission(operatorId, AdminPermissions.Kick), $"Reject without partial updates: {line}");
    }
    try
    {
        SimpleAdminRoster.Parse(["// note", "", "invalid"], []);
        throw new InvalidOperationException("Expected an error");
    }
    catch (FormatException ex)
    {
        Check(ex.Message.Contains("admins_simple.ini:3:"), "Errors include filename and line number");
    }

    File.WriteAllText(json, """
        {
          "Groups": { "Map Team": { "Immunity": 45, "Permissions": ["sws2.admin.map"] } },
          "Admins": {
            "STEAM_0:1:16": { "Permissions": ["sws2.admin.*"], "Immunity": 100 },
            "STEAM_1:0:17": { "Groups": ["Map Team"] }
          }
        }
        """);
    File.WriteAllText(ini, $"\"{owner}\" \"b\"\n\"{operatorId}\" \"30:@map team\"");
    Check(admins.Reload() && !admins.HasPermission(owner, AdminPermissions.Kick) && admins.GetImmunity(owner) == 12,
        "Simple roster overrides the same legacy account across formats");
    Check(admins.HasPermission(moderator, AdminPermissions.ChangeMap) && admins.GetImmunity(moderator) == 45, "Other legacy entries survive");
    Check(admins.HasPermission(operatorId, AdminPermissions.ChangeMap) && admins.GetImmunity(operatorId) == 45, "Group names support spaces and case folding");
    File.WriteAllText(ini, "// removed");
    Check(admins.Reload() && !admins.IsAdmin(operatorId) && admins.GetImmunity(owner) == 100, "Deletion revokes simple grant and reveals legacy entries");
    File.Delete(ini);
    Check(admins.Reload() && admins.IsAdmin(moderator), "Legacy roster alone");
    File.Delete(json);
    File.WriteAllText(ini, $"\"{owner}\" \"ijo\"");
    Check(admins.Reload() && admins.HasPermission(owner, AdminPermissions.Reload) && admins.HasPermission(owner, AdminPermissions.Silence)
        && admins.HasPermission(owner, AdminPermissions.Audit) && !admins.IsAdmin(moderator), "Simple file alone");
    Console.WriteLine($"Passed {checks} admin roster checks.");
}
finally
{
    dir.Delete(recursive: true);
}

public class Stub : DispatchProxy
{
    private Func<string, object?[]?, object?> _get = null!;
    protected override object? Invoke(MethodInfo? method, object?[]? args) => _get(method!.Name, args);

    public static T For<T>(Func<string, object?[]?, object?> get) where T : class
    {
        var proxy = Create<T, Stub>();
        ((Stub)(object)proxy)._get = get;
        return proxy;
    }
}

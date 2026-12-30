namespace Boxkeeper.Panel.Servers;

/// <summary>Sorts events into a few kinds, for filtering the log and choosing what Discord hears about. A * stands for any end.</summary>
public static class EventGroups
{
	public static readonly IReadOnlyDictionary<string, string[]> All = new Dictionary<string, string[]>
	{
		["bans"] = ["ban", "ban.edit", "unban", "ban.expired", "ban.refused", "shared.bans", "evader.found", "evader.refused", "evader.changed", "game.ban", "game.unban"],
		["punishments"] =
			["kick", "warn", "gag", "ungag", "gag.expired", "mute", "unmute", "mute.expired", "jail", "unjail", "jail.expired", "note", "record.remove", "whitelist.refused", "game.kick", "shared.gags", "shared.mutes"],
		["reports"] = ["report.open", "report.claim", "report.close"],
		["appeals"] = ["appeal.new", "appeal.answer"],
		["staff"] = ["staff.chat", "announce"],
		["players"] = ["player.join", "player.leave", "player.account", "join.refused", "rank.earned"],
		["server"] =
		[
			"addon.start", "addon.damaged", "addon.module", "panel.start", "panel.stop", "panel.restart", "panel.crash", "panel.unprotected", "panel.outdated", "panel.gap", "panel.unreachable", "panel.up",
			"panel.down", "panel.new-version", "panel.update", "panel.addon", "panel.backup", "panel.restore", "panel.problem", "lag",
		],
		["changes"] =
		[
			"rank.set", "rank.expired", "rank.save", "rank.delete", "shared.staff", "whitelist.add", "whitelist.remove", "settings.set", "blocks.add", "blocks.remove", "jail.place", "modules.load", "bans.import", "panel.settings",
			"panel.workshop", "panel.modules", "panel.cancel", "panel.console", "panel.schedule", "panel.webhooks", "panel.playtime", "game.changesetting", "game.changemap",
		],
		["actions"] =
			["goto", "bring", "return", "freeze", "unfreeze", "slay", "god", "ungod", "spectate", "vanish", "noclip", "strip", "hp", "props.clean", "props.freeze", "props.freezeall", "props.cleanall", "props.leftovers"],
		["modules"] = ["module.*"],
	};

	/// <summary>
	/// What players say and do. There is so much of it, and it is so private, that it only shows up when someone asks for it. It is deleted after a
	/// while and never goes to Discord.
	/// </summary>
	public static readonly IReadOnlyDictionary<string, string[]> Logs = new Dictionary<string, string[]>
	{
		["logs"] = ["log.*"], ["chat"] = ["log.chat", "log.pm"], ["kills"] = ["log.kill"], ["building"] = ["log.spawn", "log.tool"],
	};

	/// <summary>What a server took over from another one. Discord heard about it there.</summary>
	public const string Shared = "shared.";

	/// <summary>What the addon leaves in place of a log that it deleted.</summary>
	public const string DeletedLog = "log.deleted";

	public static string? Of(string type) => All.FirstOrDefault(g => g.Value.Any(t => t.EndsWith('*') ? type.StartsWith(t[..^1], StringComparison.Ordinal) : t == type)).Key;
}

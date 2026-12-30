// What a menu page looks like, as plain data. The server fills these in and each player's game draws them, so a new page
// needs no code on players' machines and never shows more than the server chose to send.

public sealed class BoxkeeperMenuData
{
	public string Page { get; set; }
	public List<BoxkeeperTab> Tabs { get; set; } = new();

	/// <summary>Reasons that can be picked in forms, each with the length that goes with it.</summary>
	public List<BoxkeeperChoice> Reasons { get; set; } = new();

	public BoxkeeperTable Table { get; set; }

	/// <summary>What the menu itself says, by the English text.</summary>
	public Dictionary<string, string> Words { get; set; } = new();
}

public sealed class BoxkeeperChoice
{
	public string Text { get; set; }
	public string Length { get; set; }
}

public sealed class BoxkeeperTab
{
	public string Id { get; set; }
	public string Title { get; set; }
	public string Icon { get; set; }
}

public sealed class BoxkeeperTable
{
	public string Title { get; set; }
	public string Note { get; set; }

	/// <summary>The page the back button goes to, or null for no back button.</summary>
	public string Back { get; set; }

	public List<BoxkeeperButton> Buttons { get; set; } = new();
	public List<BoxkeeperRow> Rows { get; set; } = new();
}

public sealed class BoxkeeperRow
{
	public string Title { get; set; }
	public string Detail { get; set; }

	/// <summary>Shows this player's picture.</summary>
	public string Avatar { get; set; }

	/// <summary>The page that opens when the row is clicked.</summary>
	public string Open { get; set; }

	public List<BoxkeeperButton> Buttons { get; set; } = new();
}

/// <summary>A button. It opens a page, or sends a request after asking for whatever is missing.</summary>
public sealed class BoxkeeperButton
{
	public string Text { get; set; }
	public string Icon { get; set; }
	public string Open { get; set; }
	public BoxkeeperRequest Request { get; set; }

	/// <summary>What to ask for first: any of steamid, length, reason, text, value and rank.</summary>
	public List<string> Asks { get; set; } = new();

	/// <summary>Something to know while filling in what it asks for.</summary>
	public string Hint { get; set; }

	/// <summary>The choices for "rank", or for "value" when that is all it asks.</summary>
	public List<string> Choices { get; set; } = new();

	/// <summary>Ask "are you sure?" even when nothing else is needed.</summary>
	public bool Confirm { get; set; }
}

/// <summary>What a menu button sends to the server.</summary>
public sealed class BoxkeeperRequest
{
	public string Type { get; set; }
	public string SteamId { get; set; }
	public string Name { get; set; }
	public long Number { get; set; }
	public string Length { get; set; }
	public string Reason { get; set; }
	public string Rank { get; set; }
	public string Text { get; set; }
}

# Languages

Boxkeeper speaks English, German, Spanish, French and Russian, in the game and in the browser.

**The translations haven't been checked yet by someone who speaks the language.** So some words may sound odd or be wrong. You can
[help with that](#correcting-a-translation).

## Choosing one

| Where | How |
|---|---|
| Your browser | At the bottom of the menu. At first it is the language of your browser. Everyone chooses for themselves |
| A server | The setting `language`, such as `!set language de`. It counts for what everyone sees in the game, the log, the messages when someone is kicked or banned, and Discord |
| The panel's own log | Under **Panel settings**, **Language of this log** |

## What stays English

- Commands and settings, such as `!ban` and `whitelist`. So a guide or a tip from someone else works in every language.
- What is in the log already. New entries come in the language that the server has at that moment.
- These guides, the console, and the names of ranks, which you can change.
- The names and explanations of Sandbox's own settings, on the page **Game settings**. Boxkeeper shows them as Sandbox wrote them.
- [Modules](modules.md) that others made. They come in the language that their maker wrote them in.

## Correcting a translation

For a few words, open an issue and choose "Translation update". For more, change the file:

Each language is one file in [`languages`](../languages), such as `languages/de.json`. You need no programming for this. The left side is the English
text, and the right side is the translation:

```json
"{0} banned {1}.": "{0} hat {1} gebannt.",
"{0} days": ["{0} Tag", "{0} Tage"]
```

- **Never change the left side.** Boxkeeper finds the text by it.
- `{0}` and `{1}` stand for names, numbers and other parts. All of them have to be there, in any order that fits.
- **With a list, the number decides.** The first form is for 1, and the second for all other numbers. In French, the first one is also for 0. Russian
  has three: for 1, 21, 31, then for 2 to 4, 22 to 24, and for all others.
- Words like `tell`, `kick` and `off` are values that people type, so leave them in English.
- What players read when they are kicked or banned has to be short, because Steam cuts it off after about 125 bytes. A Russian letter takes two.

Then run this. It puts the change into the addon, and says what is wrong or missing:

```
node tools/languages.mjs write
node tools/languages.mjs check
```

When someone who speaks the language has read a whole file, set `checked` at its top to `true`. The panel then stops saying that nobody
has checked it.

## Adding a language

1. Copy a file in `languages` and name it after the language's [two letters](https://en.wikipedia.org/wiki/List_of_ISO_639_language_codes), such as
   `pl.json`. Set its `name`, `"checked": false`, and `"texts": {}`.
2. Run `node tools/languages.mjs write`. It fills in every English text with an empty translation. People see English wherever it stays empty.
3. Add its name to `languages` in `panel/web/src/texts.ts`.
4. If it has other rules for numbers than English, add them in three places that must agree: `texts.ts`, `Form` in
   `panel/src/Boxkeeper.Panel/Texts.cs`, and `Form` in `addon/core/core/say.server.csx`. If it has more than two forms, also say how many in `forms` in
   `tools/languages.mjs`.
5. Translate it, and run the two commands above.

## For code

Write whole English sentences, and put `{0}` or a filled-in string where something changes. Other languages need the parts in another order, so
never put a sentence together from pieces. `node tools/languages.mjs list` shows every text that it finds.

| Where | How |
|---|---|
| The addon | `BoxkeeperSay.It( "{0} joined.", name )`, or `BoxkeeperSay.Count( n, "1 ban", "{0} bans" )` with a number |
| The panel | `Text` instead of `string`, such as `$"{name} joined."`, or `Text.Count( n, "1 ban", $"{n} bans" )` |
| Small words that reach `BoxkeeperSay.It` through a variable | List them in a comment, such as `// texts: gagged, muted`. The tool can't see them otherwise |
| The pages | `t('{0} joined.', name)`, or `count(n, '1 ban', '{0} bans')` |

# Contributing

Problems and ideas are welcome as issues. For a security problem, see [SECURITY.md](SECURITY.md) instead.

## Trying a change

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and [Node.js](https://nodejs.org) 22.12 or later.

```
cd panel/web
npm install
npm run build
cd ..
dotnet run --project src/Boxkeeper.Panel
```

Open the address that it prints, and add a server to try it with. Without the game, run `dotnet build` in `panel`, choose "A server that is
already on this computer", and enter the full path of `panel/tests/FakeServer/bin/Debug/net10.0`. It is a pretend server with a few players.

## Tests

`dotnet test` in `panel` runs the panel's tests. `tools/test-linux.sh` runs them in Linux with Docker, along with the ones that need an SFTP
and FTP server. With `--database postgres`, `mysql` or `mariadb` in front of everything else, the panels in the tests keep their data in the oldest
version of that which Boxkeeper supports. GitHub does all four for every pull request.

The addon has a self test that runs inside a real server. Use a server just for testing, as it is never part of the finished addon:

1. Let the panel put the addon on the server, and stop the server.
2. Copy `addon/tests/selftest.server.csx` and `addon/tests/games/sandbox.server.csx` into `addons/sandbox/Assets/boxkeeper/` in the server's
   folder. Call the second one `gametest.server.csx` there.
3. Copy everything from `protocol/samples/` into `data/facepunch/sandbox/boxkeeper-samples/`.
4. Copy everything from `addon/modules/` into `data/facepunch/sandbox/boxkeeper/modules/`.
5. Start the server. The console says how many checks passed.

## Texts and translations

Everything that people read is in English in the code, and translated in `languages/`. After you add or change a text, run
`node tools/languages.mjs write`, fill in the empty translations as well as you can, and run it again. `node tools/languages.mjs check` says what is
missing, and GitHub runs it too. [Languages](docs/languages.md) explains the rest, also how to correct or add one without programming.

## What's here

- `addon/core/`: the in-game addon, for any gamemode (`.csx` scripts)
- `addon/games/`: extras for one gamemode. So far there is one, for Sandbox
- `addon/modules/`: the [modules](docs/modules.md) that come with Boxkeeper. They only use what that guide describes
- `addon/plugin/`: the optional compiled plugin. It isn't part of the Workshop addon
- `addon/tests/`: the addon's self test
- `languages/`: the translations. `addon/core/languages/` is made from them, so don't change anything there
- `panel/`: the web panel. C# in `panel/src`, React in `panel/web`, tests in `panel/tests`
- `protocol/`: the file format the two use to talk to each other, with examples that both are tested with
- `packaging/`: the Docker image, and what comes with the downloads
- `tools/`: `release.sh` makes the downloads, `smoke.sh <program>` checks one, `try-update.sh <program> <its download>` updates it to a
  pretend newer version and to a broken one, `try-database.sh <program> <address>` moves its data into an empty database and back, `try-install.sh <program>` installs a real server with it (about 10 GB), `test-linux.sh` runs the tests, and `languages.mjs` looks after the translations
- `docs/`: guides for server owners

## Good to know

- **The panel comes first.** Design features for people who run their servers with it. What belongs to several servers, or needs a page of its
  own, lives in the panel, and the addon applies it. The addon alone must keep working, but it doesn't have to do everything the panel can.
- On its own server, the addon decides. The panel only asks, and the addon checks the rank again. A server goes on with its ranks and bans while
  the panel is off.
- Workshop addons can only contain scripts, which can't use the network, start programs or add console commands. So the two talk through
  files in the server's data folder.
- Nothing in `addon/core/` may name a class of one gamemode.
- What [the API guide](docs/api.md) describes stays the same, because other people's programs rely on it. Add to it, but don't change or remove anything.
- **The panel's tables only ever grow.** Add tables, optional columns and indexes, but don't change or remove any. When a new version of the panel
  doesn't start, the one before it goes on with the same [database](docs/database.md). They are in `Storage/Tables.cs` for database servers and in
  `Storage/Dialect.cs` for the file. Write queries so that all four databases understand them, and put what can't be the same into `Dialect.cs`.
- Don't copy code from other admin addons unless their licence allows it under MIT.
- A new version: change `VERSION` and the same number in `addon/core/host.server.csx`, then push a tag such as `v0.9.1`. GitHub makes a draft
  release with the downloads. Panels only see it once you publish it, and never see a prerelease.
- "Real server on Windows" on GitHub's Actions page installs a server on Windows with the real SteamCMD. It only runs when you start it. Do that
  before a release that changes how servers are installed or started.
- Panels that are already out there rely on a few things for updates, so keep them: tags such as `v0.9.1`, the file `SHA256SUMS`, the names of
  the downloads, the folder `boxkeeper` in them, `BOXKEEPER_Launcher`, exit code 75, and stopping when the input closes. An older version of
  the program may start a newer one.
- Turn on "Enable release immutability" in the repository's settings on GitHub. Then nobody can swap the files of a release later.

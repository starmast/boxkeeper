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

The addon has a self test that runs inside a real server for Linux. In WSL or on a Linux computer, these two get the server from Steam (about 7 GB) and run
the test on it. It also measures what the addon does all the time, with 128 pretend players and 5,000 props:

```
bash tools/steam-server.sh install ~/sbox-test
bash tools/test-addon.sh ~/sbox-test
```

The plugin for the live connection is tested along with it. With `BOXKEEPER_TEST_PLUGIN=no` in front of the second one, the addon has to do without.

GitHub does the same when the addon changes, and when there is a new version of the game: "Addon on a real server" on the Actions page.

## Texts and translations

Everything that people read is in English in the code, and translated in `languages/`. After you add or change a text, run
`node tools/languages.mjs write`, fill in the empty translations as well as you can, and run it again. `node tools/languages.mjs check` says what is
missing, and GitHub runs it too. [Languages](docs/languages.md) explains the rest, also how to correct or add one without programming.

## What's here

- `addon/core/`: the in-game addon, for any gamemode (`.csx` scripts)
- `addon/games/`: extras for one gamemode. So far there is one, for Sandbox
- `addon/modules/`: the [modules](docs/modules.md) that come with Boxkeeper. They only use what that guide describes
- `addon/plugin/`: the optional compiled parts, which aren't in the Workshop addon: `mount/` is the plugin for the
  [live connection](docs/install.md#the-live-connection), and `BoxkeeperHardware.cs` recognises hardware
- `addon/tests/`: the addon's self test
- `languages/`: the translations. `addon/core/languages/` is made from them, so don't change anything there
- `panel/`: the web panel. C# in `panel/src`, React in `panel/web`, tests in `panel/tests`
- `protocol/`: the file format the two use to talk to each other, with examples that both are tested with. `protocol/baselines/` has the lists that the
  addon of each version saved
- `packaging/`: the Docker image, and what comes with the downloads
- `tools/`: `release.sh` makes the downloads, `smoke.sh <program>` checks one, `try-update.sh <program> <its download>` updates it to a
  pretend newer version and to a broken one, `try-database.sh <program> <address>` moves its data into an empty database and back,
  `try-install.sh <program>` installs a real server with it (about 10 GB), `try-service.sh <folder>` tries the installer for Linux,
  `try-last-release.sh <download>` updates the last public release to a new download, `test-linux.sh` runs the panel's tests, `steam-server.sh` and
  `test-addon.sh` are for the addon's, `version.sh` and `release-notes.sh` are for [a new version](#a-new-version), and `languages.mjs` looks after
  the translations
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
- Panels that are already out there rely on a few things for updates, so keep them: tags such as `v0.9.1`, the file `SHA256SUMS`, the names of
  the downloads, the folder `boxkeeper` in them, `BOXKEEPER_Launcher`, `BOXKEEPER_LauncherVersion`, exit code 75, and stopping when the input closes.
  The program that someone installed can be years older than the version that it starts.
- **Starting with Windows** runs the installed program with the options `--Minimized true` and the ones in `Updates/StartWithWindows.cs`, so those have
  to keep their meaning too.
- After you add something to the tables, raise `Edition` in `Storage/Tables.cs`. If older panels ever can't use the data any more, raise `OldestEdition`
  too. They then say so and don't start, instead of damaging it. Nobody can go back to one of them after that, so only do it when there is no other way.
- **Data from every version keeps working.** The tests open what each version left behind: the panel's data in `panel/tests/Boxkeeper.Panel.Tests/Baselines/`
  and the addon's lists in `protocol/baselines/`. Never change those files to make a test pass. They stand for what people have on their servers.
- **Debug logs get posted in public.** Whatever goes into them runs through `Api/Hiding.cs` in the panel, or `Hide` in `addon/core/core/debug.server.csx`. When
  something in the addon goes wrong, tell `BoxkeeperDebug.Error` or `Warn`, not the game's log alone, because scripts can't read that log afterwards. A
  script doesn't get to know where a mistake happened either, so give `Attempt` a name for what it does.
- Turn on "Enable release immutability" in the repository's settings on GitHub. Then nobody can swap the files of a release later.

## A new version

1. Merge the open pull requests of Dependabot, which come once a month. **.NET itself is inside the downloads and the image**, so its security fixes only
   reach people with a new version of Boxkeeper. GitHub always builds with the newest .NET 10.
2. Run `bash tools/version.sh 0.9.1`. It changes `VERSION` and the number in the addon, and begins a part in [`CHANGELOG.md`](CHANGELOG.md). Write down there what is
   new for people who run a server, because that becomes the text of the release.
3. If the tables or the addon's lists changed since the last version, keep what this one leaves behind for the tests of later ones. On Linux or in WSL:

   ```
   BOXKEEPER_NEW_BASELINE=$PWD/panel/tests/Boxkeeper.Panel.Tests/Baselines/0.9.1.sql dotnet test panel --filter A_new_baseline
   BOXKEEPER_NEW_BASELINE=protocol/baselines/0.9.1 bash tools/test-addon.sh ~/sbox-test
   ```

   Do this last, because these files have to be what people really get.
4. Commit it, wait for the checks, and push the tag `v0.9.1`. GitHub makes a draft release with the downloads and the Docker image.
5. Look at the draft and publish it. Panels only see it from then on, and never see a prerelease.

The checks update the newest public release to the new version, as it will happen for everyone. "Real server on Windows" on the Actions page installs a
server on Windows with the real SteamCMD. It only runs when you start it. Do that before a release that changes how servers are installed or started.

GitHub looks for a new version of the game every six hours, once the project is public. It stops doing that after 60 days without a commit, and
sends an e-mail first.

<div align="center">
  <img src="Art/Banner/Banner.png" alt="Updaemon Banner">
</div>

# Updaemon

[![Tests](https://github.com/AdamTovatt/updaemon/actions/workflows/dotnet.yml/badge.svg)](https://github.com/AdamTovatt/updaemon/actions/workflows/dotnet.yml)

**Updaemon installs apps and services from their releases and keeps them up to date, on Linux and macOS.**

`updaemon install byteshelf --from github:owner/byteshelf` downloads the latest release, reads its `updaemon.json`, asks for any setting it needs, puts its command on PATH and starts its service: a systemd unit on Linux, a launchd job on macOS. `updaemon update` then installs each new release, checks that the service keeps running, and goes back to the previous version if it does not.

<div align="center">
  <img src="Art/UpdaemonIcon/Export/1024w/Updaemon.png" alt="Updaemon Logo" width="128" height="128">
</div>

## Features

- **Updates on a schedule**: `updaemon timer 1h` checks for new releases every hour, of your apps and of updaemon itself.
- **Health check and rollback**: a service that does not keep running after an update goes back to the previous version, and the failed version is skipped. `updaemon rollback` goes back by hand.
- **Settings and secrets**: a release declares the settings it needs; updaemon asks for them and keeps secrets in a file only the user the app runs as can read.
- **Extensions**: `updaemon install byteshelf/images` installs an extension of an app, such as a plugin the app loads. It is updated together with the app, with one restart.
- **Any release source**: GitHub releases out of the box; distribution plugins add other sources.
- **System-wide or per user**: run as root for system services, or as yourself for your own.
- **One native binary**: nothing else to install.

## Publishing with Updaemon

To make your releases installable, see [PublishingWithUpdaemon.md](PublishingWithUpdaemon.md). It describes `updaemon.json`, settings, extensions, and what updaemon does with them.

## Table of Contents

**Getting Started:**
- [Installing Updaemon](#installation)
- [Installing an app](#installing-an-app)
- [Installing an extension](#installing-an-extension)
- [System-wide or per user](#system-wide-or-per-user)
- [Upgrading from 0.x](#upgrading-from-0x)

**User Guide:**
- [CLI Commands](#cli-commands)
- [Configuration](#configuration)

**For Developers:**
- [Creating Distribution Plugins](#creating-distribution-plugins)
- [System Architecture](#system-architecture)
- [Architecture Decisions](#architecture-decisions)

## Getting Started

### Installation

> [!NOTE]
> Updaemon is still in early and active development. Commands and ways of doing things could change.
> Don't hesitate to reach out if there is a specific feature you think is missing.

For system-wide apps:

```bash
curl -fsSL https://raw.githubusercontent.com/AdamTovatt/updaemon/master/install.sh | sudo bash
```

For your own apps only, without root:

```bash
curl -fsSL https://raw.githubusercontent.com/AdamTovatt/updaemon/master/install.sh | bash
```

The script installs the latest release for this machine and links the `updaemon` command to it: `/usr/local/bin/updaemon` system-wide, `~/.local/bin/updaemon` for you. It also turns on the update timer, every hour; `updaemon timer -` turns it off. From then on, `updaemon update` keeps updaemon itself up to date too (see [self-update](#self-update)). Running the script again does no harm: a timer that is set keeps its interval, and one turned off stays off.

The script downloads the release to a folder of its own in `$TMPDIR` (`/tmp` when unset), checks it and runs it there, then has it install itself with [`updaemon self-install`](#self-install). Where files in that folder cannot be run, as on a `/tmp` mounted `noexec`, it says so; set `TMPDIR` to a folder where they can, passing it through `sudo` as `sudo TMPDIR=<folder> bash`.

`updaemon help` lists the commands, `updaemon help <command>` explains one, `updaemon help publishing` prints [Publishing with Updaemon](PublishingWithUpdaemon.md), and `updaemon --version` prints the version.

### Installing an app

```bash
sudo updaemon install byteshelf --from github:owner/byteshelf
```

`--from` names the distribution plugin and what that plugin calls the app; for GitHub, that is `owner/repo`, whose latest release is installed. A repository that releases several apps tells them apart by tag prefix: `github:owner/repo@cli-v` takes the highest version among the releases tagged `cli-v…`, and `update` keeps to that prefix (see [Publishing with Updaemon](PublishingWithUpdaemon.md#several-apps-from-one-repository)). Either form takes `/<pattern>` to pick the asset. A plugin from updaemon's registry, such as `github`, is installed the first time an app needs it. Give settings up front with `--set KEY=VALUE`; `install` asks for any required setting that is still missing.

A release without `updaemon.json` can still be installed: `--command <name>` puts its executable on PATH under that name, and `--service` runs it as a service.

Some plugins need secrets, for example a GitHub token for private repositories or to avoid rate limits. When GitHub refuses a request for want of one, `install`, `update` and `dist-install` say why. At a terminal they ask for the token without showing it, save it as the plugin's secret and try once more. Under the timer, the update fails in one line naming the command that sets it:

```bash
sudo updaemon secret-set github githubToken
```

A used-up rate limit is only reported, with when it resets. The `github` plugin's token also serves `dist-install github:<owner>/<repo>`, so plugins can come from private repositories too.

### Installing an extension

```bash
sudo updaemon install byteshelf/images
```

An extension is a folder of files that an installed app, its host, loads. It is named `<app>/<extension>` and belongs to its host: it is in the host's scope, is updated with it and is removed with it. Its host often knows where it comes from; otherwise `--from` says so, as for an app, and the two can come from different plugins. Before an extension is installed or switched to another version, updaemon asks the host whether it would load it, if the host can tell. How an app takes extensions is in [Publishing with Updaemon](PublishingWithUpdaemon.md#extensions).

### System-wide or per user

Who runs updaemon decides which apps it manages. As root, it manages system-wide apps. As anyone else, it manages that user's own apps, kept apart from the system's and from other users'. Every command works the same either way. Each command that changes something first names the scope and how to get the other one, for example "For user adam only (run with sudo for the whole machine)." `install` also warns when the other scope already has an app of the same name.

| | System, Linux | System, macOS | User, Linux | User, macOS |
| --- | --- | --- | --- | --- |
| Config, secrets, plugins, app data | `/var/lib/updaemon` | `/usr/local/var/updaemon` | `~/.local/share/updaemon` | `~/Library/Application Support/updaemon` |
| App versions | `/opt/<app>` | `/usr/local/opt/<app>` | `apps/<app>` under the above | `apps/<app>` under the above |
| updaemon's own versions | `/opt/updaemon` | `/usr/local/opt/updaemon` | `apps/updaemon` under the above | `apps/updaemon` under the above |
| Commands | `/usr/local/bin` | `/usr/local/bin` | `~/.local/bin` | `~/.local/bin` |
| Services | `/etc/systemd/system` | `/Library/LaunchDaemons` | `~/.config/systemd/user` | `~/Library/LaunchAgents` |
| Service logs | the journal | `/var/log/updaemon` | the journal | `~/Library/Logs/updaemon` |

On Linux, `$XDG_DATA_HOME` and `$XDG_CONFIG_HOME` move the user paths when set.

A system-wide service runs as root unless installed with `--run-as <user>`. A user's services run as that user. On Linux they run only while the user is logged in, unless lingering is on for that user (`sudo loginctl enable-linger <user>`). updaemon does not turn it on for you, but `install` of a service and `status` warn while it is off.

A user's services and update timer need that user's service manager. On Linux, systemd's user manager runs while the user is logged in, and always once lingering is on; updaemon finds it from a `su` or `sudo -u` shell too. On macOS, the user's launchd session exists only while the user is logged in to the Mac's desktop. Without it, `timer`, and `install`, `set`, `unset`, `set-args`, `remove` and `rollback` of an app with a service or of an extension of one, change nothing and say how to fix it. `update` fails only the apps with a service, with their extensions, and updates the others. `install.sh` still installs updaemon, and says to turn the timer on once that is fixed. Apps without a service never need it.

The macOS update timer logs to `updaemon.log` in the service log directory above.

### Upgrading from 0.x

Re-run `install.sh` with `sudo`. The rest is automatic: the script puts the new updaemon in place, then runs its `timer` command, which converts the 0.x setup before it does anything else and says what it converted. Any other `updaemon` command run as root (the update timer's included) converts it the same way, except `self-install`.

```bash
curl -fsSL https://raw.githubusercontent.com/AdamTovatt/updaemon/master/install.sh | sudo bash
```

Each 0.x service or CLI tool becomes a system-wide app with the same name, source and restart setting. Its versions stay where they are, so nothing is downloaded again. `Environment=` lines in a service's unit (`EnvironmentVariables` in a plist) become the app's settings, and a `User=` line in its `[Service]` section (`UserName` in a plist) becomes the user it runs as, as `install --run-as` sets; that user must exist. A service set to `restart=manual` keeps running its old process until it next restarts. A CLI tool's command is its executable's name; the second link 0.x made under the tool's own name (`ripgrep` beside `rg`) is removed. Registry plugins are reinstalled from the new release and keep their secrets; any other plugin is reported with the `updaemon dist-install --as <alias> <url>` that installs it again. The update timer keeps its interval, and one 0.x had turned off stays off. A timer whose interval was edited by hand into a form updaemon does not write is left running as it is on Linux, where its runs then show in `status` as started by hand, and turned off on macOS, where the report says so.

A service's drop-ins (the `.conf` files in `/etc/systemd/system/<app>.service.d/`, such as the `override.conf` that `systemctl edit` writes) are never changed or removed. The new unit has the same name as the 0.x one, so systemd goes on applying them to it, and the dry run and the conversion list each one with what it still sets (values other than `User=` are left out, as they can be secrets). systemd applies the unit and then its drop-ins in file name order, the last `User=` winning (an empty one means root), and the app runs as that user: when a drop-in's `User=` differs from the unit's, the drop-in's wins, as it did under 0.x, and the report says so. A variable a drop-in sets stays the drop-in's and does not become a setting, even when the unit sets it too, since a setting would win over it. Drop-ins elsewhere (`/run/systemd/system`, `/usr/lib/systemd/system`, or a `service.d` that applies to every service) are not read.

An app is left out, and keeps running as before, when its unit was edited by hand in any other way, it runs as a user that does not exist, a drop-in has an `Environment=` line updaemon cannot read or one that sets `UPDAEMON_DATA_DIR`, its name is not a valid app name, it has no current version, or its unit, executable or command link is not what 0.x made. The report says which and what to do. Fix it, then run `sudo updaemon migrate` to convert what was left out; this also retries a plugin or the timer that failed. `sudo updaemon migrate --dry-run` shows what would be converted without changing anything. What the conversion replaces (the old config, unit template, units and timer) is kept in `0.x-backup` beside `config.json`.

### Upgrading from 1.3.0 or earlier

updaemon 1.3.0 and earlier kept their own versions in `versions/` under the scope's root, such as `/var/lib/updaemon/versions`. On a host with SELinux enforcing, systemd may not run a file there, so the update timer fails (`status=203/EXEC` in `journalctl -u updaemon`) and nothing is updated, updaemon included. Later releases keep them among the apps' versions (see the table above), where systemd runs them as it runs the apps, with no SELinux rule added.

On such a host, re-run `install.sh` with `sudo`: the new release installs itself among the apps, and the command the script runs next removes the old folder.

```bash
curl -fsSL https://raw.githubusercontent.com/AdamTovatt/updaemon/master/install.sh | sudo bash
```

Without SELinux, nothing needs doing. The first command a newer updaemon runs in the scope, other than `self-install`, moves it before anything else; that is usually the timer's next `update`, once the older updaemon has updated itself. The move copies the version the `updaemon` command leads to among the apps, runs the copy, links the command to it and removes `versions/` with the other versions in it. That run's own self-update is then skipped once, as it runs from the binary just removed; the next run updates as usual. A move that fails says why, leaves the command leading to a complete version that runs, and is tried again by the next command. If the command leads into `versions/` by a link made by hand, to something updaemon did not put there, the folder is kept and each command warns until the link leads elsewhere. `updaemon migrate --dry-run` shows what would be moved, with `sudo` for the system-wide updaemon.

## CLI Commands

An argument in angle brackets (`< >`) is required; one in square brackets (`[ ]`) is optional. `[app]` means one app, or every app when left out, and `<app>/<extension>` an extension of an app. `logs`, `set`, `unset`, `set-args` and `set-restart` work on apps only; given an extension, they name the command for its host. Use `sudo` for system-wide apps and leave it out for your own.

| Command | Description |
| --- | --- |
| [install](#install) | Install an app, or an extension of one, from a distribution plugin. |
| [update](#update) | Update every app and updaemon itself, or one app or extension. |
| [rollback](#rollback) | Go back to an earlier version of an app or extension. |
| [status](#status) | Show the apps, their extensions, their versions and whether they run. |
| [logs](#logs) | Show an app's service log. |
| [set, unset](#set-and-unset) | Change an app's settings. |
| [set-args](#set-args) | Change the arguments a service runs with. |
| [set-restart](#set-restart) | Choose whether changes of version restart a service. |
| [remove](#remove) | Remove an app or an extension. |
| [timer](#timer) | Check for updates on a schedule. |
| [self-update](#self-update) | Turn updaemon's own updates on or off. |
| [self-install](#self-install) | Install the updaemon you run as the `updaemon` command. |
| [dist-install](#dist-install) | Install a distribution plugin. |
| [dist-list](#dist-list) | List the installed plugins. |
| [secret-set](#secret-set) | Set a secret for a plugin. |
| [migrate](#migrate) | Convert an updaemon 0.x setup and move updaemon's own versions. |
| help | `updaemon help [command]` shows help, and the version; `updaemon help publishing` prints the publishing guide. |

### install

```bash
updaemon install <app> --from <plugin>:<remote> [--set KEY=VALUE]... [--command <name>] [--service] [--run-as <user>]
updaemon install <app>/<extension> [--from <plugin>:<remote>]
```

Downloads the latest release, reads its `updaemon.json`, asks for each required setting without a value, writes the app's command and service, and starts the service. `<app>` is the local name: the app's directory, service and data directory are named after it.

A service must keep running for its health-check window after it starts: 10 seconds, unless its `updaemon.json` sets `service.healthCheckSeconds` (see [Publishing with Updaemon](PublishingWithUpdaemon.md)). If it does not, the app stays installed and `install` fails, pointing to `updaemon logs <app>`.

A release that publishes a `SHA256SUMS` must match it, or nothing is installed; one without a line for the download fails before anything is downloaded. A download its plugin could not check against a published checksum is still installed, and `install` says it was not verified (see [Publishing with Updaemon](PublishingWithUpdaemon.md) for `SHA256SUMS`).

For `<app>/<extension>`, downloads the extension's latest release, asks the app whether it would load it and restarts the app. Without `--from`, it comes from where the app's `updaemon.json` knows it to; that source is stored, so a later release that knows another does not move it. If the app refuses the extension, or does not keep running with it, the extension is not installed, and the command fails with the reason. An app that is not a service, is set to manual restart or, on Linux, whose service is disabled is not restarted. The options that say what an app is, its settings and who runs it are refused: an extension runs in its app. A value it reads from the environment can be set on the app with `updaemon set`.

```bash
sudo updaemon install byteshelf --from github:owner/byteshelf --set BYTESHELF_URL=https://shelf.example
updaemon install mytool --from github:me/mytool --command mytool
sudo updaemon install byteshelf/images
```

### update

```bash
updaemon update [app[/extension]]
```

Installs each app's latest release, checked against its `SHA256SUMS` as `install` does. The new release's `updaemon.json` is read again, so a release can add settings or change its arguments. If it needs a setting the app has no value for, the current version keeps running and the message names the `updaemon set` command to run. So it does when the new release takes no extensions while any is installed; the message then names the `updaemon remove` commands.

An app and its extensions are updated together, whichever plugins they come from: everything is downloaded first, then the app's version that will run is asked about each extension, then what it accepts is switched to, with one restart. One that cannot be downloaded or is refused stays at its version and is tried again by the next run; the others and the app are still updated. When the app itself cannot be updated, its current version is asked instead. Every run asks about the extensions' versions that will run, so one the app does not load fails each run, and shows in `status`, until that is fixed or it is removed. If the app takes the update and loads neither version of an extension, the extension stays installed and the app runs without it. `update <app>/<extension>` updates only that extension. For extensions alone, a service that is disabled, which is possible only on Linux, is not restarted.

A restarted service must keep running for its health-check window, as after `install`. If it does not, the previous versions of all that was switched, the app and its extensions, run again, `update` fails pointing to `updaemon logs <app>`, and the failed versions are skipped: later updates pass over them until newer releases appear. `updaemon status` lists skipped versions.

If the switch itself fails, as when a command name is taken or the service cannot be restarted, or is cancelled with Ctrl+C, everything goes back too, but nothing is skipped: the next run tries again. See also [When a command is cut off](#when-a-command-is-cut-off).

After an update, old versions are deleted down to `releaseRetentionCount` in `config.json` (5 by default). The current version is always kept; one that a service still runs, as it was not restarted since, is not (see [set-restart](#set-restart)).

Without an app named, and while self-update is on, `update` ends by updating GitHub plugins and updaemon itself; see [self-update](#self-update).

A full disk or an unwritable directory fails the app or extension in question: its current version stays, nothing of the new one is left, and the error names the path that could not be written.

`status` shows the last run without an app named: when it finished, whether the timer started it, and what failed and why. Each such run replaces that record; one the timer starts that finds no update due (see [timer](#timer)) changes nothing and succeeds. Updating one app or extension leaves it as it is, except that it clears the failures of what did not fail. Removing an app or extension clears its failures too.

### rollback

```bash
updaemon rollback <app>[/<extension>] [version]
```

Makes an earlier kept version current again: the newest one older than the current version that is not skipped, or the version named. It rebuilds the app's command and service from that version's `updaemon.json`, checks it has every setting it needs, and restarts the service. A version that takes no extensions is refused while any is installed. The version rolled back from is skipped, so `update` does not install it again. The rollback stands whatever the service does: if it does not keep running for its health-check window, the command fails pointing to `updaemon logs <app>`.

Naming a newer kept version switches forward to it, for example to undo a rollback.

Rolling back an app leaves its extensions at their versions. The version rolled back to is asked about each; one it refuses is named, and that version runs without it. An extension is rolled back only to a version the app accepts. Rolling back an extension restarts the app, unless it is not a service, is set to manual restart or, on Linux, its service is disabled.

If `config.json` cannot be saved, on a full disk say, the rollback is switched back and fails naming the file, so nothing changes.

### status

```bash
updaemon status [app[/extension]]
```

Shows updaemon's version, its scope, the update timer, whether self-update is on and the last update run (for example `Last update: 2h ago by the timer, 1 failed (byteshelf: ...)`, or `never`), then one line per app: version, whether it is a command, a service or both, whether the service runs, where it comes from, and any skipped versions. An app's extensions are listed under it, each with its version, where it comes from and any skipped versions. `status` does not ask the app about them; the last update run did. On Linux, in a user's own scope with at least one service, it also warns while lingering is off, since the services then stop at logout.

### logs

```bash
updaemon logs <app> [-f]
```

Shows the last 100 lines of the app's service log: its journal on Linux, its log files on macOS. With `-f`, keeps showing new lines until Ctrl+C. A command writes to the terminal that runs it, so only services have a log.

### set and unset

```bash
updaemon set <app> KEY=VALUE... [--secret]
updaemon unset <app> KEY...
```

Changes the app's settings and restarts its service, also one that is stopped or crash-looping: on Linux unless its unit was disabled, on macOS always. The restarted service must keep running for its health-check window, as after an update; if it does not, the command fails pointing to `updaemon logs <app>`, and the change stays. A setting the app's `updaemon.json` declares secret is stored as a secret; `--secret` does the same for one it does not declare. A required setting cannot be unset. The variables updaemon sets itself, `UPDAEMON_DATA_DIR` and the one that tells an app where its extensions are, can be neither set nor unset. A value stored for such a variable before the app's `updaemon.json` declared it is dropped when a version that declares it becomes current.

### set-args

```bash
updaemon set-args <app> [-- args...]
```

Sets the arguments the service runs with, in place of the ones in its `updaemon.json`. Without `--`, goes back to those. The service is restarted and checked as `set` does.

### set-restart

```bash
updaemon set-restart <app> auto|manual
```

With `manual`, `update` installs a new version but leaves the running service alone; it runs the new version when it next restarts. The same goes for installing, rolling back and removing an extension. Useful for an app that applies updates on its own schedule. `auto`, the default, restarts it. Rolling back the app itself restarts it either way.

A version the service still runs, its own or an extension's, is not protected: once `releaseRetentionCount` newer ones were installed without a restart, it is deleted like any other.

### remove

```bash
updaemon remove <app> [--purge]
updaemon remove <app>/<extension>
```

Stops and deletes the app's service, its command, all its versions, its extensions, its settings and its secrets, and names the extensions. Its data directory is kept unless `--purge` is given, which on macOS also deletes its log files.

`<app>/<extension>` removes only that extension and restarts the app, unless it is not a service, is set to manual restart or, on Linux, its service is disabled. Its files are deleted once the app runs without it; where the service is not restarted, they stay until the extension is installed again or the app is removed. If the app then does not keep running, the removal stays and the command fails pointing to `updaemon logs <app>`. If `config.json` cannot be saved, the extension is put back and the command fails, as for `rollback`. `--purge` is refused: an extension has no data.

### timer

```bash
updaemon timer [<interval> [--keep] | -]
```

Updates everything every `interval` (`30s`, `10m`, `1h`, `1d`) with `updaemon update --timer`, run by a systemd timer on Linux and a launchd job on macOS. Without an interval, shows the current one, in the largest unit that fits (`24h` shows as `1d`); `-` turns it off and deletes its unit or plist. With `--keep`, a timer that is set keeps its interval and one turned off stays off; `install.sh` turns the timer on this way.

On Linux, the timer fires 5 minutes after it starts, and then checks once per interval, counted from when its last check started, whatever the time of day. An interval of more than an hour is split into equal steps of at most an hour, so `1d` checks every hour and `90m` every 45 minutes. It starts when it is set and at boot; a user's own timer starts with that user's service manager, so at login unless lingering is on. Each check runs the command with `--if-due` added, which does nothing until an interval has passed since the last run without an app named started, whoever started that. A tenth of the interval, at most a minute, is allowed for the timer not being exact. So a machine that was off past its interval updates 5 minutes after the timer starts, and setting the timer again triggers no update that isn't due. The timer counts again from a check that found nothing due, so a reboot can put the next update off by up to one step.

If the timer cannot be started on Linux, the command fails after trying to put the previous one back, or to remove the new one where there was none; if that fails too, it reports both. A timer set by updaemon 1.2.0 or earlier keeps running at fixed times of the day until it is set again; one of 24 hours or more never ran, as systemd refused it, so set it again.

### self-update

```bash
updaemon self-update [on|off]
```

When on, the default, `updaemon update` ends by updating updaemon to its latest release. The new version is downloaded into its own directory, beside the one running, must match its line in the release's `SHA256SUMS`, and must run there (`updaemon --version`) before the `updaemon` command is switched to it in one step. If anything fails, the running version stays and `update` reports why. The previous version is kept until the next self-update.

Registry plugins always come from the release of the updaemon that runs them: the first install or update after a self-update reinstalls them from the new release. If that fails, the apps using that plugin fail with the reason, and the installed plugin is kept.

Plugins installed with `dist-install github:<owner>/<repo>` are updated in the same step: when the release their repository marks Latest differs from the one installed, it is installed the way `dist-install` does. A release that fails is reported, and the installed plugin is kept. One refused for its checksum, its build for this machine or its plugin protocol is also skipped: later updates pass over it until another release is latest, and `dist-list` shows it. Install the plugin again with `dist-install` to retry a release fixed in place. If updaemon moves to a plugin protocol a plugin does not speak yet, the apps using it fail, naming the plugin and both protocol versions, until its repository releases a matching build.

Plugins installed from a URL are not updated; reinstall them with `dist-install` if a new updaemon needs a newer build.

Self-update replaces only the scope's own `updaemon` command. Running the system-wide updaemon as another user skips it, and says so.

Without an argument, shows whether self-update is on.

### self-install

```bash
updaemon self-install
```

Installs the updaemon you run as the scope's `updaemon` command, at its own version: system-wide as root, or your own. It is copied in among updaemon's own versions (see [System-wide or per user](#system-wide-or-per-user)), must run there (`updaemon --version`), and only then is the `updaemon` command switched to it, in one step. The version the command led to before stays for going back by hand, and any other is deleted, as a self-update does; installing the version the command already leads to deletes nothing. Over updaemon 1.3.0 or earlier nothing stays to go back to: the command led into the old `versions/` folder, which the next command removes, or, from 0.x, was a plain file, which is replaced. `install.sh` runs it on the build it downloaded and checked; you rarely need to yourself.

### dist-install

```bash
updaemon dist-install [--as <alias>] <plugin-name|github:owner/repo|url>
```

Installs a distribution plugin by registry name, from a GitHub repository, or from a URL. A registry plugin comes from the release of the updaemon you run, built for your machine. Each release carries the registry plugins for every platform updaemon itself is released for (see [RELEASE_GUIDE.md](RELEASE_GUIDE.md)); on another platform, build the plugin and install it from its URL. `install` already installs a missing registry plugin, so this is mostly for other plugins and aliases.

`github:<owner>/<repo>` installs a third-party plugin from the repository's latest release: its one asset named `*-<rid>`, such as `my-plugin-linux-arm64`. No such asset, or several, fails and lists the release's assets. The release must have a `SHA256SUMS` (see [Publishing with Updaemon](PublishingWithUpdaemon.md)). While self-update is on, `update` installs the repository's newer releases (see [self-update](#self-update)). The repository may be private: it is read with the `github` plugin's `githubToken`, which `dist-install` asks for at a terminal when it is needed.

A plugin already installed under the alias is replaced, but only once the new one has started and answered. A registry or GitHub plugin must first match its line in its release's `SHA256SUMS`; a plugin from a plain URL is not verified.

### dist-list

```bash
updaemon dist-list
```

Lists the installed plugins with their version, description and secrets, and how each is updated: with updaemon, with its GitHub repository's latest release (not while self-update is off, and naming a skipped release), or, for a URL plugin, not at all.

### secret-set

```bash
updaemon secret-set <plugin-alias> <key> [<value>]
```

Sets a secret for a plugin, such as `githubToken` for `github`. Without a value it asks for one without showing it, which keeps the secret out of the shell's history.

### migrate

```bash
updaemon migrate [--dry-run]
```

Upgrades what an older updaemon left in the scope, in order: converts what is left of an updaemon 0.x setup (see [Upgrading from 0.x](#upgrading-from-0x)), then moves updaemon's own versions out of `versions/` under the scope's root (see [Upgrading from 1.3.0 or earlier](#upgrading-from-130-or-earlier)). Each says when it has nothing to do; a 0.x setup is only ever system-wide, so in a user's own scope it says to run `sudo updaemon migrate` for one. With `--dry-run`, only shows what it would do.

### When a command is cut off

Before it switches an app or its extensions to other versions, updaemon saves in `config.json` what to put back. If the run is then killed, as when the machine is shut down, or putting it back fails, the next command that changes the app puts it back first: `update`, `rollback`, `set`, `unset`, `set-args`, `remove`, and `install` of an extension. This needs neither the network nor a plugin, only, for an app with a service, the service manager. It skips no version. A power cut is not covered, as what was written last may not be on the disk.

A rollback or a removal of an extension that was already recorded stands instead, as does what `set`, `unset` or `set-args` saved. The next command that changes the app then writes the app's files from that, and restarts its service if the command that was cut off was to restart it, which for settings it is unless the service is disabled. A service that is both stopped and disabled by then is left so.

Secrets are saved before the rest of a change and are not put back, so a `set` that was cut off can leave a secret without the plain settings given with it. An update to a release that declares a plain setting secret leaves its value among the secrets too when it is put back.

If it cannot be put back or written, for example because the directory of a version was deleted by hand, those commands fail and say why. `updaemon remove <app>` still removes the app, for which an app with a service needs the service manager. If only the restart fails, they warn and go on, as a changed setting may be what lets the service start; the restart is tried again by the next command that changes the app.

[↑ Back to top](#updaemon)

## Configuration

Everything updaemon keeps for a scope lives under its root directory (see [System-wide or per user](#system-wide-or-per-user)):

```
config.json            installed plugins and apps
last-update.json       the last update run, for status and for whether the timer's next one is due
updaemon.lock          held while a command changes anything, so two never do at once
plugins/<alias>/       each plugin's executable and secrets.txt
settings/<app>.env     each app's settings, readable by everyone
secrets/<app>.env      each app's secrets, readable only by the user it runs as
data/<app>/            each app's data, kept across updates; passed as UPDAEMON_DATA_DIR
0.x-backup/            what converting an updaemon 0.x setup replaced (system scope only)
```

Each app's versions sit next to a `current` link to the one that runs. A service also gets a `run` script there, which its unit or plist starts: it loads the app's settings and secrets, then runs the executable. A command on PATH is the same kind of script, so no secret is ever written into a unit or plist. Both set `UPDAEMON_DATA_DIR`, and the variable that tells an app where its extensions are, after the settings and secrets, so no stored value takes their place.

```
/opt/my-api/
├── 1.0.0/
├── 1.1.0/
├── current -> /opt/my-api/1.1.0
├── run
├── extensions/
│   └── images -> /opt/my-api/extension-versions/images/2.0.0
└── extension-versions/
    └── images/
        ├── 1.0.0/
        └── 2.0.0/
```

`extensions/` is there for an app that takes extensions, and holds a link to the current version of each; it can be empty. A download is called `<version>.partial` until it is complete and ready to run. One that a killed run left is deleted by the next download of that app or extension.

updaemon keeps its own versions there too, in the `updaemon` directory among the apps' (`/opt/updaemon/<version>/updaemon`), and instead of a `current` link, the `updaemon` command links to one of them. That name is reserved, so no app can take it.

### config.json

Updaemon writes this file; the commands above change it. One setting is meant for editing by hand: `releaseRetentionCount`, how many versions of each app and extension to keep (5 by default).

```json
{
  "format": 1,
  "installedPlugins": {
    "github": {
      "alias": "github",
      "path": "/var/lib/updaemon/plugins/github/Updaemon.GithubDistributionService",
      "source": { "kind": "registry", "name": "github", "release": "1.0.0" }
    }
  },
  "apps": [
    {
      "name": "byteshelf",
      "plugin": "github",
      "remote": "owner/byteshelf",
      "settings": { "BYTESHELF_URL": "https://shelf.example" },
      "autoRestart": true,
      "extensions": [
        { "id": "images", "plugin": "github", "remote": "owner/byteshelf/byteshelf-images.zip", "skippedVersions": [] }
      ],
      "skippedVersions": [ "1.4.0" ]
    }
  ],
  "releaseRetentionCount": 5,
  "selfUpdate": true
}
```

`skippedVersions` lists the versions `update` passes over: each failed its health check or was rolled back from. An app's `unfinished` is there only while it is changed, or after a change that was [cut off](#when-a-command-is-cut-off), could not be put back or still owes a restart. A registry plugin's `release` is the updaemon release it came from. A GitHub plugin's source is `{ "kind": "github", "owner": "...", "repo": "...", "tag": "v2.1.0" }`, with the tag of the release installed, and `"skippedTag"` when a later release was refused. `selfUpdate` is what `updaemon self-update on|off` sets.

[↑ Back to top](#updaemon)

## Creating Distribution Plugins

Distribution plugins are separate AOT-compiled executables that communicate with updaemon via named pipes using a JSON-RPC protocol. The contract is defined in the separate **Updaemon.Common** project.

### Quick Start

1. **Reference Updaemon.Common** in your plugin project.

2. **Implement IDistributionService**:
   ```csharp
   using Updaemon.Common;
   
   public class MyDistributionService : IDistributionService
   {
       public DistributionServiceInformation GetServiceInformation() { /* ... */ }
       public Task InitializeAsync(SecretCollection secrets, CancellationToken cancellationToken = default) { /* ... */ }
       public Task<Version?> GetLatestVersionAsync(string serviceName, CancellationToken cancellationToken = default) { /* ... */ }
       public Task<DownloadResult> DownloadVersionAsync(string serviceName, Version version, string runtimeIdentifier, string targetPath, CancellationToken cancellationToken = default) { /* ... */ }
   }
   ```

3. **Host using DistributionServiceHost**:
   ```csharp
   using Updaemon.Common.Hosting;
   
   class Program
   {
       static async Task Main(string[] args)
       {
           await DistributionServiceHost.RunAsync(args, new MyDistributionService());
       }
   }
   ```

That's it! The `DistributionServiceHost` handles all the named pipe server infrastructure, argument parsing, RPC routing, and error handling automatically.

For detailed instructions and advanced options, see [Updaemon.Common/README.md](Updaemon.Common/README.md).

### Plugin Requirements

1. Reference the **Updaemon.Common** project or NuGet package
2. Implement the `IDistributionService` interface from `Updaemon.Common`
3. Accept `--pipe-name <name>` command-line argument
4. Host a named pipe server that handles JSON-RPC requests
5. Use `CommonJsonContext` for RPC serialization (AOT-compatible)
6. Be compiled as an AOT executable for the target platform (linux-arm64, linux-x64, or osx-arm64)

To let users install it with `updaemon dist-install github:<owner>/<repo>`, publish it as Updaemon.Common's README describes under "Publishing a plugin on GitHub".

### RPC Protocol

The RPC types (`RpcRequest` and `RpcResponse`) are defined in `Updaemon.Common.Rpc`:

**Request:**
```json
{
  "id": "unique-request-id",
  "method": "GetLatestVersionAsync",
  "parameters": "\"MyApp\""
}
```

`DownloadVersionAsync` takes an object: `"{\"serviceName\":\"MyApp\",\"version\":\"1.2.3\",\"runtimeIdentifier\":\"linux-arm64\",\"targetPath\":\"/opt/my-app/1.2.3.partial\"}"`, and returns whether the download was verified against a checksum: `"{\"verified\":true}"`.

**Response:**
```json
{
  "id": "unique-request-id",
  "success": true,
  "result": "\"1.2.3\"",
  "error": null
}
```

**Important:** Use `Updaemon.Common.Serialization.CommonJsonContext` for serializing/deserializing RPC messages to ensure AOT compatibility.

[↑ Back to top](#updaemon)

## Architecture Decisions

### Why a Separate Common Project?

The **Updaemon.Common** project contains only the shared code between updaemon and distribution plugins:
- `IDistributionService` interface
- RPC message types (`RpcRequest`, `RpcResponse`)
- JSON serialization context for AOT compatibility
- Utility classes (e.g., `DownloadPostProcessor` for archive extraction)

**Benefits:**
- **Clean separation**: Plugin authors only reference what they need, not updaemon's entire codebase
- **Clear versioning**: The common library can be versioned independently
- **Reduced coupling**: Internal updaemon changes don't affect plugin authors
- **NuGet distribution**: Can be published as a standalone package for easy consumption
- **Better testing**: Plugins can test against a stable, minimal library
- **Shared utilities**: Common functionality like archive extraction can be reused across plugins

Without this separation, plugin authors would either need to reference the entire Updaemon project (pulling in unnecessary dependencies like command handlers, config managers, etc.) or manually recreate the interface definitions and utilities (risking version drift and errors).

### Why AOT Compilation?

Updaemon uses AOT (Ahead-of-Time) compilation instead of traditional JIT (Just-in-Time) compilation for several key reasons:

- **Lightning fast startup time**: As a one shot CLI tool that runs frequently (potentially on every update check), AOT provides near-instant startup with no JIT warmup overhead
- **Single executable deployment**: The entire application compiles to a single native binary, making installation as simple as copying one file
- **No runtime dependencies**: Target systems don't need the .NET runtime installed, reducing deployment complexity and system requirements
- **Lower memory footprint**: AOT binaries use less memory than JIT-compiled applications, important for a background service

### Why Pluggable Distribution Services?

Updaemon uses a plugin architecture for distribution services to maintain true flexibility:

- **Support diverse distribution methods**: Different organizations use different distribution systems (custom file servers, cloud storage, package registries, etc.)
- **No vendor lock-in**: Users can implement their own distribution service without modifying updaemon's core
- **Evolution over time**: New distribution methods can be added as they emerge without updating updaemon itself
- **Custom authentication**: Each plugin can handle its own authentication mechanisms (API keys, OAuth, certificates, etc.)

By separating service management and update decisions (updaemon core) from file acquisition and retrieval (distribution plugins), the system remains adaptable to any deployment workflow.

### Why Named Pipes with JSON-RPC Instead of DLL Plugins?

AOT compilation doesn't support dynamic assembly loading at runtime. Named pipes with JSON-RPC allow us to:
- Keep plugins as separate processes
- Maintain AOT compatibility (using System.Text.Json source generation)
- Isolate plugin failures from updaemon
- Support plugins written in any language
- Human-readable messages for debugging

### Why System.Version?

Using `System.Version` provides:
- Standardized semantic versioning
- Built-in comparison operators
- Clear contract between updaemon and plugins

### Why Symlinks?

Symlinks enable:
- Zero-downtime deployments
- Rollback by repointing the link (`updaemon rollback`)
- Multiple versions coexisting on disk
- Atomic version switching

### Why a Separate Service Manager Implementation per OS?

Linux services are managed by systemd via `systemctl` and `.service` unit files under `/etc/systemd/system/`. macOS services are managed by launchd via `launchctl` and `.plist` LaunchDaemon files under `/Library/LaunchDaemons/`. The two systems have similar concepts (start, stop, enable, periodic timer, log capture) but completely different command lines, file formats, and mental models; no realistic shim papers over them cleanly.

Updaemon hides this difference behind three interfaces, `IServiceManager`, `ITimerManager` and `IUnitFileManager`, with a Linux implementation backed by systemd and a macOS implementation backed by launchd. `Program.cs` picks the right concrete classes at startup based on `OperatingSystem.IsMacOS()`. Every path (config, app versions, commands, units, logs) comes from one `UpdaemonScope`, chosen at startup for the platform and for system or user, so each call site stays OS-agnostic.

**Benefits:**
- Command code (`InstallCommand`, `UpdateCommand`, `TimerCommand`, etc.) doesn't branch on the platform.
- Adding a new OS means writing three small classes and its paths in `UpdaemonScope`, with no changes to the call sites.
- Tests run cleanly on either OS because the interfaces are mockable.

**Trade-off:** there's some duplication between the two timer implementations (one writes a `.service` + `.timer` pair with `OnActiveSec` and `OnUnitActiveSec`, the other writes a single plist with `StartInterval`). That duplication is intrinsic to the underlying system contracts, not avoidable at the .NET layer.

[↑ Back to top](#updaemon)

## System Architecture

```mermaid
graph TB
    CLI[updaemon command] --> Commands

    subgraph Commands
        Install[install]
        Update[update]
        Rollback[rollback]
        Settings[set, unset, set-args]
        Read[status, logs]
        Remove[remove]
    end

    subgraph Core
        Updater["App Updater<br/>download all, ask the host, switch"]
        Preparer["App Preparer<br/>end what an earlier run left unfinished"]
        Readiness["Switch Readiness<br/>can the new version take over?"]
        Switcher["App Switcher<br/>switch, restart once, put back what fails"]
        Changer["Settings Changer<br/>apply settings, restart"]
        Restorer["Switch Restorer<br/>put back, or write the files that are to follow"]
        Check["Extension Check<br/>would the host load it?"]
        Deployer["Service Deployer<br/>stage, activate, start, health check"]
        Versions["Version Store<br/>downloads, links, old versions"]
        Files["App File Writer<br/>command, unit, settings file, folder of extensions"]
        EntryStore["App Entry Store<br/>entries in config.json, secrets"]
        Sessions["Plugin Sessions<br/>each plugin started once"]
        PluginProvider[Plugin Provider]
        Scope["UpdaemonScope<br/>every path"]
    end

    subgraph Distribution
        DistClient[Distribution Service Client]
        Plugins[Plugin processes]
    end

    Manager["systemd (Linux) / launchd (macOS)"]

    Commands --> Deployer
    Install --> EntryStore
    Install --> PluginProvider
    Settings --> Changer
    Commands --> Preparer
    Commands --> Switcher
    Install --> Sessions
    Install --> Check
    Rollback --> Check
    Rollback --> Readiness
    Update --> Updater
    Updater --> Sessions
    Updater --> Check
    Updater --> Readiness
    Updater --> Switcher
    Updater --> Deployer
    Updater --> Versions
    Readiness --> Deployer
    Readiness --> Versions
    Readiness --> EntryStore
    Check --> Versions
    Preparer --> Restorer
    Preparer --> EntryStore
    Preparer --> Deployer
    Preparer --> Manager
    Changer --> Preparer
    Changer --> Deployer
    Changer --> Manager
    Switcher --> Readiness
    Switcher --> Restorer
    Switcher --> Deployer
    Switcher --> Versions
    Switcher --> Manager
    Restorer --> Deployer
    Restorer --> Versions
    Restorer --> Manager
    Sessions --> PluginProvider
    Sessions --> DistClient
    Deployer --> Files
    Deployer --> Manager
    Deployer --> Versions
    Versions --> DistClient
    DistClient -->|JSON-RPC over a named pipe| Plugins
    Core -.-> Scope
```

[↑ Back to top](#updaemon)

## Update Flow

```mermaid
sequenceDiagram
    participant Update as update
    participant Plugin as Distribution plugin
    participant Disk as App directory
    participant Host as Host's executable
    participant Manager as systemd / launchd

    Update->>Disk: End what an earlier run left unfinished
    loop The app, then each of its extensions
        Update->>Plugin: Latest version of owner/repo?
        Plugin-->>Update: 1.1.0 (current 1.0.0, not skipped)
        Update->>Plugin: Download 1.1.0
        Plugin->>Disk: Files into 1.1.0.partial/
        Update->>Disk: Read its updaemon.json (the app's), make it readable, rename to 1.1.0/
    end
    Update->>Disk: Check every required setting has a value
    Update->>Host: Would this version load each extension?
    Host-->>Update: Yes, or why not
    Update->>Disk: Save what to put back
    Update->>Disk: Repoint current, write command, unit and settings file, repoint the accepted extensions
    Update->>Manager: Restart, once
    Update->>Manager: Still running after its health-check window, not restarted?
    alt it is
        Update->>Disk: Save that the switch stands
        Update->>Disk: Prune old versions
    else it is not
        Update->>Disk: Repoint all of it back, rewrite the app's files
        Update->>Disk: Save that it is back, and the failed versions as skipped
        Update->>Manager: Restart
    end
    Note over Update: After every app: GitHub plugins, then self-update, the same way for updaemon's own binary
```

[↑ Back to top](#updaemon)

## Plugin Communication Architecture

```mermaid
graph LR
    subgraph Updaemon Process
        DistClient[Distribution Service Client]
        RpcLayer[JSON-RPC Serialization]
    end
    
    subgraph Plugin Process
        NamedPipe[Named Pipe Server]
        PluginImpl[Plugin Implementation]
        RemoteAPI[Remote Distribution API]
    end
    
    DistClient -->|Start Process| PluginImpl
    DistClient <-->|JSON-RPC over Named Pipe| NamedPipe
    NamedPipe <--> PluginImpl
    PluginImpl <-->|HTTPS| RemoteAPI
    
    RpcLayer -.->|Defines Contract| NamedPipe
```

[↑ Back to top](#updaemon)

## File System Data Flow

```mermaid
graph TB
    subgraph "Scope root, for example /var/lib/updaemon"
        ConfigJson["config.json<br/>plugins and apps"]
        PluginsDir["plugins/<br/>executables, secrets.txt"]
        AppFiles["settings/, secrets/<br/>each app's values"]
        DataDir["data/app<br/>kept across updates"]
    end

    subgraph "App versions, for example /opt/app"
        V100["1.0.0/"]
        V110["1.1.0/<br/>with its updaemon.json"]
        Current["current"]
        ExtensionVersions["extension-versions/id/<br/>each extension's versions"]
        Extensions["extensions/id"]
    end

    Unit["service unit or plist"]
    Command["command on PATH"]

    Updaemon[updaemon] -->|Downloads| V110
    Updaemon -->|Downloads| ExtensionVersions
    Updaemon -->|Repoints| Current
    Updaemon -->|Repoints| Extensions
    Updaemon -->|Writes from the manifest| Unit
    Updaemon -->|Writes from the manifest| Command
    Updaemon -->|Writes| AppFiles
    Current --> V110
    Extensions --> ExtensionVersions
    V110 -.->|Loads| Extensions
    Unit -->|Runs| Current
    Command -->|Runs| Current
    Unit -.->|Reads| AppFiles
    Command -.->|Reads| AppFiles
```

[↑ Back to top](#updaemon)

## High Level Overview

```mermaid
graph LR
    A([Wait for the timer])
    subgraph Distribution Plugins
        B{New release, not skipped?}
        C[Download it]
    end
    D["• Read its updaemon.json<br/>• Ask it about its extensions<br/>• Rewrite command and service<br/>• Repoint current and extensions<br/>• Restart and check it stays up<br/>• Otherwise go back and skip it"]

    A --> B
    B -->|Yes| C
    B -->|No| A
    C --> D --> A
```

[↑ Back to top](#updaemon)

## License

MIT


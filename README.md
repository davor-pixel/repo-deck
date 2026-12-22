# RepoDeck

**Keep all your local Git repositories up to date with one click.**

RepoDeck is a deliberately small Windows app that shows every Git repository on your PC on one
screen: its branch, how far it is behind or ahead, and whether it has uncommitted changes.
**Fetch all** checks every repository at once, and **Pull all** updates the ones where that is safe.

![RepoDeck fetching seven repositories with one click, then pulling the ones that are behind and skipping the two with uncommitted changes](docs/demo.gif)

## Who it is for

- **You work across many repositories** and want all of them current before you start, without
  opening each one or running `git pull` in twenty folders.
- **Your team pushes all day.** One look shows which repositories are behind, and one click
  brings them up to date.
- **You point AI coding tools at local checkouts.** An assistant that reads last week's code gives
  last week's answers. Pull everything first, then let it analyse.
- **You want to know what you left unfinished.** **Needs attention** lists only the repositories
  that are behind, ahead, or have uncommitted changes.

It is not a full Git client. There are no diffs, no history and no merge tools, and Commit and Push
are switched off until you turn them on. If you need those, use the tool you already have;
RepoDeck is for the overview and the pull.

## What you see

![RepoDeck showing eight repositories grouped by folder, with behind, ahead and changed counts and a Pull button on each row](docs/screenshot.png)

It looks like a Windows 11 app (Fluent design through [WPF-UI](https://github.com/lepoco/wpfui)), in a
light or dark theme. Each repository is a card with its name, folder, branch dropdown, three small
pills for **behind**, **ahead** and **changed**, and a Pull button (Push and Commit are off until you
switch them on in Settings). A switch above
the list picks one of three **views**: one plain list, groups by folder, or your own groups that
you arrange by dragging.

- **Branch dropdown** lists local branches, then remote branches you don't have locally yet.
  Picking one switches to it (a remote branch becomes a local tracking branch).
- **Behind / Ahead** are commits compared with the upstream branch. RepoDeck fetches when it opens
  and then every 10 minutes in the background (see Settings). **Fetch all** fetches right away.
  A branch with nothing to compare with shows one label instead of the two pills: **Not published**
  (not on the remote yet; Push publishes it), **Remote gone** (the remote branch was deleted; every fetch notices this),
  **Not followed** (published, but this clone was made with `--single-branch` or `--depth` and doesn't follow
  the branch, so there are no counts; Pull and Push still work) or **Detached**.
- **Filter** (top right, above the list) narrows what is shown. Type words to match a repository's
  name, folder or branch (every word must match). **Needs attention** shows only repositories that
  are behind, ahead, have uncommitted changes or show an error. Both work in all three views, and the
  count next to the title reads like "7 of 40". The filter only hides rows: Fetch all, Pull all and
  Refresh still work on every repository. It isn't saved.
- **Keys:** `F5` refreshes, `Shift+F5` fetches all, `Ctrl+F` goes to the filter box and `Esc` clears
  the filter. Pull all has no key on purpose.
- **Changed** counts changed and deleted files that aren't committed, and new files. A new folder
  that git doesn't track yet counts once, however many files are in it. Commit still adds all of them.
- **Commit** (off by default; switch it on in Settings) asks for a message and commits *all* changes in
  that repository. The window lists exactly what will be committed, read-only: a short kind
  (Changed, New, Deleted, Renamed, Conflict) and the path, one line for each entry counted in
  **Changed**, so a new folder is one line ending in `/`. Only the first 200 are shown, then
  "…and N more". If git can't give the list, the window still opens and says so. While a merge has
  unresolved conflicts it refuses and says so, because committing would save the conflict markers.
  It also refuses while a new folder is a Git repository of its own, because Git would store only a link
  to it and none of its files.
- **Push** is off by default too; switch it on in Settings.
- The line under the name shows the last result, in red when something failed. Hover to read it all.
  It stays until you do something else with that repository or press Refresh.

The buttons above the list work on every repository:

- **Refresh** re-reads local status and clears old result lines. It doesn't use the network.
- **Fetch all** fetches every repository. While it runs you can still add, find, clone and refresh;
  only Fetch all and Pull all wait.
- **Pull all** fetches, then pulls only the repositories where that is clearly safe: behind the
  remote, nothing uncommitted and no local commits. Every other repository is skipped and its row
  says why. Repositories that couldn't be fetched are counted in the status line at the bottom.

When you switch back to RepoDeck from another window it re-reads local status by itself. That and the
background fetch only update the numbers; they leave the last result on each row.

## Which repositories it shows

RepoDeck keeps its own list of repositories, which can live anywhere on your PC.

- **First start:** the list is filled with the repositories found in the clone folder
  (`%USERPROFILE%\source\repos` unless you changed it, see Settings). If that folder doesn't exist,
  the list starts empty and nothing is created; Clone makes the folder when you first use it.
  After that, the list only changes when you change it.
- **Add folder…** adds one existing repository. You can pick any folder inside it; RepoDeck adds
  the repository's top folder. A folder that isn't a Git repository is refused.
- **Find repos…** searches drives or folders you choose, only when you press Search. It runs in the
  background with progress and a Stop button, and skips `Windows`, `Program Files`, `ProgramData`,
  `AppData`, hidden folders, folders whose name starts with a dot, and dependency and build folders
  (`node_modules`, `obj`, `venv`, `site-packages` and similar). Folders called `bin` or `packages`
  are searched like any other. The results come with
  checkboxes: ones already in your list are marked, and only the ones you tick are added.
- **Clone…** shows the GitHub repositories you can reach to pick from, or takes any address you paste (HTTPS or
  SSH). It clones into the clone folder and adds the new repository to the list. If a folder with that
  name already exists, RepoDeck refuses and leaves it alone. While it clones, a **Cancel** button
  shows in the status line at the bottom. A clone that is cancelled or fails removes the folder it
  started, so you can try the same name again.
- **Remove from list** (right-click a row) stops showing a repository. The folder isn't touched,
  and you can add it back with Add folder.

A repository whose folder has disappeared stays in the list with a red note, so you can remove it.

### Your GitHub repositories in Clone

The list comes from the [GitHub CLI](https://cli.github.com) (`gh`). Install it and sign in once:

```powershell
winget install GitHub.cli
gh auth login
```

The list has every repository you can reach, not only your own: the ones you own, those of
organisations you belong to, and ones you collaborate on, newest push first. The owner is shown
before each name, and the filter box above the list matches owner or name.

- **Protocol:** Clone uses what gh is set to (`gh config get git_protocol`). With `ssh` it clones
  `git@github.com:owner/name.git`, otherwise `https://github.com/owner/name.git`. Change it with
  `gh config set git_protocol ssh`.
- **Reload:** the list is kept in memory while RepoDeck runs, so opening Clone again shows it at
  once, with the time it was loaded (for example "Loaded 14:02"). **Reload** fetches a fresh list;
  if that fails, the old list stays and the problem is shown. The list is never written to a file,
  so private repository names stay out of your settings.
- A very long list can take a few seconds; RepoDeck waits up to 3 minutes. If any page fails, the
  whole list counts as failed rather than showing part of it.

RepoDeck only runs `gh api` and `gh config get`; it never sees or stores a token or password (gh
keeps its own sign-in). Without the GitHub CLI, Clone still works with a pasted address.

## Views and groups

The switch under the title picks the view. RepoDeck remembers it.

- **List**: every repository in one list, no groups.
- **By folder**: each repository goes in the group named after its **parent folder**, so
  `C:\Code\work\api-client` is in **work**. These groups make themselves.
- **My groups**: your own groups, one level, in the order you choose.
  - **New group** adds an empty group.
  - **Drag** a repository onto a group's header (or an empty group) to move it there, or between two
    repositories to change the order. A thin line shows where it will land.
  - Right-click a repository → **Move to group…** does the same without dragging, and can take it
    out of every group.
  - Right-click a group's header → **Rename group…** (a name that already exists merges the two) or
    **Delete group** (its repositories go to **Ungrouped**).
  - Repositories in none of your groups are in **Ungrouped** at the end.

In both grouped views, click a group's header to close or open it; RepoDeck remembers which groups
are closed in each view. The header shows how many repositories the group has and, when it matters,
how many are behind, have changes or have a problem, so you see it even while the group is closed.
Switching views never loses your own groups.

Groups only change RepoDeck's list. Folders on disk never move, and no Git command runs.

## Right-click a row

- **Open in Explorer**
- **Open terminal here** (Windows Terminal if installed, otherwise PowerShell)
- **Open in VS Code** (only shown when `code` is on PATH)
- **Move to group…** (in the My groups view)
- **Remove from list** (leaves the folder alone)

## Delete (off unless you turn it on)

Delete removes the **local folder only**. It never deletes anything on GitHub or any other remote.

- It is off by default. Turn it on in the gear → Delete button.
- It asks first, naming the repository and its folder, and warns about anything that would be lost:
  uncommitted changes, commits that are on no remote (on a local branch or a detached HEAD), commits that
  are only on a tag, stashes,
  a repository with no remote,
  files Git ignores (such as `.env` or build output), and linked worktrees that would stop working.
  If the folder is itself a linked worktree, it says where the commits live and that
  `git worktree prune` is needed in the main repository.
- The folder goes to the **Recycle Bin**, so you can restore it. It works for very deep folders
  (such as `node_modules`) too. If Windows can't use the Recycle Bin for it, Windows warns before
  deleting it for good.
- It only deletes a folder that is in RepoDeck's list and is a Git repository. It never deletes a
  drive, a Windows or Program Files folder, your user folder, Desktop, Documents or AppData, or a
  folder that holds one of them, and it doesn't follow links to other folders.

## Settings (the gear)

- **Theme**: Same as Windows (default, and it follows Windows when you change it there), Light or Dark.
- Switches for the **Push**, **Commit**, **Clone**, **Pull all** and **Delete** buttons. Hidden
  buttons disappear from the screen. **Push**, **Commit** and **Delete** are off on a new install, so
  RepoDeck starts out pull-only; switch Push and Commit on here when you want them. A value already
  saved in your settings file is kept.
- **Fetch every N minutes** turns the background fetch on or off (it also covers the fetch at start),
  and **Fetch interval** picks 5, 10, 15, 30 or 60 minutes.
- **Clone folder** sets where Clone puts new repositories (default `%USERPROFILE%\source\repos`).

RepoDeck also remembers the window's position, size and maximized state (`Window*` fields in the
file). If the saved spot is no longer on a screen, it opens centred at the default size.

Everything is saved in `%APPDATA%\RepoDeck\settings.json`:

```json
{
  "RootFolder": "C:\\Code",
  "Repositories": [
    "C:\\Code\\repo-deck",
    "D:\\Work\\api"
  ],
  "ScanDepth": 3,
  "ShowPush": false,
  "ShowCommit": false,
  "ShowClone": true,
  "ShowPullAll": true,
  "AutoFetch": true,
  "AutoFetchMinutes": 10,
  "ShowDelete": false,
  "Theme": "System",
  "View": "Custom",
  "CustomGroups": [
    { "Name": "Photos", "Repositories": [ "C:\\Code\\photo-app" ] }
  ],
  "CollapsedFolderGroups": [ "Work" ],
  "CollapsedCustomGroups": [ "Ungrouped" ]
}
```

- `RootFolder`: the clone folder, also searched once on the very first start. If the line is missing
  or blank, RepoDeck uses `%USERPROFILE%\source\repos`.
- `Repositories`: the list of repositories shown. Delete the line to have RepoDeck fill it from
  `RootFolder` again on the next start.
- `ScanDepth`: how many folders deep that first-start search looks.
- `Theme`: `System`, `Light` or `Dark`.
- `View`: `Flat` (List), `Folder` (By folder, the default) or `Custom` (My groups).
- `CustomGroups`: your own groups in order, each with its repositories in order. A repository that
  isn't listed is in Ungrouped.
- `CollapsedFolderGroups` and `CollapsedCustomGroups`: the groups that are closed in each view.

Settings from the earlier build (`GroupRepos`, `RepoGroups`, `CollapsedGroups`) are read once and
turned into the new ones: groups you named become My groups.

You can edit the file by hand. If it can't be read (a typo in the JSON), RepoDeck starts with default
settings, tells you once, and keeps your old file as `settings.bad.json` next to it (a previous one is
replaced). Fix it there and copy it back. Entries in the lists that are blank, not full paths or
repeated are dropped when the file is read. Only one RepoDeck runs at a time; starting it again brings
the open window to the front. If the open one runs as administrator or as another user, Windows doesn't
allow that, so the second start says so and closes.

The last two entries in the gear menu are **Report a problem** (see [Problems and ideas](#problems-and-ideas))
and the version you are running, which opens the project page where new versions are published.

## What it will never do

- No force-push. Push is a plain `git push` (or `git push --set-upstream origin <branch>` the first time).
- Push never quietly brings back a remote branch that was deleted (for example after a merge). It asks first.
- Pull is `git fetch` and then `git merge --ff-only`: it only fast-forwards. When your branch and the
  remote both have new commits, it stops with a message and changes nothing.
- Pull and switching branch never replace a file that Git doesn't track, even one it ignores, such as
  your own `.env`. When the remote or the other branch has a file with that name, RepoDeck stops and names it.
- Submodules that are exactly where the repository wants them follow along after a pull or a switch.
  One that you moved to another commit yourself is left alone.
- No reset, no discard, no stash, no rebase. Switching branch uses `git switch`, which refuses
  when it would overwrite uncommitted changes.
- Nothing on GitHub is ever deleted or changed, apart from what Push sends.

## Command line (for scripts and AI coding assistants)

`repodeck-cli.exe` sits next to `RepoDeck.exe`. It works on the same list of repositories, with no window. It has exactly three commands:

- `repodeck-cli status`: the local status of every repository. It makes no network call.
- `repodeck-cli fetch`: runs `git fetch --all --prune` in every repository, then reports the status. If only another remote than the current branch's can't be reached, the repository still counts as fetched, with a message.
- `repodeck-cli pull`: fetches every repository, then pulls only those where that is clearly safe. Every other repository is skipped, with the reason.

The safety rule is the same one Pull all uses, and it is the same code: pull only when the branch is behind its upstream, nothing is uncommitted, and there are no local commits. Pulls only fast-forward. There is no commit, push, switch, clone or delete, and nothing that changes your saved list.

| Option | Meaning |
|---|---|
| `--json` | Print one JSON object on stdout instead of text. |
| `--settings <path>` | Read this settings file instead of `%APPDATA%\RepoDeck\settings.json`. |
| `--repo <path>` | Use this folder instead of the saved list. Repeat it for more folders. The settings file is not read then. |
| `-h`, `--help` | Show the help. |
| `--version` | Show the version. |

The settings file is only read, never written or created. If it is missing or can't be read, the tool says so on stderr and stops (exit code 2). An empty list is fine. It never asks for a password: a repository that needs credentials fails with git's message. Up to four repositories run at a time, and the output keeps the order of your list.

Exit codes:

| Code | Meaning |
|---|---|
| 0 | It ran and no repository failed. Skipped repositories are not failures. |
| 1 | At least one repository failed (folder gone, not a repository, fetch or pull error). |
| 2 | Wrong command line, or the settings file is missing or unreadable. |
| 130 | Cancelled with Ctrl+C. A repository whose files are being updated is finished first; press Ctrl+C again to stop at once. |

With `--json`, stdout holds one UTF-8 object and nothing else. Names are snake_case. `branch` and `upstream` are `null` when there is none. `behind`, `ahead` and `changed` are `null` when they could not be read. `action` is one of `none` (status), `fetched`, `pulled`, `up_to_date`, `skipped` or `failed`. `message` holds the skip reason, the error, or a warning about something that still worked (for example that one of several remotes couldn't be reached), and is `null` otherwise. The summary counts depend on the command: `status` gives `total`, `behind`, `ahead`, `changed` and `failed`; `fetch` gives `total`, `fetched` and `failed`; `pull` gives `total`, `pulled`, `up_to_date`, `skipped` and `failed`.

```json
{
  "command": "pull",
  "repositories": [
    {
      "path": "C:\\Users\\you\\source\\repos\\api",
      "name": "api",
      "branch": "main",
      "upstream": "origin/main",
      "behind": 0,
      "ahead": 0,
      "changed": 0,
      "action": "pulled",
      "message": null
    },
    {
      "path": "C:\\Users\\you\\source\\repos\\web",
      "name": "web",
      "branch": "main",
      "upstream": "origin/main",
      "behind": 2,
      "ahead": 0,
      "changed": 3,
      "action": "skipped",
      "message": "3 uncommitted changes."
    }
  ],
  "summary": { "total": 2, "pulled": 1, "up_to_date": 0, "skipped": 1, "failed": 0 }
}
```

To make an assistant work on current code, put something like this in its instructions:

```
Before you analyse code, run `repodeck-cli pull --json` and read the result.
Treat repositories with action "skipped" or "failed" as possibly out of date, and say so.
Never pull or fetch by hand in those repositories.
```
## Install

Download from the [Releases](https://github.com/davor-pixel/repo-deck/releases) page:

- **`RepoDeck-<version>-setup.exe`**: installs for your user only (no administrator rights) into
  `%LOCALAPPDATA%\Programs\RepoDeck`, with a Start menu entry and an optional desktop shortcut.
  Uninstall it from Windows Settings > Apps. Your settings in `%APPDATA%\RepoDeck` are left in place, and
  so are the files the app unpacks when it starts, about 8 MB per version in `%TEMP%\.net\RepoDeck`. You can
  delete both folders.
- **`RepoDeck-<version>-win-x64.zip`**: one portable `RepoDeck.exe` and `repodeck-cli.exe` (plus the licence and a short
  README). Unzip it anywhere and run it. To remove it, delete the files, `%APPDATA%\RepoDeck` and
  `%TEMP%\.net\RepoDeck`.

Both need Windows 10 or 11 (64-bit) and [Git for Windows](https://git-scm.com/download/win). You
don't need to install .NET: it is inside the download, which is why the file is large.

The files are **not code-signed**, so Windows SmartScreen may warn the first time you run them.
Choose **More info**, then **Run anyway**. Each release lists SHA-256 checksums you can compare with
`Get-FileHash`.

## Requirements

- Windows 10 or 11 (64-bit)
- [Git for Windows](https://git-scm.com/download/win) on `PATH` (RepoDeck calls `git.exe`, so pull
  and push use the sign-in you already have through Git Credential Manager or SSH)
- .NET 10 SDK or newer to build (the WPF-UI package comes from NuGet on the first build). The app runs on the .NET 10 or newer desktop runtime
- Optional: the [GitHub CLI](https://cli.github.com) for the GitHub list in Clone

## Problems and ideas

Found a bug, or have an idea? [Open an issue](https://github.com/davor-pixel/repo-deck/issues/new/choose)
on GitHub (you need a GitHub account). There is a short form for bugs and one for ideas.

- From the app: the gear menu has **Report a problem**, which opens the bug form in your browser with
  your RepoDeck version already filled in. Nothing else is sent.
- A good bug report says what happened, what you expected, the steps, and your RepoDeck, Windows and
  Git versions. The RepoDeck version is the last entry in the gear menu, or `repodeck-cli --version`.
- Please leave out private repository names, paths and tokens.

RepoDeck is small on purpose, so not every idea will be added, but all of them are read.

## Build and run

In **PowerShell** or **Windows Terminal**, from the repository folder:

```powershell
dotnet test
dotnet run --project src\RepoDeck
```

To get a small `RepoDeck.exe` you can pin to the taskbar (it needs the .NET 10 or newer desktop runtime):

```powershell
dotnet publish src\RepoDeck -c Release -r win-x64 --self-contained false -o publish
.\publish\RepoDeck.exe
```

To build the same files a release has (self-contained single `RepoDeck.exe`, a zip, and the setup
program when [Inno Setup 6.3 or newer](https://jrsoftware.org/isinfo.php) is installed), use PowerShell 7:

```powershell
.\build\publish.ps1
```

The results are in `artifacts\` (not committed). Without Inno Setup the script skips the setup program
and says so.

Or open `RepoDeck.sln` in Visual Studio 2022 or Rider and press F5.

## Releasing (for the maintainer)

1. Change `<Version>` in `Directory.Build.props` (the only place the version is set) and commit.
2. Tag it: `git tag vX.Y.Z` (the tag must match the version, with a `v` in front).
3. Push the tag: `git push origin vX.Y.Z`.

The **Release** workflow then checks the tag against the version, runs the tests, builds the zip and
the setup program, and creates the GitHub Release with both files and their SHA-256 checksums.
The **CI** workflow builds and tests every push to `main` and every pull request.

## Project layout

```
RepoDeck.sln
src/RepoDeck.Core/           Git calls, parsing, repo list and disk search, GitHub CLI, delete guard, settings, view models
src/RepoDeck/                WPF window and dialogs (thin), styles in Themes/RepoDeck.xaml
src/RepoDeck.Cli/            repodeck-cli: the status, fetch and pull commands for scripts and assistants
tests/RepoDeck.Core.Tests/   xUnit tests; most run real git against temporary repositories
```

## Third-party

- [WPF-UI](https://github.com/lepoco/wpfui) provides the Windows 11 look (MIT licence). It is built into RepoDeck.
- RepoDeck runs [Git for Windows](https://git-scm.com/download/win), which you install yourself. It is not included.

## Licence

RepoDeck is free software under the [MIT licence](LICENSE). Copyright (c) 2026 davor-pixel.

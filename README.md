# Claude Account Switcher

> Switch and concurrently run multiple **Claude Code (CLI)** accounts on Windows — from the system tray.

*[한국어 README](README.ko.md)*

**Claude Account Switcher** lives in the Windows system tray and manages multiple Claude Code (CLI)
login accounts. Each account is kept as an isolated *profile*; switch the active account with one
click, or run several accounts side by side in parallel.

[![Release](https://img.shields.io/github/v/release/akon47/claude-account-switcher-windows?logo=github)](https://github.com/akon47/claude-account-switcher-windows/releases/latest)
[![winget](https://img.shields.io/winget/v/akon47.ClaudeAccountSwitcher?label=winget)](https://github.com/microsoft/winget-pkgs/tree/master/manifests/a/akon47/ClaudeAccountSwitcher)
[![Downloads](https://img.shields.io/github/downloads/akon47/claude-account-switcher-windows/total?color=brightgreen)](https://github.com/akon47/claude-account-switcher-windows/releases)
![.NET](https://img.shields.io/badge/.NET%2010-WPF-512BD4)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

<p align="center">
  <img src="docs/images/main-window.png" alt="Account manager — subscription and API key accounts with plan, remaining limit, status and auto start" width="860">
</p>

## What it does

- **Switch** — make any saved account the active one with a single click. Your usual `claude`
  command then runs as that account.
- **Concurrent** — give each account its own isolated config folder and run different accounts in
  different terminals at the same time, with no conflicts.

## How it works

Claude Code stores its login in `~/.claude/.credentials.json` (OAuth token) and the account info
(email, plan…) in `~/.claude.json` (`oauthAccount`). This app keeps these per profile:

- **Switch** copies the selected profile's `.credentials.json` into `~/.claude/` and patches the
  `oauthAccount` in `~/.claude.json` so `claude /status` shows the right account. (The current
  credentials are backed up first, and the account you switch away from keeps its refreshed token.)
- **Concurrent** launches a new terminal with `CLAUDE_CONFIG_DIR=<profile folder>`, so it never
  touches `~/.claude` and accounts stay isolated.
- **API key accounts** have no credentials file. The key (and optional endpoint / model) is written to the
  `env` block of that profile's `settings.json` (`ANTHROPIC_API_KEY` or `ANTHROPIC_AUTH_TOKEN`,
  `ANTHROPIC_BASE_URL`, `ANTHROPIC_MODEL`), which claude reads on every start. Switching to one puts the same
  values into `~/.claude/settings.json` (the previous file is backed up) and leaves your subscription sign-in in
  place — the key simply takes precedence; switching back to a subscription account removes them again.

Profile data lives in `%APPDATA%\ClaudeAccountSwitcher\` (not committed to the repo).

## Features

- System-tray resident, light and dark themes, custom window chrome (Windows 11 snap layouts and rounded
  corners), per-monitor DPI, single instance (relaunching brings the existing window forward),
  remembered window placement.
- **Light, dark or follow Windows** — the theme follows your Windows setting by default, or pick one in
  **Settings → General**. On Windows 11 (22H2 or later) you can also give windows a subtle or glass background.
- Import the account signed in on this PC, add a new account (isolated login), switch, rename (F2), delete.
  Fewer interruptions: accounts are named from their sign-in automatically, and switching or deleting happens right
  away with an **Undo** button in the toast (a deleted account's folder is kept for 30 days). If this PC's sign-in
  isn't in the list, a banner adds it in one click.
- **Installs Claude Code for you** — no need to set up the CLI first. If `claude` isn't on the PC, adding an
  account (or launching one) offers to install the official native build: it's downloaded with a progress bar,
  verified against the release's SHA-256, installed, and `%USERPROFILE%\.local\bin` is added to your PATH
  (the official installer leaves that step to you on Windows). No administrator rights needed. A banner in the
  main window and a **Claude Code** card in Settings show whether it's installed, its version and location, and
  whether Git for Windows (optional — Claude falls back to PowerShell without it) is available.
- **Open chats as tabs in the app (optional)** — turn on **Settings → New windows → Open as tabs in the app** and
  Claude Code opens as a tab in the app's *chat window* instead of a separate terminal window (drawn by the same
  engine as Windows Terminal). On for new installs; if you were already using the app it stays off (new windows, as before) and the main window offers it once.
  - **Many chats in one window**: each tab can use a different account, and the window splits left/right and top/bottom
    so chats sit side by side. Drag a tab to reorder it, move it to another pane, drop it on a pane's edge to split, or
    drop it outside the window to tear it off (the tab menu and shortcuts do the same).
  - **Status bar**: account, plan, working folder, model, context and remaining limits (5-hour and weekly) show live
    under the terminal, from the values Claude reports. When a limit runs out you can **continue in another account**
    right there.
  - **Chats outlive the app**: close the window, exit the app or update it — Claude keeps working in its tabs. Start
    the app again and the tabs and their layout come back. To end a chat, close its tab.
  - **Tabs return after a restart**: if the PC was shut down or restarted, the tabs you had open are opened again in the
    same place with their conversations resumed (can be turned off).
  - **Mini window**: close the chat window and a small window stays in a corner of the screen, showing which chats are
    working, done or waiting for you. Hover to see every tab, click to open it, drag to move it (can be turned off).
  - **Click a path to open it**: file and folder paths in Claude's answers are clickable. Documents, pictures and source
    files open in their default app; programs and scripts are only shown in Explorer, never run.
  - **Notifications**: you're told whether a tab you aren't looking at has finished or is waiting for a permission
    answer or a question (a dot on the tab, a "Waiting for you" entry in the tray menu, a flashing taskbar button),
    and when an account reaches its limit. Optionally the PC stays awake while Claude works.
  - **Files and pictures**: drop files or folders on a tab to insert their paths, and paste a screenshot straight from
    the clipboard with Ctrl+V.
  - **Tidy tabs**: name a tab with F2, and reopen a closed tab with its conversation with Ctrl+Shift+Z. Show a single
    pane of a split layout (Ctrl+Shift+M) or make panes the same size, pick from the tab list when there are many
    tabs, and choose the font in Settings.
  - **Run the commands Claude gives you**: when an answer says "paste this into PowerShell", **Run command** appears in the
    status bar. Pick one, check it, and it runs in a shell pane below — no selecting, copying and pasting.
  - **Answer permission requests right away**: when a tab you aren't looking at asks for permission, a small window in the
    corner shows exactly what would run, with Allow and Deny.
  - **New tab in a worktree**: opens a separate working folder of the same repository so two chats don't overwrite each
    other's files.
  - Links open with a click, multi-line pastes go in as one block, and Ctrl+C on a selection copies instead of
    interrupting. Ctrl + wheel changes the text size. Run as administrator still opens a separate window.
- **Same setup in every account** — use the CLAUDE.md, skills, agents, commands, rules and MCP servers in `~/.claude` from
  all accounts. Anything an account has of its own is left alone, and turning it off removes only what was added.
- **Account per folder** — assign an account to a folder and you're asked before opening it with another one. **Pick the
  account for me** uses that account, or the one with the most limit left.
- **Limit alerts and history** — when a limit drops below 10% you're told when it refills and which account has room, and
  **Usage history** shows the last 7 or 30 days. Optionally, **when the default account runs out the app makes the
  account with the most room the default** (off by default; you're told and can undo it). The mini window also shows
  chats that have hit their limit and when it refills, and chats working on an account that is almost out.
- **Up to date at launch** — right before opening a new window or resuming a session, the app checks your update
  channel and, if a newer Claude Code is out, runs `claude update` first. The session opens on the latest version
  instead of showing *"update installed — restart to apply"* a moment later. On by default; toggle it (or check
  manually) in **Settings → Claude Code**. Native installs only — npm/winget installs are left to their package manager.
- Launch a profile in a new terminal in a chosen folder. When you finish signing in to a new account, the list
  updates by itself and a toast offers to switch to it.
- **Chat history retention** — Claude Code deletes conversations unused for 30 days by default (`cleanupPeriodDays`).
  **Settings → Chat history** lets you pick 90 days / 180 days / 1 year / keep forever for every account at once, and shows
  how many conversations (and how much disk) are kept. The chat history window marks conversations that will be deleted
  within 7 days (**"Deleted in N d"**), and **Import → Restore from backup** reopens the copies the app kept before replacing them.
- **The current plan and sign-in expiry** — the plan badge shows the server's current plan, not the one saved at sign-in,
  so upgrades and downgrades show up right away. Claude sign-ins have a fixed end date that use doesn't extend; within
  10 days the row shows **"Sign-in ends in N d"** — click it to sign in again (the email is pre-filled).
- **Usage at a glance** — each account shows its remaining 5-hour session limit with a reset
  countdown. When the **weekly limit** is used up it shows **0%** with the time until the weekly
  reset (since a full 5-hour window can't be used while the weekly cap is exhausted). Plans without a
  5-hour limit (verified **Ultra**) show the weekly remainder instead, and the tooltip lists session,
  weekly and per-model limits. Plan badges follow the new names (Pro / Max / **Ultra**).
- **Resume a recent session in one click** — the 🕘 button on an account row (or its right-click menu,
  or the tray menu) lists that account's latest conversations; pick one to resume it under the same
  account. Each row has **Switch · New window ▾ (open straight in one of your 8 recent folders) · 🕘 · ⋯**; the ⋯ /
  right-click menu gathers rename, sign in again, auto start, copy email, open account folder and delete, with
  F5 / F2 / Enter / Delete / Ctrl+N / Ctrl+L / Ctrl+H shortcuts.
- **Keep session alive** (per-account toggle) — the moment an account's 5-hour window resets, the app
  sends a tiny headless message so a fresh window starts right away (no transcript is saved). Runs while the tray app
  is resident. Click the pill in the list to choose **Off**, **Always** (restart around the clock) or a **Schedule**
  (previewed on a 24-hour strip) — pick the reset time
  you want (e.g. *first reset 11:00*) and how many back-to-back windows per day; the app starts the first
  window 5 hours earlier (06:00) and keeps the resets at 11:00 · 16:00 · 21:00 · 02:00, then pauses until
  the next day so the timetable stays the same every day. The list shows the mode and the next planned start.
- **Resume sessions across accounts** — browse any account's past Claude Code conversations and
  continue one under a *different* account (opens a copy, so the original stays put). Going back and
  forth is safe: when you resume a session that the target account already has an older copy of, the
  newer transcript wins (the old copy is backed up); if both copies diverged you're asked which to keep. Search,
  double-click to continue, `/rename` titles, and /rewind history travel with the copy; the latest Claude Code's
  account check is handled for you.
- **Account status line** — when running an account concurrently, claude shows a bottom status line
  with the account email · plan · name · live session %.
- **Re-login without losing the profile** — when a plan or subscription changes (or a token expires),
  **Re-login** re-authenticates in place: the stored credentials are backed up and the isolated window
  opens straight on the sign-in screen. Accounts whose token can no longer be refreshed are shown as
  **"Re-login required"** instead of *Active*, in both the list and the tray menu.
- **API key accounts** — besides subscription sign-ins, add an account that uses an **API key** (plus an optional
  endpoint and model, e.g. a company gateway or a compatible service) from **Add account ▾ → Add with an API key…**.
  It switches, opens in its own window and resumes conversations like any other account, so you can move between a
  subscription and pay-as-you-go usage. The key lives only in that account's `settings.json` (`env`), claude's
  "use this API key?" question is pre-answered, and subscription-only columns (remaining limit, auto start) say what
  applies instead of staying blank.
- **Run options**: choose **PowerShell or cmd**, optionally **run as administrator** (Windows shows a
  UAC prompt each time), and decide whether to pass `--dangerously-skip-permissions` (with an optional
  *don't ask again* that remembers your choice — reset it any time in **Settings**). Applies to
  Explorer right-click launches too.
- Optional Explorer right-click **"Run with Claude"** submenu (per account). On Windows 11, turn on
  **Settings → "Also show in the Windows 11 context menu"** to get it directly in the new menu instead of
  behind *Show more options* (recent Windows 11 builds hide *Show more options* by default, so without this
  you need Shift+right-click or a Windows setting to see it). The new menu only accepts signed app packages,
  so the first time you enable it Windows asks for administrator approval (UAC) once to register the app's
  self-signed certificate. The uninstaller offers to remove that certificate again.
- Start with Windows (autostart).
- **Automatic updates** — checks GitHub Releases at startup and every 6 hours (can be turned off). A new version is
  announced without interrupting you: a banner at the top of the main window (**Update** / **Skip this version**) and a
  tray notification. You can also check by hand from the tray menu or Settings. Updating is hands-off: the installer
  shows only a progress bar (no Next buttons), then restarts the app and tells you which version you're on.
  Updates are **signature-checked**: each release carries a signed manifest, and the app runs an installer only after
  verifying that signature with the public key built into it and matching the file's size and SHA-256. An unsigned or
  altered download is deleted, never run.
  With **Update automatically** on (the default for new installs), new versions are downloaded in the background and
  installed the next time the app starts.
- **14 UI languages**, auto-detected from your Windows display language (English, 한국어, 日本語,
  简体中文, 繁體中文, Español, Français, Deutsch, Português, Русский, Italiano, Türkçe, Tiếng Việt,
  Bahasa Indonesia). Each is a self-describing `Localization/<culture>.json` discovered at runtime —
  adding a language is just dropping in a new JSON file.

## Screenshots

<p align="center">
  <img src="docs/images/chat-window.png" alt="Chat window split into three panes, each tab using a different account" width="860">
</p>

<p align="center">
  <img src="docs/images/mini-window.png" alt="Mini window listing the state of every chat" width="420">
  &nbsp;&nbsp;
  <img src="docs/images/usage-history.png" alt="Usage history — 5-hour and weekly limits over 7 days" width="420">
</p>

<p align="center">
  <img src="docs/images/main-window-light.png" alt="Account manager in the light theme" width="860">
</p>

<p align="center"><sub>Chat window (one account per tab, limits in the status bar) · Mini window · Usage history · Light theme</sub></p>

Right-click any folder in Explorer → **Run with Claude** → pick an account. It opens a terminal
in that folder running `claude` as the chosen account (no switching needed):

![Explorer right-click "Run with Claude" submenu](docs/images/explorer-context-menu.png)

<p align="center">
  <img src="docs/images/tray-menu.png" alt="System-tray menu with quick account switch" height="340">
  &nbsp;&nbsp;
  <img src="docs/images/settings.png" alt="Settings window" height="340">
  &nbsp;&nbsp;
  <img src="docs/images/api-key-account.png" alt="Add an account that uses an API key" height="340">
</p>

<p align="center"><sub>Tray menu (default account, new window, recent conversations) · Settings · Adding an API key account</sub></p>

## Install

### winget

```powershell
winget install akon47.ClaudeAccountSwitcher
```

### Installer

Download `Claude-Account-Switcher-Setup_vX.Y.Z-x64.exe` from the
[Releases](https://github.com/akon47/claude-account-switcher-windows/releases) page and run it.
It's a self-contained, per-user installer (`%LOCALAPPDATA%\Programs`, no admin, ~45 MB).

## Build from source

Requires the **.NET 10 SDK**. NSIS (`makensis`) is needed only to build the installer.

```powershell
dotnet build Claude-Account-Switcher.csproj -c Debug     # build
dotnet run --project Claude-Account-Switcher.csproj      # run (tray)
powershell Installer\build-installer.ps1                 # build installer -> dist\Claude-Account-Switcher-Setup_vX.Y.Z-x64.exe
```

## Releasing (maintainers)

Releases are automated with GitHub Actions:

- **`build`** — compiles on every push / PR to `main`.
- **`bump-version`** (manual) — bumps `<Version>` in the csproj, commits, and pushes a `vX.Y.Z` tag.
- **`release`** — on a `vX.Y.Z` tag, builds the self-contained installer and publishes a GitHub
  Release with `Claude-Account-Switcher-Setup_vX.Y.Z-x64.exe`.
- **`winget`** — on a published release, opens an update PR to `microsoft/winget-pkgs`
  (requires a `WINGET_TOKEN` repo secret; see [`winget/README.md`](winget/README.md)).

To cut a release: run **bump-version** with the new version (or push a `vX.Y.Z` tag yourself).

## Tech

- .NET 10 / WPF (Windows only), MVVM with `Microsoft.Extensions.DependencyInjection` +
  `CommunityToolkit.Mvvm`.
- Self-designed light and dark themes; terminal tabs drawn by the Windows Terminal engine over ConPTY; system-tray via `H.NotifyIcon.Wpf`.

## Security note

Claude Code itself stores `.credentials.json` in plaintext on Windows. This app keeps per-account
credentials at the same level, under your user profile folder (`%APPDATA%`). API keys you add are kept
the same way, in that account's `settings.json`. DPAPI-based encryption at rest is on the roadmap.

## Disclaimer

This is an **unofficial, independent** tool and is **not affiliated with, endorsed by, or sponsored
by Anthropic**. "Claude" and "Claude Code" are trademarks of their respective owners.

The app only manages accounts **you legitimately own**, on your own machine, by copying local
credential files and setting environment variables — it does not bypass authentication or any
technical protection. You are responsible for using it in compliance with the terms of service and
usage policies of any account you add (including limits on account sharing and on circumventing
rate/usage limits). Use at your own risk; provided "as is" without warranty (see [MIT](LICENSE)).

## License

[MIT](LICENSE)

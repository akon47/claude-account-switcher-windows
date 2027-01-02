<p align="center"><img src="Resources/app.png" width="84" alt="Claude Account Switcher"></p>

<h1 align="center">Claude Account Switcher</h1>

<p align="center">
  <b>All your Claude Code accounts and chats in one Windows app.</b><br>
  Keep work and personal accounts apart, run chats side by side as tabs,<br>
  and see at a glance which one is waiting for you.
</p>

<p align="center">
  <a href="https://github.com/akon47/claude-account-switcher-windows/releases/latest"><img src="https://img.shields.io/github/v/release/akon47/claude-account-switcher-windows?logo=github" alt="Release"></a>
  <a href="https://github.com/microsoft/winget-pkgs/tree/master/manifests/a/akon47/ClaudeAccountSwitcher"><img src="https://img.shields.io/winget/v/akon47.ClaudeAccountSwitcher?label=winget" alt="winget"></a>
  <a href="https://github.com/akon47/claude-account-switcher-windows/releases"><img src="https://img.shields.io/github/downloads/akon47/claude-account-switcher-windows/total?color=brightgreen" alt="Downloads"></a>
  <img src="https://img.shields.io/badge/Windows-11-0078D4" alt="Windows 11">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-green.svg" alt="License: MIT"></a>
</p>

<p align="center">
  <a href="README.ko.md">한국어</a> ·
  <a href="#install">Install</a> ·
  <a href="#highlights">Highlights</a> ·
  <a href="#all-features">All features</a> ·
  <a href="#how-it-works">How it works</a> ·
  <a href="#faq">FAQ</a>
</p>

<p align="center">
  <img src="docs/images/chat-demo.gif" alt="Three chats in one window, each tab using a different account: a question is typed into each pane and the answers stream in side by side" width="880">
</p>

<p align="center"><sub>Three chats, three accounts, one window — model, context and remaining limits in the status bar.</sub></p>

## Install

```powershell
winget install akon47.ClaudeAccountSwitcher
```

Or download the installer from the [latest release](https://github.com/akon47/claude-account-switcher-windows/releases/latest) and run it.

- **Windows 11, x64** (built to run on Windows 10 too, but not tested there). Installs for the current user — no administrator rights, nothing else to install (about 45 MB).
- **No Claude Code yet?** The app offers to install the official build the first time you add an account.
- **Keeps itself up to date**, and runs an update only after checking its signature.

> [!NOTE]
> **Windows may warn you about the installer.** It isn't code-signed yet, so SmartScreen can show *"Windows protected
> your PC"*, and your browser may flag the download. If you downloaded it from this repository's
> [Releases page](https://github.com/akon47/claude-account-switcher-windows/releases) and want to continue, click
> **More info → Run anyway**. PCs with **Smart App Control** turned on may block it with no way to continue.
>
> To check the file first, run `Get-FileHash <installer>` in PowerShell and compare the result with the `sha256`
> value in that release's `update.json`.

**First run:** open the app from the system tray → **Add account** (sign in, or import the sign-in already on
this PC) → **New window**. Add the next account the same way; each one keeps its own sign-in, chat history and settings.

## Highlights

### Chats as tabs

Claude Code opens as a tab in the app's chat window, drawn by the same engine as Windows Terminal.

- **One account per tab.** Split the window left/right and top/bottom, drag tabs between panes, or tear one off into its own window.
- **Chats outlive the app.** Close the window, quit or update the app, and they keep running. After a PC restart, the tabs reopen and resume their conversations the next time the app starts.
- **Less copy and paste.** Paths in Claude's answers open with a click, screenshots paste with Ctrl+V, and commands Claude suggests run in a shell pane after you confirm them.
- **A live status bar** shows the account, folder, model, context and remaining limits for the tab you're in.

<table>
<tr>
<td width="55%"><img src="docs/images/work-panel.png" alt="Work panel next to a chat: changed files, the diff of the fix, and a commit box"></td>
<td>
<h3>Several tasks at once, no IDE</h3>
Describe a job and Claude starts on it in its own git worktree. See who is working and who needs an answer, review the diff, send line notes back to Claude, then commit, push and merge — all from the tool rail on the right.
</td>
</tr>
<tr>
<td><img src="docs/images/main-window.png" alt="Account list with plan, remaining limit, status and auto start for each account"></td>
<td>
<h3>Every account in one list</h3>
Plan, remaining limit, sign-in state and expiry for each account, side by side. Make any account the default with one click — your usual <code>claude</code> command follows it — or open an account in its own isolated session without switching at all.
</td>
</tr>
<tr>
<td><img src="docs/images/mini-window.gif" alt="Mini window: working, waiting for permission, the list of every chat, finished"></td>
<td>
<h3>Know which chat needs you</h3>
Close the chat window and a small window stays in a corner of the screen: working, done, or waiting for your answer. When a chat asks for permission, a card shows exactly what would run, with <b>Allow</b> and <b>Deny</b> — no hunting for the right tab.
</td>
</tr>
<tr>
<td><img src="docs/images/usage-history.png" alt="Usage history — 5-hour and weekly limits over 7 days"></td>
<td>
<h3>See your limits coming</h3>
The 5-hour and weekly limits of every account with reset countdowns, plus a 7 or 30 day history. You're told before an account runs low and when it refills.
</td>
</tr>
<tr>
<td><img src="docs/images/explorer-context-menu.png" alt="Explorer right-click menu: Run with Claude, with one entry per account"></td>
<td>
<h3>Right-click a folder → Run with Claude</h3>
Pick the account right in Explorer. <b>Off by default</b>: turn on <b>Add 'Run with Claude' to the Explorer right-click menu</b> in Settings, then <b>Also show in the Windows 11 right-click menu</b> to see it without Shift+right-click (Windows asks for administrator approval once). Give a folder its own account and the app asks before opening it with another one.
</td>
</tr>
<tr>
<td align="center"><img src="docs/images/api-key-account.png" alt="Adding an account that uses an API key" width="300"></td>
<td>
<h3>Subscriptions and API keys together</h3>
Next to your subscription sign-ins, add accounts that use an API key — with an optional endpoint and model for a company gateway or a compatible service. They switch, open and resume like any other account.
</td>
</tr>
<tr>
<td><img src="docs/images/main-window-light.png" alt="Account list in the light theme"></td>
<td>
<h3>Feels like part of Windows</h3>
Light, dark or follow the system. Lives in the tray, snaps like a native window, and speaks 14 languages — picked from your Windows display language.
</td>
</tr>
</table>

<p align="center">
  <img src="docs/images/tray-menu.png" alt="System-tray menu: default account, new window, recent conversations" height="330">
  &nbsp;&nbsp;
  <img src="docs/images/settings.png" alt="Settings window" height="330">
</p>

## Safe by design

- **Everything stays on your PC.** No telemetry, no sign-up, no server of ours. The app talks only to Anthropic
  (the same endpoints Claude Code uses, to read your plan and usage and to install Claude Code) and to GitHub (updates).
- **Changes can be undone.** Before switching accounts the app backs up the current sign-in and settings; switching
  and deleting come with **Undo**, and a deleted account's folder is kept for 30 days. Other settings the app adds
  change only their own entries and leave the rest of the file alone.
- **Signed updates.** (This covers updates made by the app; the installer itself [isn't code-signed yet](#install).) Each release carries a signed manifest. The app runs an installer only after verifying that
  signature with the key built into it and matching the file's size and SHA-256.
- **Clicking never runs anything by surprise.** Paths on screen open documents and pictures only — programs and
  scripts are just shown in Explorer — and commands always ask before they run.
- **Open source**, MIT licensed. Read it, build it, change it.

Claude Code itself stores `.credentials.json` in plaintext on Windows. This app keeps per-account credentials at
the same level, under your user profile folder (`%APPDATA%`); API keys you add are kept the same way, in that
account's `settings.json`. DPAPI-based encryption at rest is on the roadmap.

## All features

<details>
<summary><b>Accounts</b></summary>

- Import the account signed in on this PC, add a new account (isolated login), switch, rename (F2), delete.
  Fewer interruptions: accounts are named from their sign-in automatically, and switching or deleting happens right
  away with an **Undo** button in the toast (a deleted account's folder is kept for 30 days). If this PC's sign-in
  isn't in the list, a banner adds it in one click.
- **Re-login without losing the profile** — when a plan or subscription changes (or a token expires),
  **Re-login** opens straight on the sign-in screen. The existing sign-in is replaced only after the new one
  has finished, so stopping halfway loses nothing. Accounts whose token can no longer be refreshed are shown as
  **"Re-login required"** instead of *Active*, in both the list and the tray menu.
- **The current plan and sign-in expiry** — the plan badge shows the server's current plan, not the one saved at sign-in,
  so upgrades and downgrades show up right away. Claude sign-ins have a fixed end date that use doesn't extend; within
  10 days the row shows **"Sign-in ends in N d"** — click it to sign in again (the email is pre-filled).
- **Usage at a glance** — each account shows its remaining 5-hour session limit with a reset
  countdown. When the **weekly limit** is used up it shows **0%** with the time until the weekly
  reset (since a full 5-hour window can't be used while the weekly cap is exhausted). Plans without a
  5-hour limit (verified **Ultra**) show the weekly remainder instead, and the tooltip lists session,
  weekly and per-model limits. Plan badges follow the new names (Pro / Max / **Ultra**).
- **API key accounts** — besides subscription sign-ins, add an account that uses an **API key** (plus an optional
  endpoint and model, e.g. a company gateway or a compatible service) from **Add account ▾ → Add with an API key…**.
  It switches, opens in its own window and resumes conversations like any other account, so you can move between a
  subscription and pay-as-you-go usage. The key lives only in that account's `settings.json` (`env`), claude's
  "use this API key?" question is pre-answered, and subscription-only columns (remaining limit, auto start) say what
  applies instead of staying blank.
- **Same setup in every account** — use the CLAUDE.md, skills, agents, commands, rules and MCP servers in `~/.claude` from
  all accounts. Servers you add with `claude mcp add` reach open tabs too, and one click loads them without a restart. Anything an account has of its own is left alone, and turning it off removes only what was added.
- **Account per folder** — assign an account to a folder and you're asked before opening it with another one. **Pick the
  account for me** uses that account, or the one with the most limit left.

</details>

<details>
<summary><b>Chats as tabs</b></summary>

- **Open chats as tabs in the app** — Claude Code opens as a tab in the app's *chat window* instead of a separate
  terminal window (drawn by the same engine as Windows Terminal). Turn it on or off in **Settings → New windows →
  Open as tabs in the app**. On for new installs; if you were already using the app it stays off (new windows, as before) and the main window offers it once.
  - **Many chats in one window**: each tab can use a different account, and the window splits left/right and top/bottom
    so chats sit side by side. Drag a tab to reorder it, move it to another pane, drop it on a pane's edge to split, or
    drop it outside the window to tear it off (the tab menu and shortcuts do the same).
  - **Full screen**: F11 (or the title bar button) gives the whole screen to your chats. Move the mouse to the top edge and
    the title bar slides down. F1 lists every shortcut, and Ctrl+1–9 jumps straight to a tab.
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
    answer or a question (the tab blinks and stays tinted until you open it, a "Waiting for you" entry in the tray menu, a flashing taskbar button),
    and when an account reaches its limit (and whether it has a `/limit-reset` left). Optionally the PC stays awake while Claude works.
  - **Files and pictures**: drop files or folders on a tab to insert their paths, and paste a screenshot straight from
    the clipboard with Ctrl+V.
  - **Tidy tabs**: name a tab with F2, and reopen a closed tab with its conversation with Ctrl+Shift+Z. Ctrl+Shift+A goes to the next tab waiting for you, and Ctrl+Shift+F
    searches the whole conversation in a tab. Show a single
    pane of a split layout (Ctrl+Shift+M) or make panes the same size, pick from the tab list when there are many
    tabs, and choose the font in Settings.
  - **Run the commands Claude gives you**: when an answer says "paste this into PowerShell", **Run command** appears in the
    status bar. Pick one, check it, and it runs in a shell pane below — no selecting, copying and pasting. It can also run in a new administrator window.
  - **Answer permission requests right away**: when a tab you aren't looking at asks for permission, a small window in the
    corner shows exactly what would run, with Allow and Deny.
  - **New tab in a worktree**: opens a separate working folder of the same repository so two chats don't overwrite each
    other's files.
  - Links open with a click, multi-line pastes go in as one block, and Ctrl+C on a selection copies instead of
    interrupting. Ctrl + wheel changes the text size. Run as administrator still opens a separate window.

</details>

<details>
<summary><b>Chat history</b></summary>

- **Resume a recent session in one click** — the 🕘 button on an account row (or its right-click menu,
  or the tray menu) lists that account's latest conversations; pick one to resume it under the same
  account. Each row has **Switch · New window ▾ (open straight in one of your 8 recent folders) · 🕘 · ⋯**; the ⋯ /
  right-click menu gathers rename, sign in again, auto start, copy email, open account folder and delete, with
  F5 / F2 / Enter / Delete / Ctrl+N / Ctrl+L / Ctrl+H shortcuts.
- **Resume sessions across accounts** — browse any account's past Claude Code conversations and
  continue one under a *different* account (opens a copy, so the original stays put). Going back and
  forth is safe: when you resume a session that the target account already has an older copy of, the
  newer transcript wins (the old copy is backed up); if both copies diverged you're asked which to keep. Search one account or all of them at once,
  double-click to continue, `/rename` titles, and /rewind history travel with the copy; the latest Claude Code's
  account check is handled for you.
- **Chat history retention** — Claude Code deletes conversations unused for 30 days by default (`cleanupPeriodDays`).
  **Settings → Chat history** lets you pick 90 days / 180 days / 1 year / keep forever for every account at once, and shows
  how many conversations (and how much disk) are kept. The chat history window marks conversations that will be deleted
  within 7 days (**"Deleted in N d"**), and **Import → Restore from backup** reopens the copies the app kept before replacing them.

</details>

<details>
<summary><b>Limits and usage</b></summary>

- **Limit alerts and history** — when a limit drops below 10% you're told when it refills and which account has room, and
  **Usage history** shows the last 7 or 30 days. Optionally, **when the default account runs out the app makes the
  account with the most room the default** (off by default; you're told and can undo it). The mini window also shows
  chats that have hit their limit and when it refills, and chats working on an account that is almost out.
- **Keep session alive** (per-account toggle) — the moment an account's 5-hour window resets, the app
  sends a tiny headless message so a fresh window starts right away (no transcript is saved). Runs while the tray app
  is resident. Click the pill in the list to choose **Off**, **Always** (restart around the clock) or a **Schedule**
  (previewed on a 24-hour strip) — pick the reset time
  you want (e.g. *first reset 11:00*) and how many back-to-back windows per day; the app starts the first
  window 5 hours earlier (06:00) and keeps the resets at 11:00 · 16:00 · 21:00 · 02:00, then pauses until
  the next day so the timetable stays the same every day. The list shows the mode and the next planned start.

</details>

<details>
<summary><b>Launching</b></summary>

- Launch a profile in a new terminal in a chosen folder. When you finish signing in to a new account, the list
  updates by itself and a toast offers to switch to it.
- **Run options**: choose **PowerShell or cmd**, optionally **run as administrator** (Windows shows a
  UAC prompt each time), and decide whether to pass `--dangerously-skip-permissions` (with an optional
  *don't ask again* that remembers your choice — reset it any time in **Settings**). Applies to
  Explorer right-click launches too.
- Optional Explorer right-click **"Run with Claude"** submenu (per account, off by default — turn it on in
  **Settings**). On Windows 11, also turn on **"Also show in the Windows 11 right-click menu"** to get it directly in the new menu instead of
  behind *Show more options* (recent Windows 11 builds hide *Show more options* by default, so without this
  you need Shift+right-click or a Windows setting to see it). The new menu only accepts signed app packages,
  so the first time you enable it Windows asks for administrator approval (UAC) once to register the app's
  self-signed certificate. The uninstaller offers to remove that certificate again.
- **Account status line** — when running an account concurrently, claude shows a bottom status line
  with the account email · plan · name · live session %.
- Start with Windows (autostart).

</details>

<details>
<summary><b>Claude Code setup and app updates</b></summary>

- **Installs Claude Code for you** — no need to set up the CLI first. If `claude` isn't on the PC, adding an
  account (or launching one) offers to install the official native build: it's downloaded with a progress bar,
  verified against the release's SHA-256, installed, and `%USERPROFILE%\.local\bin` is added to your PATH
  (the official installer leaves that step to you on Windows). No administrator rights needed. A banner in the
  main window and a **Claude Code** card in Settings show whether it's installed, its version and location, and
  whether Git for Windows (optional — Claude falls back to PowerShell without it) is available.
- **Up to date at launch** — right before opening a new window or resuming a session, the app checks your update
  channel and, if a newer Claude Code is out, runs `claude update` first. The session opens on the latest version
  instead of showing *"update installed — restart to apply"* a moment later. On by default; toggle it (or check
  manually) in **Settings → Claude Code**. Native installs only — npm/winget installs are left to their package manager.
  If Claude Code updates itself while a tab is open, the status bar offers **Claude N installed · Restart**: one click, same conversation.
- **Automatic updates** — checks GitHub Releases at startup and every 6 hours (can be turned off). A new version is
  announced without interrupting you: a banner at the top of the main window (**Later** / **Update**), or a
  tray notification while that window is hidden. You can skip a version in the update window, and check by hand from the tray menu or Settings. Updating is hands-off: the installer
  shows only a progress bar (no Next buttons), then restarts the app and tells you which version you're on.
  Updates are **signature-checked**: each release carries a signed manifest, and the app runs an installer only after
  verifying that signature with the public key built into it and matching the file's size and SHA-256. An unsigned or
  altered download is deleted, never run.
  With **Update automatically** on (the default for new installs), new versions are downloaded in the background and
  installed the next time the app starts.

</details>

<details>
<summary><b>Look and languages</b></summary>

- System-tray resident, light and dark themes, custom window chrome (Windows 11 snap layouts and rounded
  corners), per-monitor DPI, single instance (relaunching brings the existing window forward),
  remembered window placement.
- **Light, dark or follow Windows** — the theme follows your Windows setting by default, or pick one in
  **Settings → General**. On Windows 11 (22H2 or later) you can also give windows a subtle or glass background.
- **14 UI languages**, auto-detected from your Windows display language (English, 한국어, 日本語,
  简体中文, 繁體中文, Español, Français, Deutsch, Português, Русский, Italiano, Türkçe, Tiếng Việt,
  Bahasa Indonesia). Each is a self-describing `Localization/<culture>.json` discovered at runtime —
  adding a language is just dropping in a new JSON file.

</details>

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

## FAQ

**Is this an official Anthropic app?**
No. It's an independent, unofficial tool — see the [disclaimer](#disclaimer).

**Does it change how Claude Code works?**
No. It uses what Claude Code already provides: its sign-in files and the `CLAUDE_CONFIG_DIR` setting. Uninstall the
app and `claude` keeps working with whichever account was the default.

**Do I have to use the tabs?**
No. Turn off **Settings → New windows → Open as tabs in the app** and every chat opens in a regular PowerShell or
cmd window, as before.

**Does it work with Claude Code installed through npm or winget?**
Yes. The app finds `claude` wherever it is installed. Only the "update Claude Code before launch" step is limited
to the native install.

**Can I move a conversation to another PC?**
Yes. Export chats (optionally with the working folder) to a single `.claudesession` file from the chat history
window and import it on the other PC.

## Build from source

Requires the **.NET 10 SDK**. NSIS (`makensis`) is needed only to build the installer.

```powershell
dotnet build Claude-Account-Switcher.csproj -c Debug     # build
dotnet run --project Claude-Account-Switcher.csproj      # run (tray)
powershell Installer\build-installer.ps1                 # build installer -> dist\Claude-Account-Switcher-Setup_vX.Y.Z-x64.exe
```

Contributions are welcome — see [CONTRIBUTING.md](CONTRIBUTING.md). Releases are automated with GitHub Actions:
pushing a `vX.Y.Z` tag builds the installer, signs the update manifest, publishes the release and opens the
winget update PR. Built with .NET 10 / WPF (MVVM), terminal tabs on the Windows Terminal engine over ConPTY.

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

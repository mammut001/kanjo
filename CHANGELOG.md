# Changelog

All notable changes to this project are documented here.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project
uses [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

The iPhone changes in this section are for the iPhone app 0.6.28 (build 11).

### Added

- iPhone: **choose how early a renewal reminder arrives**: 1, 2, 3, 7 or 14 days before, for each subscription. The edit page shows the day of the next notification. Existing reminders stay at 1 day, and free trial reminders still arrive two days and one day before the end.

### Fixed

- iPhone: the label in the corner of the small Today widget is no longer cut short in French.

## [0.6.28] - 2026-12-30

The iPhone changes in this section are in the iPhone app 0.6.27 (build 10), which has its own version number.

### Added

- iPhone: the Subscriptions page now covers **all your subscriptions**, not only AI plans. Video, music, cloud storage, software and other common services are filled in with one tap, and the list can be filtered by category. Each subscription has its own currency; totals are kept per currency and never converted. Billing every 3 or 6 months is supported next to monthly and yearly. A reminder can arrive at 9:00 the day before a renewal; it is on for subscriptions you add, and can be turned on for plans synced from the Mac.
- iPhone: **free trial reminders**. Mark any subscription you add as a free trial and set the day it ends; notifications arrive at 9:00 two days and one day before, in time to cancel. Trials have their own section in the list and count in the total once the first charge is due.

### Changed

- iPhone: **the whole app and the Home Screen widgets have a new look**, the same as the Subscriptions page. Spend is purple, quotas are blue and subscriptions are green. On the Quotas tab each window is a tank whose water level is what is left; it turns yellow, then red, as it runs out. Overview and Quotas are now in a tab bar at the bottom. The yearly recap has a new "Sea" style; the three earlier styles are still there. The small Quota widget shows the tightest window in large type, and the medium and large widgets show their quota windows as tanks too.
- Mac and Windows: **the panel, Settings and the other windows have a new look**, the same as the iPhone app. White cards sit on a light sea-green background (dark green in dark mode), agents show their logo, and spend is purple, quotas blue and what you can clean up green. Colours no longer follow the desktop picture or the system accent colour.
- Mac and Windows: quotas now show **what is left** instead of what is used, as on the iPhone. Each window is a tank whose water level is what is left; it turns yellow, then red, as it runs out.
- iPhone: the Subscriptions page has a new look, with the next renewals first. The subscription value list moved to its own page, linked at the bottom.

## [0.6.27] - 2026-12-28

### Added

- iPhone: **Subscriptions page** (the card next to the yearly recap on Overview). It adds up what your subscriptions cost per month and per year, what is still due this month and when each one renews. Subscriptions the Mac cannot see can be added by hand, monthly or yearly. For synced plans you can set the price you really pay and the renewal day, or leave a plan out of the total. These changes stay on the iPhone. The subscription value list is now at the bottom of this page.
- Windows: a welcome window on the first launch, like on the Mac. It says where the tray icon is, shows the usage already found on the PC, and offers iCloud sync (where the build supports it) and opening at sign-in. Existing users don't see it; it can be opened from Settings > General.
- Windows: **agents that run in WSL can be counted too** (Settings → Data → "Include agents in WSL", or `kanjo config set wsl.enabled true`). Off by default, and the switch is only there when a WSL distribution is installed. A repository inside WSL joins the project with the same Git remote, and work on `/mnt/c/...` joins the project of that Windows folder. A stopped WSL 2 distribution is never started: its usage counted so far stays, and new usage is added once it runs again. Kanjo writes nothing inside WSL, and disk cleaning does not look there. Agents on the default Linux user's default folders are read; Antigravity, MiniMax and desktop apps are not.

### Changed

- Windows: refreshing, opening Settings and scanning the disk are faster. The installed app now ships its command-line tool already compiled, instead of compiling all of it again on every call; on the test machine a refresh with a warm cache went from 1.8 to 0.9 seconds.
- Windows: throwaway folders that tools create for single runs no longer fill the project list and mosaic. They are collected in one collapsed "Temporary" line above the hidden line, and their rows are only built when it is opened. The share image leaves them out too, and folders on network shares and in mixed letter case are recognised the same way.
- Mac: refreshing, opening Settings and scanning the disk start faster. Kanjo's command-line tool is no longer compiled again on every call: the compiled files are kept in `~/Library/Caches/com.lanshuagent.kanjo/pycache`, outside the signed app.
- Claude Code: a session's sub-agent logs are no longer read twice in a full scan, or all again each time the session itself grows. With a running session of 39 MB and 79 sub-agents, a refresh went from about 9.5 to 3 seconds.
- Windows: refreshes that nobody is waiting for no longer compete with the programs in front. The scheduled refresh, disk scans, the cleaning of merged worktrees, the phone snapshot and scheduled publishing and family reports now run the CLI, and the git processes it starts, below normal priority, as the Mac app does with its background quality of service. Refreshes you ask for, and the first one after the app starts, keep normal priority.
- Claude Code: of a large log that is still growing, a refresh reads only what was added. Kanjo keeps where it stopped and goes on from there, after checking that nothing before that point has changed; otherwise it reads the whole log as before. For a running session of 55 MB, that step went from about 1.6 to 0.3 seconds, once a minute while the session runs.
- Windows: while the panel is closed, Kanjo no longer wakes the processor at the refresh rate of the screen. The drawing thread now runs twice a second then, and at full speed as soon as a window opens.
- Windows: the first click on the tray icon opens the panel in about half the time. Kanjo now builds the panel a few seconds after it starts, while nothing else is going on, instead of on the first click. A closed panel is also no longer redrawn with every refresh; it is built from the current numbers when it opens, as before.

### Fixed

- Windows: opening Kanjo while it is already running no longer leaves a panel that stays on top after you click elsewhere. The panel now gets the focus, and if Windows refuses it (for example when a script opened Kanjo), a click outside still closes it. The same applies when the browser returns from the iCloud sign-in.
- Windows: a client that holds Kanjo's single-instance pipe open no longer delays or drops the next request to open the panel.
- Windows: the usage recap window and the panel now fit on small or scaled-up screens. On a 1080p screen at 150% the recap's Copy and Save buttons ended up behind the taskbar. The recap window also opens in the middle of the screen, comes back into view if it no longer fits where it was, and reappears when it was minimized.
- `kanjo usage`: the filter box (`/`) accepts Chinese, Japanese, accented letters and other text outside plain ASCII. Those keys were ignored before.
- Pressing Ctrl+C during `kanjo export` or `kanjo usage --once` now stops quietly with a line break instead of printing a Python traceback, and the command exits with code 130.
- `kanjo usage` written to a file or piped to another command no longer fills it with colour codes. Set `FORCE_COLOR=1` to keep colour, for example with `kanjo usage | less -R`; `NO_COLOR` and `--no-color` still turn colour off.
- `kanjo report-family` no longer sends anything when `KANJO_NO_NETWORK=1` or `no_network = true` is set, as the README says and as the app already did. It says so and exits with an error.
- Disk: merged worktrees can be cleaned again when git's file system monitor (`core.fsmonitor`) is on. Kanjo's own `git status` started a monitor in every worktree it checked, then took that monitor for a program still using the folder. Kanjo no longer starts one, and one that is already running no longer blocks cleaning.
- Disk: one file name that is not UTF-8 in a worktree no longer stops the whole scan.
- Most agents: one log entry or database row with an unexpected value no longer drops the whole session from the totals, and a negative token count is read as 0 instead of lowering the cost.
- Mac: Kanjo no longer fails to read its own data when a shell startup file such as `.zprofile` prints text, or waits until the timeout when one starts a background process.
- A damaged `ledger.json` no longer costs the history of deleted logs. Kanjo used to start over with an empty ledger; now it recovers the sessions it can and keeps the damaged file next to the new one.
- `attribution.toml` on Python 3.9 and 3.10 (the Python that ships with macOS): `exclude` may span several lines, dates need no quotes, and paths with `\\` or non-English names are read correctly. On every version, a UTF-16 file from PowerShell loads, and other encodings give a clear message instead of a crash.
- Windows: the panel works with the keyboard and with a screen reader. Range pills, segmented controls, project rows and plan rows can be reached with Tab and pressed with Enter or Space. Narrator reads each one as a named button and says which range or tab is selected. Pick lists, switches and text fields in Settings and in the recap window are read with their labels. Keyboard focus stays where it was when the page reloads, and a focused project row shows its pin and hide buttons.
- Windows: pointing at a project no longer moves the rows below it down by two pixels.
- Family server: in `token` mode a caller could get around the limit of 10 sign-in attempts per minute by sending a made-up `CF-Connecting-IP` header, and guess the token without limit. Silent connections are now dropped after 30 seconds, and made-up Google key IDs no longer hold up other sign-ins.
- Usage outside any project and in excluded projects is split by agent from the recorded days, not from how long each session was open. The agent rows and subscription multipliers in all three apps, and the terminal's day table, now add up to the total shown above them. Credits of a chosen range are likewise the recorded ones: they could appear next to an agent that was not used in that range.
- iPhone widgets count the same usage as the app: today, yesterday and the recent days now include work outside any project and excluded projects. A background refresh no longer replaces newer widget numbers with an older snapshot from iCloud.
- Quota reset times are read whatever their number of decimals. With macOS's own Python 3.9 a time such as `12:00:00.5Z` was not understood, so that quota went missing.
- TUI: project names with accents, kana marks or Korean letters stored as separate characters, as macOS often does, are shown whole and can be found with the filter. Control characters in a name no longer reach the terminal.
- The parse cache's journals of earlier versions, up to 5 MB each, were left in the cache folder for good. They are now removed together with the old caches.
- `ui/package.sh` no longer asks for a GitHub password from the keychain while downloading Sparkle; cancelling that prompt made the build fail.
- "This week" tokens on the Mac and Windows overview include usage outside any project and excluded projects, like the totals next to it.
- When removing an Antigravity subscription fails halfway, the accounts show their plans again instead of "no plan" until the next launch, and can be removed again (Mac and Windows).
- An idle Mac no longer refreshes every minute because of its own reading: opening an agent's closed SQLite database (OpenCode, Copilot and others) changed a helper file next to it, which the app took for new usage.
- One damaged value in a log no longer stops every export. A prompt cut in the middle of an
  emoji, a date outside any calendar, a token count of 19 digits or text that is not text now
  costs that value, not the whole report.
- Windows: the panel did not open at all on systems whose region writes a decimal comma or its own digits' point, such as German, French, Spanish, Italian, Russian, Brazilian, Turkish or Saudi settings, in every version since 0.5.2. The outline of the settings icon was put together in the region's number format and could not be read back. What the app shows and computes no longer depends on the Windows region; as on the Mac, only the language chosen in Kanjo counts.
- Windows: in the custom date fields, the separators and the first day of the week in the calendar follow the language chosen in Kanjo, not the Windows region.
- Family server: a report with an impossible quota window length no longer makes the dashboard fail to open for everyone.
- Sessions of Qwen Code, Grok, GitHub Copilot and Kimi Code no longer stay incomplete when an export runs while they are being written. These agents keep the billed tokens (Qwen) or the project folder and title (the others) in a second file; one that arrived later was ignored until the session changed again. If that second file is deleted later, what Kanjo already knew from it now survives an update and a log clean.
- Windows: when an error stops Kanjo, it says so and names a file with the details (`%APPDATA%\Kanjo\last-crash.txt`, kept on your computer). Until now the icon just disappeared from the taskbar, or stayed there as an empty shell until the mouse passed over it.
- QwenWork: history stays when a session's log files are deleted but its empty folder is left behind.
- Publishing usage to a website repository accepts a folder written with `~`, and no longer stops when git prints text that is not UTF-8.
- Usage history is complete after an agent deletes its old logs. Responses written while Kanjo was scanning, or while two copies of it ran at once (the app and a terminal), could be missing from the permanent ledger; the numbers were right only as long as the logs existed.
- Disk clean: cleaning sessions by age no longer takes old files out of a session that is still in use (project folder, title, attachments, sub-agent logs), and no longer moves Trae, QwenWork, Kimi Code, Muse Code and OpenClaw logs that were not imported yet. Kimi Code and Muse Code sessions could also be cleaned completely without being imported.
- Mac app: the disk clean confirmation no longer freezes the app when an age-based clean lists thousands of files.
- Windows app: the disk clean confirmation no longer freezes the app when an age-based clean lists thousands of files.
- Settings: a background refresh no longer discards a chosen quota reset day or time before it is applied (Mac and Windows). On the Mac it also no longer scrolls the page back to the subscription it was opened for, or takes the focus out of the subscription form while typing.
- Family usage: changing the start date several times in a row always keeps the last date (Mac and Windows). The writes ran at the same time, so an earlier date could win.
- Showing all sessions of a project with thousands of them no longer freezes the panel for seconds (Mac, Windows and iPhone), and neither does the project list of the usage recap (Mac and Windows). Only the rows in view are created.
- iPhone: a background refresh or a slow widget fetch no longer replaces a newer cached snapshot with an older one, and rearranging agents in Widget layout keeps the position and hidden state of agents that currently have no quota data.
- iPhone widgets: the time left until a quota resets and the "hours ago" label now move on between refreshes instead of standing still for half an hour or longer.
- Windows: "Show in Explorer" opened "This PC" for a project whose path contains a comma and no space. It now shows the folder.
- The daily cost chart labels its cost axis correctly when a project costs only cents a day; it used to show "$0.0" more than once. On Windows the dates now cover the whole chart when it spans more than eleven months.
- iCloud sync (Mac): turning sync off, or turning on "hide project names", while an upload is being prepared now applies to that upload too. It used to go out with the old settings, project names included.
- Prices for model names with extras: `claude-opus-5-6[1m]` was priced as the much dearer Opus 4, and names with a serving prefix (`azure/gpt-6-sol`, `openrouter/anthropic/claude-opus-5.6`) as another model of the family. Both now use the price of the model they name.
- Windows: quotas, model prices and family reports no longer fail with "unable to get local issuer certificate" on a PC that has not met the server's certificate authority before. Windows downloads root certificates only when one of its own programs needs them, and Kanjo's command line could not ask for one. It now lets Windows check the server and tries once more. Certificates that Windows does not trust are refused as before.
- Windows: usage of projects in long paths was partly or completely missing for Claude Code, Grok, Command Code, Pi, Qoder and Qwen Code, because Windows does not list a log folder whose own path passes 260 characters. Grok reaches that with quite short Chinese or Japanese project paths, since each such character takes nine in its folder names. Finding Claude Code's logs also takes about half the time now.
- Windows: after the usage recap window had been opened once, every background refresh drew its whole image again, even with the window closed, which froze the app for about 0.4 seconds each time. A closed window now waits until it is opened again.
- Windows: the disk page counted worktrees and scratch folders too small when they hold paths over 260 characters, as nested node_modules often do, and did not see recent changes in there when deciding whether a worktree is still in use or newer than the chosen age.
- Trae: sessions of newer versions belong to the folder that is open in their window again.
- Windows: usage of Trae, Trae CN, Qoder IDE, QoderWork, MiMo Code and Grok Bot is counted. Kanjo treated them as Mac-only apps and skipped them, but all of them have a Windows version.
- Windows: `kanjo` started from a project folder no longer runs a `git.exe`, `gh.exe` or `zstd.exe` that lies in that folder. Windows looks there before it looks at `PATH`.
- Windows: a path with single backslashes in `attribution.toml` or `attribution.json` now works or says how to write it. `"C:\temp\new"` was read as a path with a tab and a line break and silently matched nothing; `"C:\Users\me"` only reported `Invalid hex value`.
- A session no longer disappears from the totals when its log could not be read for a moment, for example because an antivirus or backup program had it open. The failure was remembered until the log changed again, so a finished session stayed away for good. Sessions already lost this way come back. The same goes for the project, the title or the usage that Grok, Copilot, Kimi Code and Qwen Code keep in a file beside the log. `kanjo disk clean` no longer moves logs that Kanjo has not been able to read.
- A project no longer changes its name, or joins the repository around it, for good when its git config file could not be read for a moment, for example because an antivirus or backup program had it open. Projects already renamed this way are recognized again. A new Git remote is also noticed when the logs contain a deleted worktree of another repository.
- `kanjo disk clean` no longer moves Trae's whole profile (settings, login, chats) when its logs were cleaned before, leaves OpenClaw's logins and databases where they are, and never removes a worktree with new files when git is set to hide untracked files.
- A repository whose folder name looks like a file name, for example `next.js` or `name.github.io`, is recognized by its Git remote like any other. Its sessions could be listed under the folder path instead, or under the repository around it.
- When an API balance server (DeepSeek, OpenRouter, Moonshot) cannot be reached, Kanjo waits for it once every five minutes instead of up to 10 seconds on every refresh.
- When no quota server can be reached, Kanjo waits up to 10 seconds for them once every two minutes instead of on every refresh.
- Refreshes, publishing and family reports no longer stop when the computer's clock was ahead for a while and is then set back.
- Family reports: a token with a line break or another invalid character inside is no longer shown in the error message, and a reply that did not come from a Kanjo server is reported as that. A server address that redirects is an error that names the new address; the report was shown as sent although it was not.
- `kanjo config set` and `kanjo export -o` keep a symlinked file (for example in a dotfiles folder) and update the file it points to.
- Windows: the logs of an agent installed while Kanjo is running are now watched within about half an hour, not only after a restart; on both platforms Kanjo no longer starts watching logs again after the data source was changed.
- Switching Antigravity CLI accounts on a Mac: a login too long for the macOS keychain tool is refused with a message. Before, a cut-off copy could replace the saved or the current login. A keychain that refuses the change now also gives a clear error, and one that cannot be read (locked, or access denied) is no longer taken for an empty one.
- Projects from git remotes: a password with `@` in the remote URL no longer leaves its end in the project id, clones through `ssh.github.com` count as the same project as `github.com`, and a comment after the URL in `.git/config` is ignored. Deleted worktrees that git registered with a relative path keep their project, and a damaged worktree file no longer stops the export.
- A deleted project is no longer counted as part of another one because both have a file with a common name such as `src/index.ts`. A deleted folder now counts as a worktree of a project only when at least half of the files used there exist in it.
- Charts on Mac and iPhone show the day daylight saving time starts in Chile, Egypt, Lebanon and Cuba. That day has no midnight there, so it was left out. Its usage is no longer counted again in the "Today" of the next day, nor in the week after it, and on that day "This week" and "Last week" start on Monday again instead of an hour late.
- Disk: one worktree with an unreadable `.git` file no longer makes the whole disk report fail; only that worktree is kept from being cleaned.
- Reading a Qwen Code log at the moment it was being written could end in the middle of a character and stop the whole report, for every agent; Command Code lost that session. Both now read the finished lines, and an agent whose folders cannot be listed no longer stops the others.
- Agents: input, output and cache tokens and the cache hit rate for a time range are now the range's own numbers. They were estimated from whole sessions, and on iPhone every range showed the all-time cache hit rate.
- Mac: the last active date in the project list is no longer cut short ("aktiv 1…"); longer languages leave out other words instead. Token labels and subagent counts in project details stay whole.
- Mac and iPhone: date fields, and "last reported" and "last published" times in Settings, follow the language chosen in Kanjo instead of the system language. Date fields, the custom range included, keep the day and month order of your region.
- Mac and iPhone: dates under the daily cost chart follow the language chosen in Kanjo, are not repeated when only a few days are shown, and are not cut off.
- Mac: in the project list the agent dots no longer cover the cost or the "path missing" label when a project name is long.
- iPhone: long project names in the overview's cost chart end with "…" instead of being cut off in the middle of a letter.
- iPhone: amounts, tokens and credits in lists, and reset times on the quota page, are no longer cut short ("266,2…", "1,23…") with large text or long names. With accessibility text sizes the amount moves to its own line.
- iPhone widgets: percentages and times are no longer cut short ("8…", "4 T…") when the system text size is large or the language uses longer words.
- `kanjo` stopped with an error when started in a folder with a file named like one of Python's own modules, such as `token.py` or `string.py`, and ran that file. It now only loads its own code. Run `install.sh` again to get the new launcher.
- `kanjo projects` had a column for each of the 30 supported agents and wrapped into an unreadable table. It now lists only the agents that the shown projects used, and project names in Chinese or Japanese no longer push the columns out of line.
- `kanjo export` is about a third faster when there are thousands of sessions and a log has grown, which is what every refresh of the app runs.
- `no_network = true` and `price_refresh = false` in `attribution.toml` also work at the end of the file, below a table such as `[subscriptions.claude]`. They were ignored there without a message, so Kanjo kept using the network.
- Totals of three agents: Copilot CLI output written after a session was resumed is counted right away instead of only after the next clean exit, Hermes helper tasks that ran through two providers are both counted, and Trae credits are no longer counted twice when a session continues after a restart or two windows are open.
- Antigravity: when the desktop app and the command line are signed in to different accounts, the app's quota is shown for the app's account. It replaced the reading of the account used on the command line.
- Settings: changing only the plan or the price of a subscription no longer changes its renewal day (Mac and Windows). An unknown day was saved as the 1st and a detected 29th to 31st as the 28th, which moved the billing cycle and its usage.
- A quota window that has not been used yet shows 0% and "Not used yet" on Mac, Windows, the iPhone overview and in the terminal. It was shown as "Window ended" without a percentage.
- Antigravity: when the price of one account's plan is not known, the subscription shows "—" as its price instead of $0 or a sum without that account, which made the value multiplier too high.
- Disk: the list of files to clean shows its totals and "Other" in the app's language, and on Mac the button for merged worktrees shows "Checking…" while it works.
- Menu bar and Windows tray: "Today" goes back to 0 at midnight. It kept yesterday's amount until new usage arrived.
- iPhone: the year in review counts usage from excluded folders, like the Mac's. It was left out, so the two showed different totals for the same year.
- Mac: VoiceOver reads what the pin, hide, sort, copy-image and dismiss buttons do, instead of the name of their icon.
- Family: a member name that is an email address no longer makes the server refuse every report; the @ is sent as -.
- Family: limiting the family report to some Antigravity accounts no longer lowers the totals published to a website, which cover everything except excluded projects.
- Family dashboard: when the tracking start date is more than two months ago, "All" now says that its month is counted as a whole, and the daily average uses the same days. Reports no longer hold the single days of that month.
- iPhone: the model lists are headed with the range they show when the chosen one is not available in the current data.
- Windows: turning iCloud sync off while it is uploading no longer leaves a red failure under the switched-off setting, and a custom range of one day is written as that day ("Mar 3, 2026") instead of "Mar 3 – Mar 3, 2026".
- iPhone sync: when the small iCloud copy is a mix of uploads from two Macs, the iPhone now uses the CloudKit copy instead of showing an error, and damaged snapshots are recognised by their checksum.
- Quotas: when the Claude API does not answer, an older reading in Claude's own files no longer replaces a newer one, and after switching the Antigravity account the previous account's quota is no longer shown for up to five minutes.
- Terminal view: an open project no longer keeps another range's figures when it has no usage in the chosen range, and the one-line quota meters show Copilot's monthly percentage and use the chosen language.
- Family dashboard: filtering by an agent shows that agent's own tokens and cost per model instead of every agent's total for that model, and a dash when the reports do not say which agent used it.
- Family dashboard: a rejected member name stays in its field, numbers no longer change by one step on the first click, and the setup steps stay when another range is chosen before any member exists.
- Terminal view (`kanjo top`): Esc responds at once instead of after a second, and key combinations it does not know, such as Alt with a letter, no longer quit it.
- A full disk or a data folder that cannot be written now ends a `kanjo` command with one line instead of a Python traceback, which the app also showed.
- Family server: a report with a broken character, such as a cut emoji in a device name, no longer makes the dashboard fail for everyone.
- An index or cache file of Kanjo's own that holds values of the wrong type is rebuilt instead of making every command fail.
- A `weekly_window_hours` in the settings that is far too large, such as one with extra zeros, gives a clear message instead of stopping the report with an error about dates.

### Security

- Windows: text in the logs that looks like a network path (`\\server\share`, or an escape such as `\\u001b`) no longer makes Kanjo contact that host. Only a share that an agent worked in is opened. This also removes a wait of two to three seconds per such path: the first full scan on the test machine went from 59 to 28 seconds.

## [0.6.26] - 2026-12-25

### Changed

- Mac: throwaway folders that tools create for single runs no longer fill the project list and mosaic. They are collected in one collapsed "Temporary" line at the end of the list, and their rows are only built when it is opened. Kanjo recognises them by pattern, not by tool: three or more machine-numbered folders side by side, at least half of them gone, or a deleted folder inside a `worktrees` or `scratch` folder. Their cost stays in the total, pinning one brings it back to the list, and moved or deleted projects with ordinary names stay where they are.

## [0.6.25] - 2026-12-24

### Added

- Mac: **yearly recap image** (chart button in the panel footer). Tokens by type, API-price estimate, top projects, months, busiest day, most used agent and cache hit for a year or any dates, in a dark, light or receipt style. Projects can be left out of every number, and names can be masked.
- Mac: **custom date range**: the calendar button in the panel takes a start and an end day, both included.
- Model prices now follow OpenRouter: its public model list is checked about once a week and used over the prices Kanjo ships, so new models and price changes no longer wait for an update. A price in your own `~/.config/kanjo/pricing_overrides.json` always wins. The shipped prices for Gemini 4 Argon, GPT-6.1 Terra, GPT-5.6 Sol and Qwen3.7 Plus now match OpenRouter. Nothing about your usage is sent; `price_refresh = false` or `KANJO_NO_NETWORK=1` turns it off.
- Windows: **yearly recap** and **custom date range**, as on the Mac. A recap window (from the footer's chart button) has the options on the left and the exact image on the right, with Copy image and Save PNG. The calendar button sets a custom range, with From and To fields under the totals. The recap image renders in dark, light or receipt style. The range picker moves below the title when the names do not fit.
- Windows: **Open Kanjo at login** in Settings → General, as on the Mac. It is off by default. When on, it writes `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\Kanjo` pointing at Velopack's `Update.exe --processStart Kanjo.exe` in the install root, so it keeps working after updates. If Task Manager's Startup tab disables Kanjo, the switch shows off. The row only appears in an installed build; uninstalling removes the entry.
- Claude Code, Codex CLI and Copilot CLI sessions are now found when their data directory is moved with `CLAUDE_CONFIG_DIR`, `CODEX_HOME` or `COPILOT_HOME`. Kanjo reads the moved folder and the default one, so older history is kept, and a session present in both is counted once. `KANJO_*_DIR` overrides still win.

### Changed

- Windows: a cold `kanjo export` that matches project folders against many worktree and remote-hint paths is faster: Windows path comparisons are now cached instead of being recomputed for every table entry on every lookup (about 25% less time on a synthetic dataset of 4,700 session logs; the output is unchanged).

### Fixed

- Windows: a family token saved with `kanjo family-token set` from a piped value no longer keeps the byte-order mark that Windows PowerShell 5.1 adds. With that mark every family report failed with a "latin-1 codec" error; tokens already saved that way work again on the next report.
- Windows: `scripts/install-family-windows.ps1` no longer treats a note printed on stderr by kanjo as a failure. The first report is judged by its result (a failed report now ends the install with a warning instead of "installed successfully"), and an existing family token is recognised again instead of being asked for anew.
- Windows: `kanjo usage --once`, and the snapshot shown when the interactive view is unavailable, no longer prints colour codes as text on a classic console window. The console's ANSI mode is switched on for the snapshot and restored afterwards; where the console cannot do it, the snapshot is plain text.
- Quota: a cached provider reading no longer shows the used percentage of a window whose reset has passed. An ended weekly window rolls to its next reset, and an ended 5-hour window is cleared, the same as live data. The quota cache file itself is unchanged.
- Windows: without the `tzdata` package, a billing cycle or subscription date in a zone other than the machine's no longer uses the machine's current UTC offset. The machine's own zone now follows daylight saving per date; any other zone uses UTC with a warning.
- Windows: pinned and hidden projects are matched without regard to letter case, so they survive the change in how folder projects are spelled.
- Windows: `publish-usage --file` with backslashes no longer pushes a new commit when nothing changed.
- `kanjo usage` now says why it shows a snapshot when the interactive view is not available (stock Python on Windows has no curses).
- Antigravity accounts can now be switched directly from the **Agents** detail card.
- The confirmation for running `agy` sessions now appears inside the card instead of a separate dialog, so it can no longer hide behind the panel.
- After switching the Antigravity account, Kanjo now shows the new account as current right away (before, it kept showing the old one although the switch had worked).
- Windows without the `tzdata` package: `TZ=UTC` or `GMT` is no longer read as the machine's own offset.
- Windows: config files saved with a UTF-8 byte-order mark (for example by PowerShell 5.1) no longer make every command fail with "Unexpected UTF-8 BOM"; `overrides.json`, `attribution.toml`/`.json` and the pricing override file accept it.
- Windows: `kanjo export -o FILE` no longer crashes with a traceback when another program has FILE open; it retries briefly, then prints one line "kanjo: cannot write FILE: ..." and exits with 1. Other saves (ledger, config, balances, device id, network certificates, export caches) also retry a briefly locked file instead of failing.
- Windows: `--lang auto` now follows the Windows display language when `LC_ALL`, `LC_MESSAGES` and `LANG` do not say Chinese, so a Chinese Windows install gets the Chinese interface.
- Codex sessions that Codex Desktop compressed to `rollout-*.jsonl.zst` are now counted, so their usage and cost are no longer missing.
- Codex requests made at the Fast or Ultrafast service tier are now priced at the tier's rate (for example twice the standard rate for `gpt-6.2-sol` Fast, three times for its Ultrafast) and listed as `-fast` or `-ultrafast` models.
- Claude Code requests made in fast mode are now priced at the fast rate (twice the standard rate) and listed as their own model, such as `claude-opus-5-5-fast`.
- Claude Code calls that are never written as messages (web fetch and search on Haiku, context compaction) are now counted, from the running totals in the session log. Web search fees are not included.
- `kanjo disk clean` no longer follows Windows junctions: files behind a junction are neither measured, walked nor moved, so a junction's target outside the cleaned folder is never touched.
- When a `kanjo disk clean` move of a whole folder fails part-way (for example a file in use), the result now lists the items that actually left and their bytes, instead of reporting nothing moved.
- `kanjo disk clean` now refuses the profile and drive roots when they are given under another spelling (an 8.3 short name or a junction), not only by their exact path.
- Windows: when `settings.json` could not be read for a moment (another program had it open), Kanjo no longer saves over it with only the changed setting and wiping the rest; it retries, and merges your change into the file once it can be read again.
- Windows: a setting change is no longer silently dropped when another program briefly holds `settings.json` open; Kanjo retries the save briefly and writes the change on the next successful save.
- Windows: the panel opens in the corner next to the taskbar when the taskbar is at the top (top-right) or on the left (bottom-left), instead of always bottom-right.
- Windows: Copilot quota no longer fails on every refresh; its token is read from `%LOCALAPPDATA%\github-copilot`.
- Windows: an Antigravity port lookup whose `netstat` output is not UTF-8 (for example GBK) no longer aborts the fetch, so the `agy` CLI fallback is reached.
- Antigravity language-server requests to 127.0.0.1 no longer go through `HTTP_PROXY`/`HTTPS_PROXY` or the system proxy. Cross-platform: this applies on macOS too, because the local CSRF-protected call should never leave the machine.
- Antigravity quota read from the `agy` CLI is now saved to the per-account store, and each reading is saved once (before, the CLI reading was never saved and the language-server reading was saved on that path only).
- Windows: the quota cache write retries briefly when another program holds the file open, instead of silently losing that update.
- Config and credential files saved with a UTF-8 byte-order mark are read again: Claude `.credentials.json`, `~/.claude.json`, Codex `auth.json` and the balances config. Cross-platform, so this applies on macOS too.
- A Claude Desktop cache entry with a reset date beyond year 9999 no longer stops the `~/.claude.json` fallback; the entry is skipped. Cross-platform.
- A malformed quota cache (for example `providers` stored as a list) no longer makes plan detection raise; the plan is treated as unknown.
- Windows: `agy` installed as a `.cmd` or `.bat` shim is now found, in its install folder or on PATH. The shim runs with the same fixed arguments, never through a shell.
- Windows: the `netstat` and `zstd` helper processes no longer open a console window, matching the `agy` and `gh` calls.
- Windows: the background refresh timers (fallback refresh, file-event debounce, minimum interval) now measure time with a monotonic clock, so setting the wall clock back no longer stretches a 30-minute fallback to 90 minutes or a 1-minute file-event refresh to 61 minutes. Time spent asleep still counts after resume.
- Windows: when the log watcher reports an error (for example a buffer overflow), Kanjo now refreshes once and rebuilds that folder's watcher, instead of silently dropping it until the next fallback refresh.
- Windows: when a log folder is deleted and later recreated, Kanjo notices within about 10 seconds, rebuilds the watcher and refreshes, instead of waiting for the fallback timer.
- Windows: a CLI command whose child process keeps the output pipe open after the command finished (for example a background process it started) no longer reports empty output as success. Kanjo keeps the output read so far and treats the run as failed, because the output may be cut short.
- Windows: CLI commands started by Kanjo are placed in a job object that ends them when Kanjo is killed or crashes, so they no longer keep running in the background. The Updater and browser sign-in are not affected.
- Windows: a client that connects to the single-instance pipe and does not finish its line no longer blocks later activation requests; the connection is dropped after one second.
- Windows: one folder logged with different letter case (`c:\users\x\notes` and `C:\Users\X\notes`) is now one project, keyed by its on-disk spelling. A deleted folder logged under two casings is also one project. Existing folder projects may get a new id once (their pins and hidden flags in the app were stored under the old spelling), and the attribution cache is rebuilt for this.
- Windows: `\\?\C:\...`, `\\?\UNC\...` and `\\localhost\C$\...` spellings of a folder, and SUBST drive paths, are recognised by the folder rule and by `[overrides]` and `exclude` in the config, the same as the plain path.
- Windows: a scratchpad folder name that matches two sibling folders (for example `dup a` and `dup-a`, which both encode as `dup-a`) is no longer assigned to the first one; the session is left unattributed by that rule instead.
- An empty entry in the config `exclude` list (`""` or only spaces) no longer excludes every session; it is ignored, and existing configs keep loading.
- Windows: OpenCode sessions run inside MiniMax or Mavis are now excluded when their directory uses backslashes (`C:\Users\...\.minimax\...`); before, they were counted twice.
- Pi sessions whose file starts with a UTF-8 byte-order mark keep their session id and working directory, instead of falling back to the file name.
- Pi sessions with a multi-byte character cut off at the end of the file (an interrupted write) are no longer dropped; the complete lines are still counted.
- Copilot CLI sessions whose `workspace.yaml` or `events.jsonl` starts with a byte-order mark keep their working directory, branch and first-message title.
- Session folders whose path contains `[` or `]` (for example `C:\Users\me\data [old]`) are now scanned by every reader; before, they were silently skipped.
- Windows: SQLite databases given as `\\?\C:\...`, `\\?\UNC\server\share\...` or `\\server\share\...` are opened directly through a correct URI, instead of falling back to a temporary copy.

## [0.6.24] - 2026-12-23

### Fixed

- Claude Code workflow sub-agents are now counted (earlier days are filled in while the logs still exist).
- Prices for Claude Opus 5.6, Sonnet 5.6, Sonnet 5.5 and Grok 4.7 now match the public API prices, so earlier costs for these models change.

## [0.6.23] - 2026-12-22

### Added

- iPhone: a step-by-step first start: what Kanjo shows, how to get it on your Mac, waiting for the first sync, and a "Connected" screen when your data arrives. If iCloud is not available on the iPhone, it says so straight away.
- iPhone: a Settings screen behind one gear button, with Kanjo Pro, widget order, your Mac, language, hidden projects and About.
- Mac: a welcome window on first launch with your usage, the iCloud sync switch, a QR code for the iPhone app and "Open Kanjo at login". Existing users do not see it; open it any time from Settings → General.
- Mac: "Open Kanjo at login" in Settings → General.
- iPhone: the app looks for new data each time you return to it, and keeps checking while the setup screen or the sample data is showing, so your Mac's data appears by itself; in sample mode a banner tells you when it has arrived.
- iPhone: a "Send to my Mac" button on the empty setup screen and corrected setup steps pointing to Settings → Sync → "Sync to iCloud".

### Changed

- iPhone: the Overview shows projects right after the total; low quota gets its own card at the top, and Subscription value and Agents moved below the models.
- iPhone: the project treemap is larger, labels more tiles with better contrast, and the "+N" tile opens the projects it groups.
- iPhone: sample data dates, quota windows and billing cycles now shift to the current time when loaded, and Copilot starts with usage left instead of 100% used.
- iPhone: quota percentages consistently show remaining quota and include the label (for example "87% left") across Quotas, Agents, Subscription value and Overview.

### Fixed

- iPhone: "Check now" says when iCloud could not be reached instead of reporting that nothing has synced yet.
- Mac: the footer time no longer advances when a refresh or a disk scan fails.
- iCloud snapshot: a local model that reports its file path as its name is uploaded under the file name only, so no folder or user names leave the Mac.
- iPhone: selecting Today before the Mac's first sync of the day now shows "—" and a waiting-for-update message instead of "$0.00 · No usage", hiding zeroed sections and the share button; project pages follow the same rule.
- iPhone: with large text sizes, quota names, percentages and the download address are no longer cut off.
- iPhone: after switching to another iCloud account, the app and the widgets show that account's snapshot even if it is older.
- Windows: the footer now shows the last successful refresh time instead of the current clock (on main pages and the Disk page); failed refreshes no longer advance it, and `--snapshot` mode keeps using the report time.
- Windows: a failed disk scan shows the error above the last result.
- Windows: the Disk page scrolls again, so long lists and the clean-up bar are reachable.
- Windows: check boxes on the Disk page and in Settings are drawn completely, and the clean-up button's text is centred.

## [0.6.22] - 2026-12-16

### Added

- Windows: copy one agent's usage as an image. Expand an agent and click the image button on its detail card; the picture has the same content as the Mac one (tokens, generation performance, models, where the money went) and leaves out hidden projects.
- Windows: the agent detail card shows generation performance (output speed, median time to first token, sample count) and a Speed column per model, from the report's `perf_by_day`.
- Japanese, German, Spanish and Hindi in the Mac and Windows apps (alongside English, French and Simplified Chinese), including dates, token units and quota rows.
- CLI: GitHub Copilot quota, and Claude's per-model weekly limits (for example the separate Fable weekly window).
- CLI: prepaid balances for DeepSeek, OpenRouter and Moonshot / Kimi as `provider_balances` in the export, read with credentials already on this machine. Keys stay in memory; `KANJO_NO_NETWORK=1` turns the lookups off.
- iPhone: a Usage sheet with quota windows and provider balances synced from the Mac or CLI.
- iPhone: **Kanjo Pro**, a one-time in-app purchase (non-consumable, no subscription; price set in App Store Connect) that unlocks the Home and Lock Screen widgets, Widget order, the usage share card and the 7d / 30d / Last week / Since reset / Billing cycle ranges. Overview (All time, Today), Quotas, drill-downs and Subscription value stay free. Widgets show a locked state that opens the paywall (`kanjo://pro`). Anyone whose first install is a build before 6 is grandfathered and keeps everything free. Sample mode is locked too until the user buys. DEBUG launch arguments `-unlockPro` / `-lockPro` force the state. See `docs/ios-pro.md`.
- iPhone: Japanese, German, Spanish and Hindi (alongside English, French and Simplified Chinese) in the app, the widgets and the widget configuration. The in-app language menu lists all seven; token counts use 万/億/兆 in Japanese and comma decimals with k / Mio. / Mrd. (German) and k / M / MM (Spanish). App Store listing copy for all seven languages is in `ios/APP_STORE.md`.
- iPhone: **Widget order**. A new top-bar button opens a sheet where subscriptions can be dragged into the slot they should take in widgets, or switched off. Usage, Quotas Board and Quota (medium) fill their slots from the top in that order; widgets set to a specific agent still show it.

### Changed

- iPhone Overview: the time range is now a menu (the chip strip clipped "Since reset"), the three entry cards are one grouped card, the Quotas row only appears when quotas run low, the summary is two lines, By model shows 3 rows, and "Not in any project" is one line per bucket and hidden when empty.
- iPhone Quotas tab: each window takes two lines (the reset countdown sits beside the window name).
- iPhone widgets: Quotas Board uses flexible bars with aligned percent and countdown columns; Quota (medium) puts the reset time beside the window name; Usage shows a countdown next to each agent so long names no longer truncate; reset captions use secondary text instead of tertiary.

### Fixed

- iPhone: the sample-data banner, the Quotas Board reset column and the large Quotas Board spacing now fit longer languages (German, Spanish, Hindi, Japanese) without truncation.
- Claude quota could be missing when Claude Desktop's `/usage` response was not among its most recent cache files; the cache scan now looks further.
- iPhone lock screen rectangle widget showed used quota while the ring and Home Screen widgets showed remaining quota; it now shows remaining quota with a gauge.

## [0.6.21] - 2026-12-15

### Changed

- Dropped the Tokei runtime dependency. Quota windows and Codex/Grok/Antigravity plans no longer fall back to `~/.tokei` caches: Kanjo fetches them itself and falls back to its own `~/.local/share/kanjo/quota_cache.json`, reported as `source: "cache"` instead of `"tokei"` (`live` stays for a fresh fetch). Removed the `TOKEI_*` environment aliases, `KANJO_TOKEI_DIR`, and the `tokei_dir` / `directory` parameters of `build_export`, `build_family_report`, `quota_windows` and `subscriptions`.
- DeepSeek Harness sessions are read directly from the harness's own `~/.dsh/sessions/**/*.jsonl.zstd` (multi-frame zstd; uses `zstandard`, Python 3.14's `compression.zstd`, or the `zstd` CLI). The legacy `~/.tokei/cache/dsh-sessions` directory is still read as a fallback when no zstd decoder is available.

### Fixed

- Fast export cache fingerprint now includes Kanjo's own `quota_cache.json`, so refreshed quotas and plans invalidate cached exports instead of serving stale `quota_windows` / `subscriptions`.
- Cached Codex/Grok/Antigravity plans expire after 14 days (per-provider fetch time) instead of staying detected forever.
- Family reports with an account filter keep cached Antigravity quota windows (the email lookup previously only ran for `source: "live"`).
- `kanjo doctor` and `kanjo config get subscriptions.*` populate the quota cache on a fresh install, so Codex/Grok/Antigravity plans are detected before the first export.

## [0.6.20] - 2026-12-13

### Added

- Subscriptions can be deleted for real. `subscriptions.<agent>.plan = "none"` is an explicit tombstone: the agent stays out of `subscriptions` even when a detection source or `attribution.toml` would otherwise produce it. **Remove** writes the tombstone; **Reset** only clears the manual overrides so detection takes over again.
- macOS: **Remove** is now on the displayed subscription row (no need to open the edit form), and each Antigravity account row has its own button that clears just that account's plan.
- Windows: same per-account button and a **Remove** button on the displayed row, matching macOS.
- iPhone: the remaining time ranges (**Last week**, **Since reset**, **Billing cycle**), with a caption listing which agents are counted.
- iPhone: **Not in any project** (unattributed / excluded / parse failed) with a session list per bucket, and the reconciliation row under **All**.
- iPhone: session list on the project detail page, sortable by start time or cost.
- iPhone: pin and hide projects (long-press a project row), with a pinned badge and a collapsible "N hidden" footer.
- iPhone: share button that renders a usage card and opens the system share sheet.
- iPhone: output speed and TTFT now show up in the Agents detail — `perf_by_day` is part of the phone snapshot.

### Fixed

- `kanjo config unset` no longer leaves an empty `subscriptions` object behind in `overrides.json`.
- macOS & Windows: clearing multiple Antigravity account plans via **Remove** now runs sequentially instead of racing on `overrides.json`.
- Windows: prevented the 4-button subscription action row (e.g. French `Supprimer`) and high-anchor renewal hint from clipping at narrow widths, and dimmed disabled per-account clear buttons.

## [0.6.19] - 2026-12-13

### Added

- macOS: split Settings into four tabs (**General**, **Subscriptions**, **Sync**, and **Data**) with a cleaner layout and disclosure sections for advanced CLI options and quota reset schedules.
- macOS: compact menu bar token formatting (e.g. `1.2M`, `124万`) and a new **Show time range in menu bar** toggle so you can hide the time-range suffix for a narrower menu bar footprint.
- Pricing: added official API pricing for OpenAI **GPT-6.3 Astra** (`$8/$40` per 1M tokens up to 272K context, `$16/$60` long-context tier above 272K) so `gpt-6.3-astra` sessions are no longer marked as estimated.

### Fixed

- macOS: prevented the **Agents** summary header from truncating cost, tokens, and credits on narrower widths by wrapping cleanly onto two lines when needed.
- Antigravity accounts: included accounts with configured per-account subscription plans in `antigravity_accounts` exports even when no recent local logs or Keychain login exist, so every account counted toward the monthly total appears in Settings and can be edited or cleared cleanly.

## [0.6.18] - 2026-12-12

### Added

- Windows: dedicated **Agents** view and `Projects | Agents` mode switcher in the panel header, plus **credits** display across Overview, Projects, Models, Buckets, Agents, and Sessions.
- Family dashboard (`family-server`): optional authentication modes (`google`, intranet `token`, or `none`), `python -m family_server init` one-command setup, web `/settings` member & one-time reporting token management with ready-to-copy onboarding commands, empty-state 3-step onboarding card, optional Antigravity mode (`auto` default, `on`, or `off`), non-Antigravity member quotas & subscription plans, full 31-agent brand colors, and interactive Provider/Agent click-to-filter drill-down.
- Family reporting clients (CLI, Linux/Windows installers, macOS & Windows apps): multi-agent scope picker (`All agents`, `All except Antigravity`, `Antigravity only`, and custom checklist across all 31 Kanjo agents), `--agents` flag & `all,-antigravity` exclusion syntax, per-agent model lists in family reports, and direct reporting to private LAN / Tailscale / `.local` HTTP servers (public internet still requires HTTPS).

### Changed

- Windows: Overview now shows the project chart and list above Subscription Value, and tray/menu bar token formatting includes the `tok` unit.
- Family dashboard: redesigned Agent & Provider distribution cards, bottom sections, login, and settings to a unified crisp zinc style.
- Fresh family reporting onboarding (new Mac/Windows toggle-on and Linux/Windows installers) now defaults to `all` agents while preserving existing configs.

### Fixed

- macOS: fixed stale `DayChart` / pinned `HoverCard` content, `SideCardHost` view-update state mutation & stuck unpinned cards, `CLIDataSource` timeout process-tree cleanup & pipe data race, Settings `loadKnownPlans` 31-process storm, clipped Done button on Disk cleanup completion, Sparkle `isChecking` spinner reset, unescaped Antigravity switch fallback, Family scope picker snap-back, `CloudSync` & `LogWatcher` main-thread I/O, Keychain non-destructive token updates, and all remaining Swift compiler warnings.
- Windows: fixed dead expand/collapse toggles on Overview & Project Detail pages, raw `"context.show_in_explorer"` key & Recycle Bin strings, `AppServices` pending-plan race, `HoverLayer` / `PanelView` / `TrayIconFactory` / `PowerMonitor` / `BackgroundRefresh` / `DiskStore` / `ReportStores` leaks and races, tray click-to-dismiss reopen glitch, multi-monitor positioning, live Windows System dark/light theme following, and slide transition animation.
- Family dashboard: fixed vertical single-letter wrapping on long member names in quota tooltips.

## [0.6.17] - 2026-12-10

### Changed

- macOS: in token mode the menu bar shows the number with a `tok` unit (e.g. `23.5B tok · 30d`); with the amount hidden, the icon is a T in a circle.

### Fixed

- Antigravity quota: when Kanjo can't reach Antigravity's local language server (for example when you only use the `agy` CLI), it reads the Gemini weekly and 5-hour windows from `agy /usage`. Thanks @Chengxin-Xu (#122).
- Gemini 4 Neon `-xhigh` sessions are priced as Gemini 4 Neon instead of an estimate. Thanks @Chengxin-Xu (#119).

## [0.6.16] - 2026-12-10

### Added

- Trae and Trae CN are tracked (from their renderer logs; the repo bound to each session).
- Credits: Qoder, WorkBuddy and Trae bill in credits rather than tokens. Kanjo records the credits each message charges and shows them next to the cost wherever there are any: Mac overview, projects, models, Agents view and sessions, and the iPhone overview, projects and agents. Credits are not converted into dollars.
- iPhone: an Agents page with each agent's tokens, cost, credits, subscription multiple and quota, and a detail page with the token mix, models, output speed and where the money went.
- iPhone: a medium "Usage" widget with today's cost, tokens and credits, and quota for up to three agents.

### Changed

- macOS: the overview shows the project chart and list above Subscription Value.

### Fixed

- iPhone Agents detail: usage outside any project is listed, so "where the money went" adds up to the agent's total.
- Model rows no longer show "est." just because a multi-model or unattributed session was split between its models by tokens. "est." again means only that the model's price is unknown (Mac, iPhone, Windows and the terminal).

## [0.6.15] - 2026-12-10

### Added

- Kanjo for iPhone is on the App Store (https://apps.apple.com/app/id6845208563): a read-only companion that shows the usage your Mac syncs through your own iCloud, with Home Screen and Lock Screen widgets for today's cost and your quota.

### Changed

- The phone snapshot carries per-day model usage, so the iPhone's model breakdown follows the selected dates. Update the Mac app to send it.
- Windows: a project's model breakdown follows the selected dates, using the same daily model rows as the Mac.

### Fixed

- Cached reports refresh when a SQLite-based source or its write-ahead log changes.
- Windows: Qwen no longer loops when a log path resolves to a drive root.
- Windows: dates stored as Unix epoch values are read correctly.
- Family server: the dashboard looks up member reports in one batch; redeploy the server to apply this change.

## [0.6.14] - 2026-12-09

### Added

- API-equivalent pricing for MiniMax M4, MiniMax M3.1 Flash, GPT-6.2 Sol and Astra, Claude Fable 5.2, and Gemini 4 Neon and Hydrogen. GPT-6.2 estimates include the standard long-context rates above 272,000 prompt tokens.

### Fixed

- Mac and terminal model breakdowns use logged model usage for the selected dates, including sessions that switch models.

## [0.6.13] - 2026-11-25

### Added

- Antigravity desktop app sessions are labelled "Antigravity App" and agy CLI sessions "agy"; the agent itself is shown as "Antigravity".
- Antigravity desktop app usage is attributed to the Google account signed in to the app. Kanjo records the app's signed-in account as it refreshes, so app usage from before the first record stays under an unknown account.
- Sessions started in a folder that is not a git repository count as a project named after that folder. Home, temporary and tool folders, including the Codex app's per-chat folders, still count as unattributed.
- Family server: the dashboard has time ranges (today, this week, last week, 7 days, 30 days, since reset, billing cycle, all), comparisons with the previous period, a member ranking, model, provider and agent breakdowns, insights and a 62-day heatmap; redeploy the server to apply these changes.
- Family server: a live countdown to the next quota reset.

### Fixed

- Publishing usage to a website repository works while that repository is on another branch or has uncommitted changes, and never touches the checkout.
- Antigravity desktop app usage is no longer attributed to the account of an agy CLI session running at the same time.

## [0.6.12] - 2026-11-22

### Changed

- Mac and Windows: a project's By model table follows the selected range instead of always showing all-time models.
- Qwen: every session in the usage logs is billed, including runtime-only sessions.

### Fixed

- The app could show a data-contract error and stop syncing to iPhone when a provider reported no weekly quota reset.
- Windows: usage days were bucketed with the wrong clock.
- Claude usage of 1% or less is no longer shown as 100%.
- An explicit `TZ` such as `TZ=UTC` sets the report time zone as well as the day buckets.
- An out-of-range weekly reset time in the config is reported as a config error instead of breaking every export.
- Dated OpenAI model names, `gpt-5-codex-mini` and dashed legacy Claude names get the right prices.
- Disk cleanup never moves Claude memory folders or a tool's home folder, and re-imports changed logs before moving them.
- Windows: disk cleanup asks before permanently deleting.
- `kanjo publish-usage` recovers from its own stuck commits and refuses to push commits it did not make.
- Sessions deleted inside an app's database stay in the ledger, and ledger files are readable only by you.
- Caches are refreshed correctly for nested repositories, newly added remotes, rewritten token counts and changed session titles.
- Pi, OMP and Prime fork copies are billed once, and Command Code sessions no longer collide.
- `kanjo usage`: the Days view includes all sessions, project details show models for the selected range, and colours and alignment are fixed on basic terminals.
- Mac: a superseded refresh stops its `kanjo export` process, and a late cache after a failed refresh is still applied.
- Mac: the All range includes every session, and share percentages exclude hidden projects.
- Windows: power events no longer block the interface, and settings write errors are shown.
- Windows: refreshes keep the current page, and the update status no longer flickers.
- iOS: CloudKit errors and day counts are reported correctly.
- iOS: an unknown weekly percent stays unknown.
- Family server: only admins can manage the family.
- Family server: rate limits apply per device, and revoking a merged member's token works.

## [0.6.11] - 2026-11-21

### Added

- Windows: set an Antigravity plan for each account in Settings.
- Windows: the Overview now shows tokens used this week under the total.

### Changed

- Mac and Windows: range changes and summaries are faster on large reports.
- Mac: the app uses less CPU while idle or while the panel is closed.
- `kanjo export` and disk scans run faster, especially with large histories or many worktrees.
- Live quota checks run concurrently and retain the last available results when a provider cannot be reached.
- Mobile snapshots no longer include project paths or repository addresses, and mobile and family reports send only documented quota fields.
- Family server: the dashboard loads faster on large histories, and report validation and token handling are more secure; redeploy the server to apply these changes.
- French wording is more consistent, and `kanjo usage` translates view names and overflow labels.

### Fixed

- Disk cleanup moves only the paths shown in the confirmation preview and rechecks worktrees before removing them.
- Disk cleanup skips scratch directories in use and refuses to follow a symlinked entry root.
- Disk cleanup shows what was moved when a cleanup partly fails and keeps skipped entries selected for retry.
- Windows: age-filtered disk cleanup works in every language, and the Disk page stays responsive during cleanup.
- Windows: opening a session's attribution card works, and clickable rows can be used with the keyboard.
- Windows: hover cards no longer appear after the pointer has left.
- Windows: large token, session and file counts no longer cause reports to fail or display incorrectly.
- Windows: local time zones and daylight saving time are handled correctly, and redirected `kanjo usage` output supports UTF-8.
- Windows: quota reset changes wait for Apply, and Low Power Mode is respected at startup.
- Windows: reports with a UTF-8 byte order mark load, and corrupt settings are preserved for recovery.
- Windows: superseded refreshes stop their background processes, and settings and disk cache saves are more reliable.
- Mac: background refreshes resume after sleep or Low Power Mode, and the Disk page opens for empty directories.
- Mac and Windows: session counts exclude sessions with no usage in the selected range and sessions ending exactly at its start.
- Mac and Windows: detected subscription renewal days from 29 to 31 are preserved when applying settings.
- Mac: subscription edits appear promptly, and Antigravity account plans work with mixed-case email addresses.
- iOS: a failed refresh keeps the current report visible, and project activity follows the report's time zone.
- Mac and iOS: empty or unusual data no longer produces invalid bars or amounts.
- Share images handle many agents, long labels, large numbers and empty ranges without clipping or overlapping.
- Claude Pro is recognised when Claude reports its default subscription tier.
- Model prices recognise more provider and dated names without crossing model tiers or producing negative costs.
- Malformed usage records no longer hide valid messages in the same session, and database paths with special characters are read correctly.
- Attribution exclusions take precedence over equally specific overrides.
- `kanjo usage`: range totals, token breakdowns and subscription values match the apps more closely, including across daylight saving changes.
- `kanjo usage`: project details open the correct row after filtering or sorting and update when the range changes.
- `kanjo usage`: wide characters, terminal resizing while filtering and selection without colour display correctly.
- This week's token count follows the report time when viewing an older report.
- Live quota parsing handles malformed responses and reset times more reliably, and expired windows no longer show stale percentages.

## [0.6.10] - 2026-11-19

### Added

- Windows: copy your usage as a share image from the photo button in the panel footer — the same wide card as on the Mac (total, project mosaic, agents with tokens, cost and value multiplier, input/output/cache totals), ready to paste into chats, documents or posts.

### Changed

- Windows: tidier overview. Long subscription names no longer run under the amount (the monthly price moves to the second line), amounts and multipliers line up in columns, all range pills fit in English and Chinese (longer languages scroll), the summary under the total breaks cleanly, project rows show when each project was last active, and the agent legend never cuts off names.

### Fixed

- Grok CLI sessions now show their real start time instead of starting and ending at the same moment.

## [0.6.9] - 2026-11-18

### Added

- Copy your usage as an image: the photo button in the panel footer puts a wide share card for the current range on the clipboard — the Kanjo icon, total cost, your projects as a mosaic, each agent with tokens, cost and value multiplier, and input/output/cache totals (hidden projects are left out). The button in each agent's detail card copies that card as an image. Inspired by the share images in Tokei.

## [0.6.8] - 2026-11-18

### Added

- Disk page finds git worktrees inside Claude Code scratch folders and `.claude/worktrees`, and tells you which ones are already merged into the main branch (also squash merges). One button cleans the merged, unchanged, idle ones (`git worktree remove`; branches and commits are kept), or turn on "Auto-clean merged worktrees" to do it after each disk scan. `kanjo disk clean --merged-worktrees` does the same from the terminal.
- Claude Code scratch space is listed per session, so an idle session can be cleaned while another one is active.

### Fixed

- Antigravity per-account plan pickers in Settings apply instantly: the picker and the plan total update right away, changes are saved in the background one at a time (quick changes to several accounts no longer overwrite each other in overrides.json), and the numbers refresh quietly afterwards. Choosing "None" for an account now sticks.

## [0.6.7] - 2026-11-18

### Changed

- The menu-bar panel opens instantly after a background refresh: the numbers for the selected range are worked out in the background when new usage arrives, so clicking the icon only shows them (it used to take 3–4 seconds with a lot of history).

### Fixed

- The Overview "this week" line under the total follows the app language instead of always showing Chinese.

## [0.6.6] - 2026-11-18

### Changed

- Opening the menu-bar panel never waits for a refresh: Kanjo refreshes in the background when there is new usage, at an interval you pick in Settings (30 seconds, 1 minute, 5 minutes or 10 minutes; default 1 minute), and puts it off while the Mac is busy (hot, heavily loaded or in Low Power Mode). Background refreshes no longer show "Refreshing…".
- `kanjo export` no longer re-checks every non-repo path at once every 10 minutes; those checks are now spread out, so no single export takes several seconds longer.

## [0.6.5] - 2026-11-18

### Added

- The Overview shows tokens used this week (since Monday) under the total; rows get a subtler hover and press animation.
- Antigravity: per-account usage per day, per-account plans (`kanjo config set antigravity_accounts.<email>.plan …`) and last-seen quota per account.
- Antigravity agent card shows each Google account's share of the range, also in `kanjo usage`; Settings lets you set a plan per Antigravity account; the quota card shows each account's last-seen quota.
- `kanjo usage` Agents view shows output speed and TTFT, and Enter opens an agent detail pane (token breakdown, models, where the money went).
- Agent view in the menu-bar panel (toggle in the header): one row per agent with tokens, cost, quota tick bars; hover or click for token breakdown, output speed, TTFT, models and where the money went.
- `kanjo export` now includes per-day output speed and time-to-first-token per agent and model (`perf_by_day`) for Claude Code, Codex, Antigravity and Grok CLI sessions.

### Changed

- Kanjo refreshes in the background every few minutes while agents are busy, so opening the panel shows up-to-date numbers without waiting.
- The Mac app shows your last results immediately after launch and refreshes them in the background.
- `kanjo usage` opens instantly with the last saved results and refreshes them in the background.
- The menu-bar panel is dark by default; use Settings > General > Appearance to switch to light or follow the system.
- The Mac app now updates a terminal `kanjo` installed with `install.sh` to its own version when it starts, so `kanjo usage` and other new commands are there after an app update.
- Detail cards (Agent view details and the quota card) open beside the menu-bar panel instead of covering the list.

### Fixed

- `kanjo usage` no longer uses a full CPU core while idle and stays responsive during background refreshes.
- Grok usage now also comes from `updates.jsonl` (`turn_completed` records), so Grok sessions that never wrote `usage.json` (newer Grok CLI builds, and most sessions from August–September 2026) and turns that `usage.json` left out are counted. Turns already in `usage.json` are counted exactly as before.
- The dark panel is solid instead of see-through Liquid Glass, so it no longer looks grey over a light desktop and the treemap keeps its full colours.

## [0.6.4] - 2026-11-17

### Changed

- Kanjo refreshes at most every 10 minutes while the menu panel is closed (immediately when you open it), and iCloud sync reuses the export that just ran instead of running a second one — much less CPU while agents are busy.

### Added

- Antigravity account switch can quit running agy sessions first (they would otherwise write their old login back within about an hour); the Mac app asks before quitting them (`agy-account switch EMAIL --quit-running`).
- **Family server: merge two members.** A member can now have several tokens, and
  `python -m family_server member merge --from NAME --into NAME` moves one member's tokens and past
  reports onto another, so one person's computers count together without re-entering tokens.
  `member tokens --member NAME` lists a member's tokens.

## [0.6.3] - 2026-11-16

### Added

- **One family member, several computers.** Family reports now carry a device identity (a hash of the
  machine id and OS user, never the raw values; name defaults to the computer name, override with
  `--device-name`). A family server from this release keeps each computer's latest report and shows the
  member's total across all of them, with a per-computer list. Before, two computers using the same token
  overwrote each other.

## [0.6.2] - 2026-11-15

### Fixed

- **Family usage reporting failed with a certificate error on some Macs.** When the `python3` Kanjo runs
  with has no certificate bundle (e.g. a python.org install before "Install Certificates.command"),
  reporting and live quota checks failed with `CERTIFICATE_VERIFY_FAILED`. Kanjo now also trusts the
  macOS system root certificates. Certificates are still verified.

## [0.6.1] - 2026-11-14

### Fixed

- **Antigravity account switching works while agy is running.** Kanjo now tells which account is in the
  Antigravity CLI login from the CLI's login and token-refresh log lines, so each account you sign in
  with is saved and can be switched to. Before, nothing was ever saved while an agy session was open.
- **Switch warning.** Running agy sessions write their own login back at their next token refresh. After a
  switch, the app and `kanjo usage` say how many agy sessions are running and that they need restarting.
- **No more phantom Antigravity accounts.** Two log lines written on top of each other no longer produce a
  bogus second account (e.g. `name@gmail.ci`).
- **Antigravity quota labels.** The Claude/GPT weekly and 5-hour windows are labelled "Claude/GPT ·
  Weekly / 5-hour" instead of repeating "Weekly Limit Remaining" next to the Gemini rows.
- **`kanjo usage` look.** The project detail pane has a solid background, dark agent colours (Command Code
  and a few others) are lighter on dark terminals, and meter labels are no longer cut off.
- **Windows CI.** The TUI tests no longer fail to import on Windows, which has no `curses`.

## [0.6.0] - 2026-11-13

### Added

- **`kanjo usage` (alias `kanjo top`): an htop-style terminal view.** For Linux servers over SSH and any
  terminal: totals and agent share bar, quota meters per subscription (weekly, 5-hour and extra windows,
  yellow from 80 %, red from 95 %), and a scrollable table with Projects (agent dots, 8-week heat strip),
  Models, Agents, Days and Antigravity Accounts views. Enter opens a project's detail pane; `/` filters,
  `s` sorts, `1`–`6` switch the time range, `?` shows help. Refreshes in the background every 60 s
  (`--interval`). English and Chinese (`--lang`, follows the app language or `LANG`; Chinese uses 万/亿).
  `--once`, or piping the output, prints a single snapshot; on Windows it always prints a snapshot.
  Pure Python, no dependencies. Mouse works like htop: click a range tab, an F-key, a row (click again to
  open it) or a column header to sort; the wheel scrolls; `--no-mouse` keeps normal text selection.
- **Antigravity accounts.** Kanjo works out which Google account each Antigravity CLI message was sent
  from (from the CLI's launch logs) and lists every account with its usage this quota week: in the Mac app
  (click the Antigravity row of the Subscription value card), in `kanjo usage` (Accounts view) and with
  `kanjo accounts`. Usage the desktop app made stays "unattributed".
- **Switch the Antigravity CLI account in one click (macOS).** Each account you have signed in with once is
  saved in your Keychain; the Mac app's Switch button, Enter in `kanjo usage`'s Accounts view, or
  `kanjo agy-account switch EMAIL` puts it back. The login is passed to `security` on stdin and never
  printed; a login Kanjo has not saved yet is never overwritten. Running agy sessions keep their account
  until restarted.
- **Family report: choose accounts.** `family.accounts` in `attribution.toml` or
  `kanjo report-family --account EMAIL` reports only those Antigravity accounts. Emails are never sent.
- **Family usage reporting on Linux.** `scripts/install-family-linux.sh` installs the reporter without root,
  asks for the server, token (hidden input, stored with mode 600) and label, reports every 30 minutes
  through cron or a systemd user timer and sends a first report. `--uninstall` removes everything.

Updating:
- **Mac:** use in-app update (menu-bar panel or Settings → Check for Updates…), or `brew upgrade --cask kanjo`.
- **Windows:** the installed app updates itself.

## [0.5.4] - 2026-11-12

### Fixed

- **Windows: the family token Save button stayed disabled after pasting a token.** The Settings →
  Family usage → Report token prompt worked out whether Save was available once, while the box was still
  empty, so the button kept its disabled look and the click handler kept the empty string it had captured —
  typing or pasting a token never got you any closer to saving it. Save now follows the text box as you type
  (whitespace-only still counts as empty), the token is read at click time, Enter saves and Escape cancels,
  and the same build-time-`enabled` mistake is fixed on **Report now**, which also depends on the server URL
  field. Both buttons switch between the normal accent button and the existing disabled look, so a disabled
  button still reads as unavailable. `StateButton` in the Fluent theme is the shared helper, and a headless
  test drives the whole prompt (open it, type, click, check what the token storage received).

## [0.5.3] - 2026-11-12

### Added

- **In-app updates on macOS (Sparkle).** Kanjo now ships Sparkle 2 in the `Kanjo` executable (only;
  `KanjoCore` stays dependency-free for the iOS app) and checks
  `https://github.com/mammut001/kanjo/releases/latest/download/appcast.xml` once a day. A found update
  appears as a "Kanjo X is available — Update" row at the top of the menu-bar popover, because a scheduled
  check in an `LSUIElement` app otherwise shows its window behind every other app; clicking the row brings
  Sparkle's window forward, and Install installs in place and relaunches. Settings gained an **Updates**
  section (current version, automatic checks, "Check for Updates…", last check time). `package.sh` now
  embeds and signs `Sparkle.framework` inside-out and derives `CFBundleVersion` from the version
  (`0.5.2` → `502`), and `scripts/make-appcast.sh` signs the release zip into `appcast.xml` with
  `sign_update --account kanjo`. The updater only starts from a packaged `.app` whose `Info.plist` has a
  real `SUFeedURL` / `SUPublicEDKey`, so `swift run`, `--snapshot`, `--window` and `--data` are unaffected.
- **Windows: update banner and Check for updates in Settings.** When a release is downloaded, the panel now
  shows a Fluent InfoBar-style banner at the top of every page — "Kanjo X.Y.Z is ready" with a
  **Restart to update** accent button that runs the same `UpdateService.RestartToUpdate` path as the tray menu.
  While downloading it reads "Downloading Kanjo X.Y.Z… NN%" with a progress bar underneath. The ✕ dismisses it
  for the current run only; a relaunch brings it back if the update is still pending. Settings has a new
  **Updates** card below Appearance with the current version, the last check time and a button that follows the
  state: **Check for updates** / *Checking for updates…* / *Downloading… NN%* / **Restart to update**, plus a
  short retryable message on failure. When the app isn't a Velopack install (dev run, portable / unzipped
  folder, `--snapshot` / `--window`) the card shows the version and "Updates are only available in the
  installed version" with the button disabled, and nothing touches the network.
  `UpdateService` now exposes an `UpdateStatus` (Idle / Checking / UpToDate / Downloading(progress) /
  Ready(version) / Failed) driven by a small `UpdateCoordinator` state machine in Core that takes an
  `IUpdateManager`, so concurrent scheduled / manual checks collapse into one and the status is unit-tested
  with a fake manager; download progress comes from Velopack's `DownloadUpdatesAsync` callback. Notifications
  are marshalled to the UI thread like the rest of the app, and the existing 30 s / 6 h schedule and
  auto-apply-on-startup are unchanged. All new strings are localised (en / zh-Hans / fr through
  `WindowsL10n`), and `--snapshot-update ready|downloading|not-installed|…` renders the banner and the
  Updates card in both themes (`update-banner-*-light/dark.png`, `settings-update-*-light/dark.png`).

- **Windows: an Appearance setting.** Settings has a new Appearance card right below Language with
  **Dark** (the new default on Windows), **Light** and **System** (follow Windows). The label and the three
  choices are localised like the rest of the app. The choice is stored in the same settings file as Language
  (`appearance`; a missing value means Dark) and applies live — no restart — by switching
  `Application.RequestedThemeVariant`; **System** maps to `ThemeVariant.Default`. Every palette brush and
  colour token is re-resolved on the switch, including the ones pages read from code (panel background,
  window surface, card and control fills), so nothing keeps a light colour in the dark theme or the other way
  round. The macOS app is unchanged and still follows the system appearance. `--snapshot` still renders both
  themes explicitly (`--snapshot-appearance light|dark`), and there is a new dark Settings snapshot showing
  the card. Four new tests cover the Dark default, the settings round-trip, the System mapping and the live
  theme-variant change.

### Fixed

- **Windows: settings controls no longer look disabled when they are not.** The day and time ComboBoxes in the
  quota-reset rows painted their selected value ("Fri", "16:40") in the disabled grey, so an untouched row read
  as unavailable; the selected text now uses the primary text colour whenever the control is enabled. Apply and
  Reset still look disabled until something changes, which is correct.
- **Windows: the subscription Edit button looks enabled.** It was styled with the disabled foreground even
  though it is always usable (it only opens the local edit form; Apply, Cancel and Remove inside the form are
  what the CLI actually gates). It now uses the normal enabled button style, matching the macOS
  `SubscriptionSettingsRow` rules.
- **Windows: a readable renewal-day stepper.** The renewal day used a bare numeric input whose two arrows were
  drawn as 10px glyphs beside each other. It is now a pair of 30×30 stepper buttons with a solid control surface,
  a 1px stroke and a thickened chevron, with the disabled colours kept for out-of-range values; both themes were
  checked in the regenerated snapshots.

- **Windows: nothing is clipped at the card edge any more.** The page margin and the card padding were adding up
  to a 32px double inset inside a 360px panel, so the regenerated snapshots had content squeezed against the
  right edge. The horizontal rhythm is now 12px page margin + 12px card padding (`Metrics.RowContentWidth`),
  and anything that does not fit moves to its own line instead of overflowing: the "Total cost ⓘ" label sits
  above a horizontally scrollable, single-line range-pill bar (no scrollbar, right-edge fade, so "Cycle" is
  never cut mid-word — same on the project page, which no longer wraps the pills onto two lines), overview
  project subtitles truncate before the 8-week heat strip, the `--data` InfoBar wraps its path inside the card,
  and the quota-reset and subscription rows keep their controls on a right-aligned second line. The treemap card
  bleeds to the panel edges so its tiles regain the width they need for labels.
- **Windows: the Settings page scrolls.** Scrollable pages derived from `ScrollViewer` (Settings, Overview,
  project / bucket detail, disk) were styling themselves under their own type name, so Avalonia never applied
  the Fluent `ScrollViewer` control theme: no `ScrollContentPresenter` was created and `Extent` stayed 0, which
  made the wheel, the scrollbar thumb and touch panning do nothing. They now share a `ScrollPage` base that
  restores the base style key. The mouse wheel over a closed ComboBox, a NumericUpDown or a single-line TextBox
  now scrolls the page instead of changing its value (an open ComboBox drop-down still scrolls its own list, and
  a nested scroller still wins until it reaches its edge).

### Changed

- **Windows: Fluent (Windows 11) redesign.** Surfaces, cards, type ramp and every colour token now follow
  WinUI: Mica when the OS has it and a solid `#F3F3F3` / `#202020` fallback otherwise, 8px cards with a 1px
  stroke and 12px padding (4px between cards in a group, 24px between groups), Segoe UI Variable with the
  28 / 20 / 14 / 14 / 12 ramp, sentence-case BodyStrong section headers instead of grey ALL-CAPS, the Windows
  accent colour (`AccentColor1`) for links and the primary button, Fluent ToggleSwitch / ComboBox / SelectorBar
  pills, and an InfoBar for the `--data` warning. Text colours are solid rather than alpha-on-grey: primary
  ≥ 12:1, secondary and captions ≥ 4.5:1, disabled text and strokes ≥ 3:1 against the surface they sit on
  (`ContrastTests` asserts every pair in light and dark). Text on the treemap picks white or near-black per tile.
- **Windows: smoother navigation.** Pages cross-fade with an 8px slide over 150 ms, the tray panel fades and
  slides up over the same 150 ms, hover and press states run at 90 ms, and going back to the overview restores
  its scroll position. All motion is skipped when the system animation setting is off or under `--snapshot`.
  Opening Settings no longer blocks the UI thread on the CLI plan list (it loads in the background), and agents
  without subscription info sit behind a "Show N more" link.

## [0.5.2] - 2026-11-12

### Added

- **Kanjo for Windows.** A native Avalonia app (`windows/`) with the same tray panel, pages, hover cards and background behaviour as the Mac app, sharing the Python CLI and the same JSON contract. Ships as `KanjoApp-win-x64-Setup.exe` / `KanjoApp-win-arm64-Setup.exe`: per-user install in `%LOCALAPPDATA%\KanjoApp` with **no admin rights**, official embeddable Python 3.12.8 and the CLI bundled, so no Python install is needed. Start menu shortcut, no desktop shortcut, automatic updates from GitHub Releases (checked 30 s after launch and every 6 h, applied on the next start; a "Restart to update" tray item appears once a download is ready). Uninstall keeps your data (`%APPDATA%\Kanjo`, `%LOCALAPPDATA%\kanjo`).
- **Windows app CI** (`windows-app` job): `dotnet build -warnaserror` + `dotnet test` on every push, and installer builds for win-x64 / win-arm64 on `v*` tags, uploaded as artifacts and attached to the matching release when it exists.
- **Distinct model count in the public summary.** Each period of `kanjo export --public-summary` now lists every model used (`models_used`), so a website can show how many models you used. `top_models` stays capped at 8.
- **App Store preparation for the iOS app.** Encryption export compliance is declared in the build settings, and `ios/APP_STORE.md` holds the submission checklist, store text, privacy answers and review notes.

### Fixed

- **Publishing retries a failed push.** If a publish committed but the push failed (for example a git credentials problem), the next run reported "unchanged" and the commit stayed on the Mac until the numbers changed. It now pushes the pending commit. The push retry also works when the website repository has other uncommitted changes.

### Changed

- **The CLI runs on Windows.** Agent logs are found in their real Windows locations (`%USERPROFILE%\.claude`, `%USERPROFILE%\.codex`, `%USERPROFILE%\.gemini`, `%APPDATA%\<app>`, `%LOCALAPPDATA%\<app>`); Kanjo's own files live in `%APPDATA%\kanjo` (config) and `%LOCALAPPDATA%\kanjo` (ledger, cache). `kanjo disk` and `disk clean` work on Windows and move files to the **Recycle Bin** (`SHFileOperationW`) instead of `~/.Trash`; the result reports `"trash_dir": "Recycle Bin"`. Claude quota reads the OAuth token from `%USERPROFILE%\.claude\.credentials.json`. A file locked by a running agent is a per-item `move_failed`, not a failed run.
- **Windows CI runs the full CLI suite** (Python 3.9 and 3.12), not just the reporter tests.
- Project attribution compares Windows paths case-insensitively and treats `\` and `/` alike, so session cwds written by Node tools (`c:/users/...`) match repos on disk; `%TEMP%` and `%LOCALAPPDATA%\Temp` count as temporary like `/tmp`.
- Timezones fall back to the current UTC offset when `zoneinfo` has no database (the normal case on Windows without `tzdata`): quota and billing-cycle dates still work, nothing crashes.
- macOS-only agents (Grok Bot, QoderWork, Qoder IDE, MiMo Code) are silently skipped on Windows and listed by `kanjo doctor` / `kanjo paths` instead of erroring.

## [0.5.1] - 2026-11-12

### Added

- **Windows family reporter.** A no-admin PowerShell installer (`install-family-windows.ps1`) sets up the CLI, stores the token in Credential Manager and reports every 30 minutes.
- **Homebrew.** `brew install --cask mammut001/kanjo/kanjo`.

### Changed

- **Family usage is self-hosted and opt-in.** No built-in server address: Settings asks whether you join a family (enter its address and token) or host one ([deployment guide](family-server/DEPLOY.md)). Existing members who had reporting on keep their old address. The Windows installer requires `-Server`.

## [0.5.0] - 2026-11-09

### Added

- **Family usage.** Opt-in reporting to a self-hosted family server (`family-server/`): per-member tokens, Keychain-stored token, reports after refreshes (at most every 15 minutes). The server shows a Google-sign-in dashboard (allowlisted emails only) with the Google AI Ultra quota pool (Gemini and Claude/GPT windows), per-member usage per manager-set billing cycle, and who used the pool. Reports default to Antigravity only and never contain project names, paths, titles or emails.
- **Publish usage to a website.** `kanjo export --public-summary` and `kanjo publish-usage`, plus a scheduled "Publish to website" setting.
- **29 agent sources (up from 9).** Pi, QwenWork and the Tokei-parity sources (WorkBuddy, Grok Bot, Qoder, ZCode, Kimi Code, Muse, CodeBuddy, Hermes, OpenClaw, Devin, MiMo Code, Prime Agent, OMP, DeepSeek Harness, …).
- **Subscription accounts.** The subscription hover card shows the detected account email (never sent to iPhone or any server).
- **Pricing.** StepFun Step 5 Preview and Gemini 4 Argon; model variants are merged in summaries.

### Changed

- **Quiet background refresh.** Refreshes follow log changes (FSEvents) instead of a 5-minute timer; the disk report no longer runs after every refresh; incremental export takes about 1.4 s of CPU. Background CPU over 5 minutes dropped from about 55 s to about 3 s.
- **Releases are notarized.** One universal build for Apple silicon and Intel Macs.

### Fixed

- The "Parse failed" row is hidden when nothing failed.

## [0.4.0] - 2026-11-01

### Added

- **First iOS companion app (`ios/`).** View token spend on iPhone powered by the shared `KanjoCore` package. Features full Overview (Total, Treemap Mosaic, Subscription Value, Projects), Project Detail, By Model breakdown, and live iCloud sync via CloudKit private database.
- **Collapsible subscription value card on iOS.** Mirrors macOS behavior on iOS, showing the top 3 subscriptions by default with a "Show N more" / "Show less" toggle button and preserving custom order.
- **Mobile export format (`kanjo export --mobile`).** Adds `--mobile` flag and optional `--hide-project-names` to export compact JSON snapshots tailored for mobile and cloud sync.
- **iCloud account matching code.** Displays a 4-character account verification code in macOS and iOS footers to verify device pairing.

### Fixed & Performance

- **Parse cache bloat and speedup (v4).** Fixed a session aliasing bug where multi-file rollouts (e.g. Codex) compounded `tool_paths` and `cwd_counts` across runs, bloating the parse cache up to 276 MB. Deep-copying sessions on cache load and copy-on-write merging reduced warm export times by ~3.3x and shrunk cache size by 75% to 69 MB.
- **O(depth) path prefix resolution.** Replaced linear $O(|table|)$ scans in `Resolver._lookup_prefix` with parent-component traversal.
- **Model price coverage & normalization.** Added `openai/gpt-6.1-terra` to pricing table; normalized Antigravity variant suffixes (`-low`, `-high`, `-thinking`, `-n`, `-tiered`, etc.) and Grok build suffixes (`-build`, `-build-fast`); added agent fallback defaults for `grok`, `qwen`, and `commandcode`; resolved `:free` tiers on uncatalogued models to $0 cost.
- **Refreshed README & deterministic sample screenshots.** Updated all screenshots in `docs/screenshots/` generated from test fixtures.

## [0.3.4] - 2026-10-27

### Added

- **Claude Desktop HTTP cache fallback for quota windows.** When Claude Code CLI credentials are absent or expired in Keychain, Kanjo falls back to scanning Claude Desktop's local Chromium HTTP cache (`~/Library/Application Support/Claude/Cache/Cache_Data`, configurable via `KANJO_CLAUDE_CACHE_DIR`) for recent `/usage` responses, parsing active 5-hour and weekly utilization and reset timestamps.
- **Refreshed README and screenshots.** Updated documentation and screenshots (generated strictly from deterministic sample fixtures) covering collapsible subscription cards, Antigravity multi-window quota hover cards, and standalone quota fetching.

## [0.3.3] - 2026-10-27

### Added

- **Independent provider quota fetching.** Kanjo can now fetch live quota windows directly from providers (Antigravity with Gemini 5h/weekly and Claude/GPT extra windows, Codex, Claude, Grok) without relying on Tokei, caching results locally with 5-minute TTL.
- **Quota source label.** Live-fetched quota windows are marked `source: "live"`; Tokei cache stays `"tokei"`.
- **Extra quota windows support.** Support for `extra_windows` in Antigravity's quota card rendering additional quota bars (e.g. Claude/GPT models) in the hover card.

### Fixed

- **Antigravity 2.0 app session discovery.** Antigravity 2.0 writes SQLite logs to `~/.gemini/antigravity/conversations/` in addition to the legacy CLI location `~/.gemini/antigravity-cli/conversations/`. Kanjo now scans both directories by default and deduplicates overlapping conversation IDs by preferring the most recently modified database.
- **Missing subscription hover card localizations.** Added missing localization keys `settings.subscriptions.price` and `overview.cycle_usage` across English, Simplified Chinese, and French, and added an automated source audit test ensuring all `L10n.tr` keys exist in localization catalogs.

## [0.3.2] - 2026-10-27

### Added

- **Collapsible, reorderable Subscription value card.** The card shows 3 rows by default with a
  "Show N more" toggle, and rows can be dragged to choose which 3 stay on top (order is saved).
- **Colored hover cards everywhere**, replacing all system tooltips.
- **Slow first scan hint** in the UI.

### Changed

- **Faster exports.** Faster warm export (repo resolution cache) and faster cold export.

### Fixed

- **Concurrent refresh crash.** `Ledger.save()` and `kanjo export -o` used a fixed `.tmp` file, so two
  simultaneous runs could fail with `FileNotFoundError`; they now use unique temp files.

## [0.3.1] - 2026-10-26

### Added

- **Subscription quota card on hover.** Hovering a row of the Subscription value card shows a quota
  card with the 5-hour and weekly windows (progress bar, percent, relative + absolute reset time;
  expired windows show '—'), from new `quota_windows` fields `weekly_used_percent`,
  `five_hour_used_percent`, and `five_hour_window_hours` read from Tokei caches.
- **Signed DMG and optional notarization.** The DMG is signed with the Developer ID, and
  `ui/package.sh` supports optional notarization via `KANJO_NOTARY_PROFILE` or `--notarize`.
- **Sample fixtures and README screenshots.** Updated sample data and disk fixtures cover all nine
  supported agents, with refreshed light and dark mode screenshots in the README.

### Changed

- **Cleaner session titles.** Session titles strip lead-in system tags, environment instructions,
  work paths, diff snippets, and standalone slash commands, falling back to the next meaningful
  prompt. Codex titles are extracted from the first actual user prompt rather than internal JSON
  payloads or boilerplate.
- **Safer packaging options.** `ui/package.sh` parses `--notarize` flags without mistaking version
  arguments for keychain profile names, strips optional `v` prefixes, and fails early with a clear
  message if notarization is requested without a Developer ID certificate.

### Fixed

- **DST-safe weekly quota resets.** Weekly 168-hour quota windows calculate resets using calendar week
  intervals instead of fixed hourly offsets, keeping the weekly reset at the same local wall-clock
  time across Daylight Saving Time transitions (spring forward and fall back).
- **MiniMax and OpenCode de-duplication safety.** OpenCode session scanning skips the scan if the
  MiniMax database exists but cannot be read to prevent double-counting shared sessions, and MiniMax
  usage parsing generates unique keys even when turn IDs repeat.
- **Case-insensitive localization lookup.** UI bundle lookup normalizes language codes and matches
  `.lproj` directories case-insensitively, resolving missing Chinese (`zh-Hans`) strings on newer
  Xcode and macOS CI runners.

## [0.3.0] - 2026-10-26

### Added

- **Six new agents.** Reads logs from Grok CLI (`~/.grok/sessions`), Qwen Code (`~/.qwen`), Command Code
  (`~/.commandcode/projects`), MiniMax (`~/.minimax/sqlite.db`), OpenCode (`~/.local/share/opencode/opencode.db`),
  and Copilot CLI (`~/.copilot`). MiniMax and OpenCode shared sessions are identified
  and counted only once. Brand colors and a wrapping legend support all nine tools.
- **Subscriptions for all agents.** Grok plans are detected automatically from Tokei's cache
  (`grok_quota_cache.json`), joining Claude and Codex. Built-in list prices for standard plans across
  all nine supported agents. Manage subscriptions directly in Settings or via
  `kanjo config set subscriptions.<agent>.<field>`, with renewal day settings (1–28) and vendor billing
  page links for each service.
- Settings lets you pick a subscription plan from a list of known plans with list prices (or Other… for
  a custom plan).
- **Since reset for every subscription.** Grok's weekly reset is read from Tokei's
  `grok_quota_cache.json`, and any agent can get a manual weekly reset (`'tue 05:00'`) in Settings or
  via `kanjo config set quota_windows.<agent>.weekly_reset`. The `Since reset` and `Billing cycle`
  captions list agents with a window and summarise the rest in one phrase.
- **Localization (Simplified Chinese and French).** Complete UI localization in 简体中文 (`zh-Hans`)
  and Français (`fr`) alongside English, with an in-app language picker in Settings that switches
  immediately without restarting.
- **Localized token units.** Token counts format according to the active language: `k` / `M` / `B` in
  English, plain digits below 10,000, then `万` / `亿` / `万亿` with one decimal (e.g. 1.2万, 258.9亿)
  in Simplified Chinese, and `k` / `M` / `Md` with decimal commas in French.
- **Today time range.** New `Today` segment in the time range picker covering `[today 00:00, now)` in
  the report timezone, with a `· today` menu bar suffix and single-date formatting for one-day ranges.
- **Menu bar tokens mode.** Settings toggle to display either cost (`$`) or total token counts in the
  menu bar, with compact formatting and range suffixes (e.g. `23.5B · 30d`, `235亿 · 30d`).
- **By model breakdown.** Overview panel lists model token usage and API-equivalent cost across all
  projects and buckets for the active time range, sorted by total tokens, with agent dots, estimated
  indicators, and an expand toggle.

### Changed

- **Tidier menu bar label.** Compact amount tiers (< $100 shows cents, $100–$9,999 drops decimals
  with thousand separators, ≥ $10,000 uses compact K/M), time range shown as a middle-dot suffix
  (e.g. `$3,057 · 30d`, omitted for All time), and dropped the redundant dollar icon when an amount or
  token count is shown.
- **Overview header.** The redundant date caption is gone for fixed ranges (Today, 7d, 30d, Last week),
  and the API-equivalent note moved into an ⓘ tooltip next to Total cost.
- **Preview settings isolation (developer).** Preview launches with `--window`, or
  `--defaults-suite <name>` / `KANJO_DEFAULTS_SUITE`, use an isolated settings suite instead of the
  user's settings.

## [0.2.0] - 2026-10-25

### Added

- **Subscription value.** Detects your plan (Claude Max/Pro from `~/.claude.json`, ChatGPT plan
  from Tokei's cache) and shows, per plan, the flat fee next to the API-equivalent usage of the
  current billing cycle and the multiplier between them. Billing cycle dates and "renews in N days"
  on every row; `Billing cycle` time range; per-repo share of each plan's cycle usage.
- **Renewal day you can set.** Renewal days cannot be detected locally, so the app no longer assumes
  the 1st: unknown days use a rolling 30-day window labelled "set renewal day", one click leads to
  the Settings row, an "Open billing page" button opens the vendor's billing page, and
  `kanjo config set subscriptions.<agent>.anchor_day N` stores the day in `~/.config/kanjo/overrides.json`.
- **Permanent ledger.** Every parsed session is kept in `~/.local/share/kanjo/ledger.json`, so
  deleting log files no longer deletes your history. `kanjo ledger` reports counts.
- **Disk.** `kanjo disk` reports how much space each agent's sessions, scratch worktrees, caches
  and memory take, which entries are reclaimable and why others are blocked (not yet imported,
  uncommitted changes, active in the last 24 h). `kanjo disk clean` moves files to the Trash
  (`~/.Trash/kanjo-<timestamp>/`) and removes git worktrees properly. The app's Disk page
  (hard-drive icon in the bottom bar) previews the plan before anything moves. Reports are cached
  for 10 minutes and prefetched in the background, so the page opens instantly.
- Menu bar amount follows the selected time range (`7d $…`, `cyc $…`).

### Changed

- `by_day` entries carry `by_agent` and `by_agent_tokens`; `quota_windows` is read from Tokei's
  cache or set by hand; heat strip cells are split by agent share.
- Nested repositories without a remote fold into the enclosing project.

## [0.1.0] - 2026-10-24

First public release. Before publishing, the project went by the working name `aicost`.

### Added

- **Three agents.** Reads the local logs of Claude Code (`~/.claude/projects`), Codex CLI
  (`~/.codex/sessions`, `~/.codex/archived_sessions`) and Antigravity CLI
  (`~/.gemini/antigravity-cli/conversations`). Nothing is uploaded and conversation text is
  never stored.
- **Per-repo attribution.** Every session is attributed by the files it touched, not where it
  was started. One repo with 80 % of the points takes the whole session, otherwise the cost is
  split. Projects are identified by their git remote, so worktrees and clones merge. Sub-agents
  follow their parent. Unattributed, excluded and unparsable sessions are always shown.
  See `ATTRIBUTION.md`.
- **API-equivalent cost** from Tokei's price table, with family fallback for unknown models
  (marked *estimated*) and a cost note that cannot be hidden.
- **`kanjo` CLI** (Python 3.9+, standard library only): `export` (the JSON in `CONTRACT.md`),
  `projects`, `doctor`. Per-file parse cache, `~/.config/kanjo/attribution.toml` for aliases,
  overrides, excludes and the threshold, and quota windows from the config or Tokei's cache.
- **Kanjo menu bar app** (macOS 13+, SwiftUI, no dependencies):
  - treemap mosaic of projects by cost, colored by each project's dominant agent;
  - 8-week heat strip per project, split by agent share;
  - time range picker: All, 7d, 30d, Last week, Since reset (per-agent quota window);
  - hide and pin projects, with right-click actions (Open in Terminal, Show in Finder, copy
    path or remote);
  - project page with agents, models, daily chart, branches, sessions and locations;
  - Liquid Glass panel and tiles on macOS 26, materials on earlier systems.
- `install.sh` installs the CLI to `~/.local/share/kanjo/cli` with a `~/.local/bin/kanjo`
  launcher; the app finds it there automatically.
- `ui/package.sh` builds an ad-hoc signed `Kanjo.app` and a zip for release.
- GitHub Actions CI for the CLI (Python 3.9 and 3.12) and the app (`swift build`, `swift test`).

[Unreleased]: https://github.com/mammut001/kanjo/compare/v0.3.1...HEAD
[0.3.1]: https://github.com/mammut001/kanjo/compare/v0.3.0...v0.3.1
[0.3.0]: https://github.com/mammut001/kanjo/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/mammut001/kanjo/releases/tag/v0.2.0
[0.1.0]: https://github.com/mammut001/kanjo/releases/tag/v0.1.0

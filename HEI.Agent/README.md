# Heiward

Heiward tends your drives. It looks for likely duplicate photos and videos and, in [game mode](#game-mode), what games leave behind, and in developer mode, stale developer files, and lists them on a local review page. Nothing is deleted until you say so: files you check go to the Recycle Bin, where you can restore them. Once you trust what it suggests, you can let it [clean up by itself](#automatic-cleanup).

A *heiward* (Middle English, "hedge warden") was the village officer who kept the hedges trimmed and the fences sound. The command is `hei`.

Heiward is free software under the GNU AGPL v3 ([License](../README.md#license)). The AI matching finds resized, recompressed, cropped, mirrored and edited copies, and runs on:
- the **NPU**: fast, and it barely uses power, so scans can run every hour. Heiward detects which NPU the PC has and downloads that vendor's runtime:
  - **Qualcomm Hexagon** (Snapdragon X, Windows on Arm): Qualcomm's QNN plugin;
  - **Intel AI Boost** (Core Ultra, Intel/AMD build): Intel's OpenVINO plugin, OpenVINO included;
  - **AMD Ryzen AI** (Intel/AMD build, Windows 11 24H2 or later): AMD's Vitis AI plugin, which Windows ML downloads and keeps updated.

  Intel and AMD support is new: each has run on one PC's NPU so far, a Core Ultra 5 225U's and a Ryzen AI 7 350's. On any other PC, or if the NPU can't run the model, AI matching falls back to the GPU or CPU;
- your **GPU** (any DirectX 12 GPU, through DirectML), if you choose it: scans every 6 hours on AC power, or only when you ask;
- the **CPU**: the same choice as the GPU.

Scheduled scans run in the background:
- Windows' efficiency mode (EcoQoS), on efficient cores at low clocks;
- below-normal priority, on half the cores;
- a hard cap on the processor: a quarter of it, and at most two cores' worth (`backgroundCpuPercent`). Windows holds the scan back once it has used its share, however idle the PC is. Efficiency mode and a low priority alone left an idle PC's processor to the scan;
- very low disk priority, as the search indexer has, so anything else using the drive goes first;
- on a Snapdragon, the NPU at its power-saving clocks: 3.2 ms per picture instead of 2.1, still several times faster than the pictures are read;
- as much as it can on the graphics chip's video decoder, which costs the capped processor a fraction: videos (H.264, HEVC, VP9, AV1) and iPhone photos decode there, several at once.

A scan you start with **Scan now**, and a scheduled one while the review page is open, runs at full speed instead: every core but one, at normal priority, normal disk priority, and the NPU at full clocks. Open the page during a background scan and it speeds up; close it and a scheduled scan steps back. To keep every scan in the background, turn off **Full speed when you're here** in the page's Settings (`"scanSpeed": "background"`).

**The graphics chip's video decoder** reads videos beside the processor at any pace. On a Snapdragon X2 a video costs the processor 15-25 ms there instead of 230-500 ms, and the frames are byte for byte the ones the processor decodes. Under a background scan's cap, 290 phone videos took 22 s instead of 56. At full speed each PC learns as the scan goes how many videos its GPU keeps up with, so a desktop's graphics card takes more than a laptop's.
- **Memory.** Each video on the GPU holds up to half a gigabyte for a 4K one. With **Use more memory to scan faster** on (`moreMemory`, the default), a background scan decodes one video per 4 GB of memory at once, up to 8; off, two.
- **Games.** While a game or another 3D program keeps the graphics chip busy, or anything runs full screen, a scan makes way: it runs in the background with less memory until that's closed, whatever the settings say. `heiward.log` says when.
- **Driver crashes.** If a scan ever stops while the GPU decodes, the next one decodes on the processor from then on and says so in the log; delete `gpu-decoding-off.txt` in the database folder to try the GPU again.
- **More than one graphics card.** A desktop with a graphics card and the processor's graphics, or two cards, uses one for all of this, and for AI matching when that runs on the GPU. The installer asks which one, suggesting the one with the most memory of its own. Settings on the page changes it at any time, except while a scan runs: a scan keeps the card it started on, so the choice waits until it finishes or you stop it. settings.json keeps the card by name (`gpu`). If that card is gone, scans use Windows' default card and the page says so.

What a rescan reads from the disk:
- **Only what changed, as the drive's change journal says.** NTFS records every file created, changed, renamed or deleted, and Heiward reads that record as a normal user. That tells it which folders changed since the last scan.
  - **Changes Heiward ignores:** those in places scans don't look (Windows, programs, app data, code repositories, your exclusions).
  - **Folders where photos and videos may have changed** are listed again, one by one, and compared with the last listing. A document saved in Documents changes nothing.
  - **A drive with nothing new** isn't read at all. When no drive has anything new, a scheduled scan doesn't run: nothing is listed, compared or written, and a sleeping hard disk stays asleep. The log says `scan skipped, nothing new`.
  - **The drive is walked** as before, folder by folder, when the journal can't vouch for the last listing:
    - the first scan;
    - drives without a journal (FAT, exFAT, network drives);
    - a journal made again, or overwritten past the last scan (a PC off for a long time, or a very busy drive);
    - changed settings, or a Heiward that lists differently (a new build alone keeps the listing: only one that changes how drives are listed walks them once);
    - folders added, moved or deleted where scans look;
    - once a week regardless.
  - **A walk** goes one disk at a time per physical disk, so a hard disk never serves two walks at once.
- **No check per file.** The listing says which files exist; the scan doesn't ask the disk again about each one.
- **Only new and changed files' contents.** A file whose size and dates match the scan database isn't opened. One whose dates changed but size didn't gets a 64 KB check, and a moved file is recognised without being read again.
- **Hashes once.** The byte-for-byte check behind "Identical copy" reads a whole file (up to 256 MB). Its hash is kept, and reused while the file keeps its size and date.

`hei scan` shows how each drive was listed in `heiward.log` (`unchanged`, `N folder(s) listed again`, or `walked:` and why). The listing and where the journal was read up to are in `%LOCALAPPDATA%\Heiward\listing`.

## Install

Download `Heiward-<version>-x64.exe` (Intel or AMD) or `Heiward-<version>-arm64.exe` (Arm, such as Snapdragon) from [Releases](https://github.com/Jcollier0120/Heiward/releases) and run it. There's nothing to install first: no .NET, no FFmpeg, no admin rights. Heiward downloads what it needs itself, checks every download against a pinned SHA-256, and runs its first scan, with the review page open in your browser to show its progress. On a PC without an NPU it asks whether the AI should run on the **GPU** or the **CPU**, and whether to scan every 6 hours or only when you ask.

<details>
<summary>Everything the installer sets up</summary>

1. copies itself to `%LOCALAPPDATA%\Programs\Heiward`;
2. downloads FFmpeg, ONNX Runtime and the DINOv2 model, plus the NPU pack for the PC's NPU. Every download is SHA-256 pinned, and AMD's plugin comes from Windows ML;
3. checks for an NPU. Without one, it asks whether the AI should run on the **GPU** or the **CPU**. On every PC it asks how hard scans should work: **in the background** (efficiency mode, slower) or **at full speed**;
4. schedules scans with Task Scheduler (per user):
   - Its tasks are in a folder of each Windows account's own, `\Heiward (<account>)`, named after the account's profile folder, as Castellan names each program's. An update moves the account's tasks there from the names older versions gave them (`\Heiward\Scan`), and only that account's: another account's Heiward keeps its own.
   - With an NPU they run every hour. On battery they step aside in Battery Saver or below 30%.
   - On a GPU or CPU they run every 6 hours on AC power, or never on a schedule if you pick "only when I press Scan now";
5. starts the review page at sign-in; it stays up, scans paused or not. It opens the page in your browser once a day at sign-in, and only when duplicates wait for review (look-alikes wait on the page without calling you to it);
6. adds **Heiward** shortcuts to the Start menu and the desktop (they open the review page in your default browser: a new tab if it's open, a new window if not, starting Heiward if needed), registers the name and icon its notifications show and `heiward:` links (the review page's "Start Heiward"), and adds an entry in Apps & Features so Windows can uninstall it.

</details>

**Already downloaded?** If another copy of Heiward already has FFmpeg and the AI components, the installer copies them instead of downloading: `hei install --reuse-from <that copy's folder>`. It also looks in the folder it was started from, and `hei setup` in the installed copy's. A copy is kept only if it passes the same check as a download, and the NPU pack only if the model then really runs on the NPU.

**Updating:** run the new version's exe; it installs over the old one and scans again. Installing (and uninstalling) stops only the installed copy's scan and page: a `hei.exe` run from anywhere else, such as a USB drive or an unzipped release, carries on. An update first asks the review page to close, so a scan for another PC stops by itself and keeps what it checked, and that PC hears Heiward is being updated here. Then it stops every `hei.exe` still running from the install folder, and waits until each has exited, for at most 30 s; a process its parent's stop took is waited for too. While the old exe is still held (a process ending, the antivirus reading it), the copy is tried again for up to 20 s. If the update fails anyway, the copy that was installed is started again (its page), and `heiward.log` says so: a failed update never leaves Heiward down. If that copy's review page holds the port, it's asked to close so the installed copy's page opens instead; that copy's scans keep running. Each report records the build that made it (its version and commit), because the sets are that build's rules. A report from another build is set aside, even under the same version number: the page shows none of its sets and nothing is cleaned up from them. The next scan finds them again with the new build: the next one due, or Scan now. The same goes for the developer report, and for the Microsoft Store version, which updates by itself. Sets the old report already listed aren't announced as new.

**Opening or reloading the page doesn't scan.** When the page starts (opened, reopened after it exited, or restarted), it starts a scan only if one is due by the schedule: the last scan, finished or stopped, plus the interval between scans (`scanEveryMinutes`, at least 15). Otherwise it shows the last scan's results, and the title bar says when the next scan is due. A scan you stop isn't started again by the next reload. With scans only when you press Scan now (`scanEveryMinutes: 0`), the page never starts one. Paused scans and the Store version's setup start none either.

Unattended: `hei install --yes --device gpu` (add `--on-demand` for no scheduled scans, `--scan-speed background` or `full` for how hard scans work, `--gpu` with a graphics card's number or name on a PC with more than one (without it, the one with the most memory of its own), and `--no-browser` to leave the browser alone: the first scan then starts without a window, and the page opens only when you open it). It asks nothing, and exits with 0 once installed, or with another code and the reason otherwise. Preview every step without changing anything: `hei install --dry-run`.

Heiward does not change your browser's startup pages. Browsers protect those, and changing them is what browser hijackers do. The sign-in step opens a normal tab instead.

## What it decides, and what it leaves to you

Code decides everything shown on the page. No model output is trusted to delete anything.

| On the page | Meaning | Checked for the Recycle Bin? |
|---|---|---|
| Identical copy | Byte-for-byte the same file (SHA-256) | yes |
| Smaller copy / More compressed copy / Saved again | The same picture pixel for pixel (grayscale match ≥ 99.5%), at a lower resolution or more compressed, in the same colours, as sharp, and with the same words in it | yes |
| Looks the same, but its words differ | The same picture by look, but its words read differently: a chat screenshot one message on, a receipt with another total, a caption with another year | no |
| Edited version | The AI sees the same picture with colours, a filter or a flip changed (≥ 97%), or the names say so (`IMG_1.jpg` and `IMG_1_Original.jpg`, `IMG_1-edited.jpg`). Also a black-and-white, warmer or softer (blurred all over) copy: the same picture in gray, in other colours or with less detail | no |
| Edited, cropped, flipped, or a similar shot | Crops, flips, and different shots that look alike. Also animated pictures (GIF, WebP), which are compared by their first frame only, and a video without sound next to the same video with it (the one with sound is kept) | no |

**The words count too.** Two screenshots of a chat one message apart, or two receipts with other totals, match pixel for pixel: the new message or the other figures are a few cells of the picture. So two photos that look like copies, edits or look-alikes are also read, with a small text-reading model (PaddleOCR's PP-OCR, about 4 MB, downloaded with the AI components):
- Both are read at one size, the smaller one's, so a copy's words come from nearly the same pixels; never more than 2,048 pixels a side.
- What a misread changes doesn't count: lower and upper case, punctuation, accents, a space read or lost, the shapes the reader confuses (`0` and `O`, `1` and `l`, `8` and `B`, `5` and `S`), a letter or two in a word, and words it wasn't sure of (a photo's grass or brickwork read as letters).
- Another figure always counts: a total, a date, a time, a page number.
- Words that differ make the photo **Looks the same, but its words differ**, for you to judge, never checked. Words different throughout, in pictures of the same shape, are another document: it leaves the set.
- It reads on the NPU when the AI does (Qualcomm's, or Intel's NPU 3720), after reading a picture of its own the way the processor does; otherwise on the processor, in the background at two threads. Each photo is read once, at each size it's compared at, and kept in `texts.json` while the file is unchanged.
- Without the model (not downloaded yet), photos are judged by their look alone, as before.
- Measured with the benchmarks' copy probe (`HEI.Benchmarks --probe-copies <folder> --text`, on fixtures from `tools/text-fixtures.ps1`): of 226 true copies of screenshots, receipts, forms and captioned photos (half and quarter size, 1,024 wide, JPEG, PNG, HEIC), the text check kept every one the look alone did (186); of 68 twins with other words, the look alone took 5 for plain copies, the text check none. A picture read in 33 ms on a Snapdragon X2's NPU, 267 ms on its processor in the background.

**Not listed at all:**
- **Burst shots and retakes.** Photos numbered one after another, like `IMG_1234` and `IMG_1235`, or `20260101_120000_001` and `_002`, are different moments, even at 99% alike, which would otherwise pass for a resaved copy. So are photos named after the time they were taken a few seconds apart, like `20201105_205359` and `20201105_205401` (Samsung), `PXL_…` (Pixel) or `Screenshot_…`.
  - Heiward sorts the names in each folder and checks whether a photo sits in such a series. Two photos are shots of one burst when one of them does, and their numbers are at most 20 apart, or their times at most 5 minutes.
  - A set holds one shot of a burst at most: the kept photo, or else the shot most like it. The burst's other shots leave the set.
  - An image sequence's frames (`0084.png`, `0085.png`) are a series too, even where a still stretch makes two frames the same bytes: each is a frame the sequence needs.
  - A byte-identical copy of a burst shot, say in a backup folder, still shows up as a copy of that shot. `(1)`, ` - Copy`, `_Original` and `-edited` are the same shot, not the next one.
- **A video in another language, or with another soundtrack.** Older games ship each cutscene once per language, with the same pictures, which match frame for frame. Each is the game's own file, not a copy. A video leaves the set when any of these tells it apart from the kept one:
  - **The names** differ only by a language, in the file name or a folder above it: `intro_en.wmv` and `intro_de.wmv`, `intro.wmv` and `intro_fr.wmv`, `Movies\English\intro.bik` and `Movies\German\intro.bik`, `EN-US` and `EN-GB`. This holds even for the same bytes: a game without a German dub ships the English one twice, and opens both names.
  - **The audio tracks' language tags** differ, when both files have them (`ENG` and `GER`).
  - **The sound** differs: the two soundtracks' audio fingerprints match less than 90%, at the offset where they match best. Heiward makes a fingerprint only for the videos in the report, once, and keeps it with the scan's database. The same sound re-encoded, even to 24 kb/s WMA, scored 96% and more; another voice over the same music 79–85%. A copy whose sound is shifted by half a second (trimmed mid-second) scores like another soundtrack, so it isn't offered.
- **Another document in the same layout:** two pages of one form, whose words differ throughout (above).
- **Pictures less than 75% alike** to the kept one (the percentage the page shows). The engine's sets chain, so a picture like one that is like another could end up in a set it has nothing to do with.

A folder's **Look-alikes** tab has **Skip all**: every look-alike set with a file in that folder is kept as it is and leaves the list, as one line in History, where **review again** brings them back.

**Which copy to keep:**
- **Photos:** the highest resolution, then the camera original (it has a capture date), then the oldest file, then the largest. File size alone isn't quality: a colour edit makes a bigger JPEG than the original.
- **Videos:** the longest, then the highest resolution, bitrate and frame rate.
- **Identical copies:** the one in a cloud-synced folder, then the one outside Downloads, Desktop or temp, then the one without "copy" or "(1)" in its name.

**Refused before anything is deleted:**
- files outside the group;
- a request that would leave no copy;
- files changed since the scan;
- files on network or removable drives, or larger than the drive's Recycle Bin allows, or on a drive set to "don't move files to the Recycle Bin". Windows would delete those permanently.

**Cloud-synced files** (iCloud Photos, OneDrive, Dropbox) are marked on the page, and you're asked before they go. Deleting one also deletes it from the cloud and your other devices. Files that exist only in the cloud are never read: reading one would download it.

## Automatic cleanup

Once you trust what the page checks, you can let Heiward clean it up by itself. The **Automatic cleanup** card in the review page's Settings (the gear in the title bar) has a switch for duplicates and, in [developer mode](#developer-mode), one for developer leftovers, both off until you turn them on (or `hei auto --duplicates on --developer on`).

- **When:** after each scan, once something has been listed for 3 days (`afterDays`), counted from when you turned it on at the earliest. Each set and item on the page says when it goes, with a **Leave it** button. Developer items go right after the daily developer check, so "untouched for 30 days" is that day's answer.
- **Duplicates:** plain copies of photos (identical, or the same picture pixel for pixel) and byte-for-byte identical videos go to the Recycle Bin, through the same checks as the page's button. It leaves for you:
  - edits and look-alikes;
  - copies in a cloud-synced folder, since deleting one deletes it on every device;
  - a set whose kept file changed since the scan;
  - sets that look like a copy of a whole folder: 20 or more sets with copies in the same two folders (say `C:\Pictures` and `D:\Backup`) are most likely a backup. The page can allow those two folders.
- **Developer leftovers:** what the page checks, of the kinds you pick: merged branches, temp files and crash dumps (Temp's leftovers untouched for a day, and Claude Code's ended sessions' temp files idle as long), build outputs of projects untouched for 30 days, clean and pushed worktrees untouched for 30 days, and emulator system images no emulator uses. Package caches and emulators always wait for you. They're deleted permanently, as with the button. [At a manor with Reeve](#at-a-manor-reeve-and-the-steward), worktrees and merged branches are Reeve's: only what a worktree removal left behind is still taken.
- **Afterwards:** a notification says what went. History on the page marks it **Automatic** and says what went ("Temp folder (1,204 items untouched for a day)"), and the card shows the last run and anything it left alone. A run that deleted developer leftovers also says each drive's free space before and after, and once more at a run at least 10 minutes later: on a Dev Drive (ReFS) a file cloned from another frees nothing until the other goes too, and ReFS gives deleted space back a while after, so the files' sizes and the drive's own count differ. With automatic cleanup on, the page opens at sign-in only for new sets it leaves to you, not every day.

`hei auto` lists what's due and when; everything it does is also in `heiward.log`.

## What gets scanned

Every fixed drive: internal drives, and external disks that Windows reports as fixed. USB sticks, card readers and network drives are left out unless you add them to `folders`. The report only lists your own files, so some folders are left out, with everything inside:

| Left out | Why |
|---|---|
| `Windows`, `Program Files`, `ProgramData`, `Recovery`, `$Recycle.Bin` and other system folders at a drive's root | They belong to Windows and installed programs |
| `AppData` in every profile, other people's profiles | Browser caches, app icons and saves; other accounts' files |
| Game libraries: `steamapps`, `SteamLibrary`, `Epic Games`, `GOG Games`, `XboxGames`, `WindowsApps` and others | Textures and videos a game needs |
| Photo apps' own libraries: `*.photoslibrary`, `*.lrdata`, `*.lrlibrary`, `*.cocatalog` | Their originals and previews are managed by the app |
| Code repositories (a folder holding `.git`, `.hg` or `.svn`), `node_modules`, folders whose name starts with `.` | Test pictures and build copies belong to the project |
| `AccountPictures` | Windows' account picture at nine sizes |
| Folder links (junctions, symbolic links) | Scanned where they point, not twice |

A folder you add to `folders` is scanned even inside one of these, for example a folder of photos inside a dot-folder or under `AppData`; the rules still apply to the folders below it. Your own `excludeFolders` are different: they win over `folders`, so a listed folder inside one is skipped, and `hei scope` and the scan say so.

`hei scope` lists all of it; `hei scope --count` also counts the photos and videos per folder, without opening any file. Add your own with `excludeFolders`.

**On the page:** right-click a folder (or press the menu key on it) and choose **Include in scans** or **Leave out of scans**, whichever it isn't now. An exempt folder's page has the same button. It edits the same two lists:
- leaving a folder out adds it to `excludeFolders`, or takes it out of `folders` if that's where it came from;
- including one takes its own path out of `excludeFolders`, or adds it to `folders` if a built-in rule left it out.

If a wider rule of yours covers it (`Old*`, or a folder above it), the page asks before removing that rule, since the rule covers other folders too. A whole drive can't be left out this way. The next scan follows.

## Developer mode

Developer mode is off until you turn it on with the **Developer mode** switch in the review page's Settings (or `"developerMode": "on"`). Off, nothing of it is checked or shown: no Developer area on the home page, and no developer leftovers in automatic cleanup. Settings from before the switch said `"auto"`, which checked every PC: it now stays on only where automatic cleanup of developer leftovers is on.

**With Manor:** Manor's **Developer options** turn developer features on or off for every agent in the manor, Heiward's too. With Manor installed (its `settings.json` and `app` folder in `%USERPROFILE%\.manor`, or `MANOR_HOME`) and its `settings.json` saying `"developerOptions": true` or `false`, that decides developer mode everywhere: the Developer area, the daily check, automatic cleanup of developer leftovers, the page's developer requests, `hei dev` and `hei status`. Settings shows which way in place of the switch ("Manor's Developer options turn this on", in Manor's own name), with a link to change it in Manor. Heiward reads it fresh on every page load and poll, every scan and every command, so an open page follows a change at its next poll (15 seconds at most). Heiward's own `developerMode` stays as you left it: without Manor, or once Manor's settings don't say, the switch is back and decides again. Heiward keeps its place at the manor either way: only its developer features follow Manor's Developer options.

On, once a day, after a scheduled scan, it also looks for what development tools leave behind and recreate when needed. It lists them in the **Developer area** of the review page, beside your repositories' open pull requests. Nothing is cleaned until you press the button there, or turn on [automatic cleanup](#automatic-cleanup). Cleaning deletes permanently, not to the Recycle Bin, because tools rebuild or download it all again.

The page is organised by repository:
- **The overview** shows every repository at once. Each has a panel with its open pull requests (the first five) beside its cleanup: the biggest or checked build outputs and worktrees (the first four), and its merged branches with their Prune button. Repositories with pull requests ready to merge or waiting for a review come first. Those with nothing open and nothing to clean share one line at the end.
- **Each repository** also has its own page with all of it: its open pull requests first, then a section per cleanup area (build outputs, worktrees and merged branches). The side pane lists the repositories, with how many pull requests wait for you beside them.
- **Any version control:** Git, Mercurial, Subversion, TFVC (a local workspace), Unity Version Control (Plastic SCM), Bazaar, Fossil, Jujutsu, Darcs, Pijul and Perforce (a `.p4config` file) are recognised, and each repository says which it uses. Worktrees and merged branches are git's; build outputs are found in all of them.
- **Projects:** "Group repositories into a project" bundles repositories that belong together, such as an app and its backend, under one name. The bundles are saved in `settings.json` (`devProjects`), and a project's page can take a repository out or ungroup it.
- **Shared by all projects:** package caches, emulators and temp files, since they belong to no single repository.

**Pull requests** are read from where each git repository's `origin` (or its only remote) is hosted:

| Host | Recognised by | Signed in with |
|---|---|---|
| GitHub, GitHub Enterprise | github.com, or a server named after it | the GitHub CLI (`gh auth login`), or git's sign-in |
| Azure DevOps | dev.azure.com, *.visualstudio.com, over https or ssh | git's sign-in, or the Azure CLI (`az login`) |
| Azure DevOps Server, TFS | a `/_git/` URL on any other server | git's sign-in, or Windows' sign-in for a server you named in `windowsSignInHosts` |
| GitLab | gitlab.com, or a server named after it | git's sign-in; public projects need none |
| Bitbucket Cloud, Server and Data Center | bitbucket.org, a `/scm/` URL, or a server named after it | git's sign-in; public repositories need none |
| Gitea, Forgejo | codeberg.org, or a server named after them | git's sign-in; public repositories need none |

"Git's sign-in" is the one Git Credential Manager already keeps for the host. Heiward never asks for one: with none kept, the page says how to sign in. A sign-in goes only to the host it belongs to, and Windows' own only to a server you named in `settings.json` (`windowsSignInHosts`), never to one a repository's remote names by itself. Each pull request says what it waits for (ready to merge, a review, changes, failing checks, conflicts, a draft…) and opens on its host, where it's merged or reviewed. The page asks while it's open, keeps the answer two minutes, and **Refresh** asks again. TFVC, Subversion and the others have no pull requests to show.

Check items anywhere; a selection bar at the bottom cleans them all at once.

| What | Recognised by | Checked for you |
|---|---|---|
| Build outputs: `node_modules`, `bin`/`obj`, Gradle `build`/`.gradle`/`.cxx`, `target`, `.venv`, `.next` | the project file beside it (`package.json`, a `.csproj`, `build.gradle`, `Cargo.toml`, ...), so a folder that merely has the name is left alone | in projects untouched for 30 days (`staleProjectDays`), judged by git's own files and the project's top level |
| Build outputs with no project beside them: `bin`/`obj` | a `Debug` or `Release` folder inside (or `obj`'s `project.assets.json`), no `.csproj` beside it, and nothing in it that git tracks (untracked or ignored): what's left when a project is renamed or moved. Git repositories only | never, and never cleaned automatically: nothing proves a build made them, so each waits for you to look |
| Git worktrees | the repository's `.git\worktrees` | untouched for 30 days, no uncommitted changes, and every commit already on a remote. Git removes it (`git worktree remove`, which refuses a worktree with changes), and the branch stays. Never offered while it's in use: a running program works in it (its current folder is inside), a Claude Code session running now works in it (`%USERPROFILE%\.claude\sessions`), or a Claude Code session wrote its transcript in the last 24 hours (`%USERPROFILE%\.claude\projects`). Nor are worktrees in a tool's home (a dot-folder such as `~\.<tool>\...`, or app data) or used by a scheduled task. What a removal that stopped partway left is offered too, unless something works in it |
| Package caches: Gradle, NuGet, npm, Yarn, pnpm, pip, Maven, Cargo, Go | the tools' own cache folders | never. Blocked while the tool runs (Java for Gradle, dotnet or Visual Studio for NuGet) |
| Android emulators and system images | the AVD folder and the SDK's `system-images` | system images no emulator uses. Emulators themselves aren't checked, since they hold app data. Blocked while an emulator runs |
| Temp files and crash dumps | `%TEMP%`'s own entries with nothing inside changed for a day (`tempUntouchedDays`, a day at least), Claude Code's aside (below), `%LOCALAPPDATA%\CrashDumps` | yes, but never: a folder part of which can't be read; a folder a program holds (a file in it open, or working in it), which goes whole or not at all: it's renamed away before it's deleted, and Windows won't rename it then; the caches and markers tools keep in Temp on purpose (`node-compile-cache`, `.net`, `dotnet`, `WinGet`, `chocolatey`, `NVIDIA Corporation`, `Low`, `system-commandline-sentinel-files`). A link (junction or symbolic link) is judged by its own time and removed as a link, never followed |
| Claude Code sessions' temp files | `%TEMP%\claude\<project>\<session>`: each session's folder (its scratchpad, its tasks' output) judged by its own newest change, since live sessions write in `%TEMP%\claude` all the time. The rest of `%TEMP%\claude` is judged as other temp files are | an ended session's, untouched for a day (`tempUntouchedDays`), and never while its session may still use it: the session runs (`%USERPROFILE%\.claude\sessions`, the very process that wrote the file, not another that has its number now), it was resumed (its transcript in `%USERPROFILE%\.claude\projects` was written in that day), or the Claude app lists it as open, not archived. Nor while a program has a file in it open or works in it: Windows won't rename the folder then, so it's renamed away and back to check, and looked at again next time. A project's folder goes once its sessions' have |

**Git, safely.** A repository's own git settings come with its folder (a zip unzipped into Downloads with a `.git` in it), and some name programs git runs as soon as it reads the repository. So every git Heiward runs has `core.fsmonitor` off, no hooks, and the `ext::` and `file` transports refused, and git isn't run at all in a repository whose own settings (its `.gitconfig`, a worktree's or a submodule's) set `core.fsmonitor`, `core.sshCommand`, `core.hooksPath`, `core.askPass`, `core.gitProxy`, a filter, an include or includeIf, `remote.*.uploadpack` or `receivepack`, a credential helper, or a path on another computer (`\servershare`), nor where its `.git` or its objects are on another computer. Such a repository is listed with **Not checked with git** and the reason, and nothing in it is offered. A worktree record that names a folder on another computer is ignored.

Deletion never follows a link (pnpm's `node_modules` are full of junctions into its store), leaves files in use alone, and re-checks each item just before deleting it. It uses Windows' extended paths (`\\?\`), so folders deeper than 260 characters and names ending in a dot or a space go too. What it has to leave, it says: the page and `heiward.log` name the first file or folder left in use and what holds it, a program working in the folder or one with a file open (as Windows' Restart Manager says), or else Windows' own reason. `hei dev` shows the last check; `hei dev --scan` checks now (both in developer mode).

**Merged branches.** Each repository with a remote gets a **Prune** button (except [at a manor with Reeve](#at-a-manor-reeve-and-the-steward), whose job it is):
- It fetches first (`git fetch --prune`), then deletes the local branches already merged into the remote's default branch (`origin/HEAD`, else `main` or `master`).
- It never deletes `main`, `master`, `develop`, `dev`, `trunk` or a branch checked out in any worktree.
- It uses `git branch -d`; `-D` only when git objects that the branch isn't merged into the current checkout, after re-checking that it is in the remote's default branch.
- Branches on the remote are never touched.

From a terminal: `hei dev --prune-branches <repo>`.

### At a manor: Reeve and the Steward

At a manor, the code housekeeping other employees own is theirs, and Heiward leaves it alone. Standalone Heiward (no Manor) keeps doing all of it, as above.

- **Worktrees and merged branches are Reeve's**, with Manor installed (its `settings.json` and `app` folder, as in [Developer mode](#developer-mode)) and Reeve too (`%USERPROFILE%\.reeve\app`, or `REEVE_HOME`'s `app`). Reeve's worktree-tidy job removes merged, clean worktrees and deletes merged local branches. Heiward still measures the worktrees and shows the space they take. Those Reeve's last tidy round went through are read-only: never checked ("Reeve looks after it"), never cleaned from the page or automatically. But those Reeve keeps because they hold work only you can sort out (changes that aren't committed, commits only on this PC, a merge or rebase under way, git-ignored files that aren't build output, nothing on origin to check the work against) are yours again, tagged with Reeve's reason ("Reeve keeps it: has changes that aren't committed") and how long they've gone untouched. They're never checked for you and never cleaned automatically; you can check one, and removing it asks first and says what goes with it. Its build output is deleted, the rest goes to the Recycle Bin (where you can put it back), and its branch and commits stay. There are no merged branches or Prune buttons (`hei dev --prune-branches` says so and exits with 1). The worktrees section says who looks after them, with a link to Reeve's page. What a worktree removal that stopped partway left behind (a folder git no longer knows) is disk, not git state, and stays Heiward's.
- **Pull requests are the Steward's**, with Manor installed and the Steward too (`%USERPROFILE%\.steward\app`, or `STEWARD_HOME`'s `app`). The Steward merges, catches up and releases the employees' pull requests. Heiward asks no host for them and shows no pull requests or "ready to merge" panels; the Developer area says the Steward merges them, with a link to its page.
- **Everything else is disk, and Heiward's:** build outputs, the bin and obj with no project beside them, package caches, temp files, crash dumps and emulator images.

A manor without Reeve, or without the Steward, leaves that part with Heiward, so nothing is left unowned. Heiward checks on every page load and poll, every scan and every command, as it does Manor's Developer options.

## Game mode

Game mode is for gamers' very large files. It's off until you turn it on with the **Game mode** switch in the review page's Settings (or `"gameMode": "on"`). Off, nothing of it is checked or shown. On, once a day after a scheduled scan (or **Check now**, or `hei games --scan`), Heiward looks at your games and lists them in the **Games** area of the review page, by game, by drive and by kind, each with its size, what it is, and what removing it means.

**What it reads.** Only the launchers' own records, never a guess from a folder's name:
- **Steam:** its library list (`libraryfolders.vdf`) and each game's app manifest, with the size and when it was last played; and for each game's cover, your own custom art (`userdata\<account>\config\grid\<app id>p.png` or `.jpg`), else the library art Steam keeps in `appcache\librarycache`: its portrait (`library_600x900.jpg`, or the newer `library_capsule.jpg` that Steam keeps a folder deeper), else its wide banner (`header.jpg`, or the newer `library_header.jpg`). Each is looked for in the game's folder there, then a folder deeper (the newest), then Steam's older flat files.
- **Epic Games:** the launcher's manifests in `%ProgramData%\Epic\EpicGamesLauncher\Data\Manifests`.
- **GOG GALAXY, the EA app, Ubisoft Connect, Battle.net:** what each writes to the registry (an EA game also has the EA app's `__Installer` folder; Blizzard's games are their uninstall entries).
- **Xbox and the Microsoft Store:** each drive's `XboxGames` folder, a game per folder with its `MicrosoftGame.config`, and the square logo it names in its `Content` folder for the game's cover.

Only Steam records when a game was last played.

**Covers.** The Overview shows the biggest games as a grid of covers (**Show all** for every game), the Games list a small one beside each game, and a game's page its cover beside its name. They're the pictures the launchers already keep on your PC: Heiward downloads none, copies none and makes no thumbnails, and the page asks for a game's by its id (`/api/games/cover/<id>`), served only from where the last check found it. Epic Games, GOG GALAXY, the EA app, Ubisoft Connect and Battle.net keep no plain picture per game, so their games show a tile with the game's name and launcher instead.

**What it lists:**
1. **Leftovers of uninstalled games.** Folders in a Steam library's `common` folder that no manifest claims, folders in the Epic Games folder with Epic's `.egstore` record and no manifest, and Steam Workshop downloads of games no longer installed. A folder with a saved game in it is never offered. In a Steam library where Steam lists no game at all (it may have lost track of it), leftovers are never checked.
2. **Launchers' download caches.** Steam's `depotcache`, web cache, browser cache, `steamapps\temp` and unfinished downloads (one of a game Steam still lists is a paused download or update, never checked: removing it restarts that download); Epic's web caches and Unreal Engine marketplace downloads (`VaultCache`, never checked); GOG GALAXY's and Battle.net's caches.
3. **Shader caches.** The graphics drivers' (NVIDIA's DXCache and GLCache, AMD's, Intel's, DirectX's D3DSCache) and Steam's per game. Those of uninstalled games are checked; those of installed games and the drivers' never are, and the page says the first launch may stutter while they rebuild.
4. **Crash dumps and reports.** Windows' crash dumps of the games' programs, Windows Error Reporting's reports of them, Unreal and Unity games' crash folders, and Steam's dumps.
5. **The same game installed twice,** in two launchers or two libraries.
6. **Games not played in months** (90 days), biggest first.

The last two are only pointed to: Heiward never moves or deletes a game itself. Each game's page says how its launcher does it (Steam: right-click the game › Properties › Installed Files › **Move install folder**; the Xbox app: **Manage › Files › Move**).

**Call of Duty's security check.** Black Ops 7, Warzone and Modern Warfare 4 check the PC's security setup before online play, and a PC that doesn't pass gets "Failed Attestation Status" and loses some or all online modes. When the games check finds one of them installed (or the Call of Duty launcher that holds them, "Call of Duty" or "Call of Duty HQ"; older titles don't check), that game's page and its tile in the Overview say which of the check's requirements this PC doesn't meet, and what to do about each:
- Windows 10 version 22H2 (build 19045) or later, or Windows 11: Windows' build number;
- a TPM 2.0, turned on: Windows' TPM service (`Tbsi_GetDeviceInfo`); none found means it's missing or off in the firmware settings (fTPM on AMD, PTT on Intel);
- the TPM's firmware: its maker and Manufacturer Version as tpm.msc shows them (`TPM2_GetCapability` through the TPM service). AMD `3.*.0.*` doesn't pass and Intel `302.12.*.*` or `303.12.*.*` may need an update, as Activision's support article says; both need a BIOS update from the board's maker;
- the Windows disk is GPT, not MBR: the Windows volume's partition style (`IOCTL_DISK_GET_PARTITION_INFO_EX`, which opens nothing for reading). Converting with MBR2GPT can't be undone, so the page says to back up first; Heiward never converts a disk;
- Windows starts in UEFI mode, not Legacy (CSM): `GetFirmwareType`;
- Secure Boot is on: `HKLM\SYSTEM\CurrentControlSet\Control\SecureBoot\State`, `UEFISecureBootEnabled`.

Each is read without administrator rights (Get-Tpm, Win32_Tpm and Confirm-SecureBootUEFI need them), only when such a game is installed, and nothing is written. One that can't be read is shown as not checked, with how to look for yourself, never taken as met. With every one checked and met, nothing is shown. `hei games` lists the same.

**Uninstall.** Each game's page has an **Uninstall** button beside its cover. It opens the uninstaller of the launcher the game came from, which asks before it removes anything; Heiward itself deletes nothing, and the next games check shows whether the game is gone. The page sends only the game's id: Heiward looks the game up in its last check and reads Windows' uninstall entries again (HKLM's 64-bit and 32-bit views, and HKCU), never running anything the request names.
- **Steam:** with the game's entry `Steam App <app id>` there, it opens `steam://uninstall/<app id>`, and Steam asks in its own window.
- **GOG GALAXY, the EA app, Ubisoft Connect, Battle.net:** the game's own entry (`<id>_is1`, `Uplay Install <id>`, the Blizzard entry it was found by, else the entry whose `InstallLocation` is the game's folder), whose `UninstallString` runs exactly as registered, never its `QuietUninstallString` and never with a flag added. One that would run without asking (`/S`, `/SILENT`, `/quiet`, `/qn`…), or that doesn't name its program by its full path, isn't used. It opens only from Heiward's own dialog, which shows the game, its size, launcher and folder, with **Cancel** first.
- **Xbox and the Microsoft Store:** Windows' Installed apps (`ms-settings:appsfeatures`), to find the game there.
- **Epic Games**, which writes no uninstall entry and lets no other app uninstall its games, and any game with no entry found: the button is greyed, and its tooltip says where to uninstall it instead.

**Safety.** Nothing is removed until you check it, and what you remove goes to the Recycle Bin, never deleted outright: what the Recycle Bin can't take (a network or removable drive, one set to delete at once, a folder too big for its bin) stays, and the page says why. Just before removing anything, Heiward reads the launchers' records again and checks what's running:
- never an installed game's own files, or a folder that holds one;
- never saved games: `Saved Games`, `Documents\My Games`, Steam's `userdata`, any folder named like saves, or a folder with a save in it;
- nothing of a launcher while it runs (its caches, Steam's downloads and its shader caches of installed games), and nothing of a game while it runs (its shader cache, its crash dumps; the drivers' shader caches and crash folders while any game runs).

**Automatic cleanup** can take the safe kinds once you turn it on (the card's **What games leave behind**, or `hei auto --games on`): crash dumps and reports, launchers' download caches, leftovers of uninstalled games, and shader caches of uninstalled games, to the Recycle Bin, right after the daily look at your games. Paused downloads, and shader caches of installed games and the drivers', always wait for you.

The home page's **At a glance** has a **Games** slice: the installed games and what they left.

**With Manor:** game mode is Heiward's own switch for now. The seam for Manor is there, as for [Developer options](#developer-mode): with Manor installed and its `settings.json` saying `"gameMode": true` or `false`, that decides instead, Settings shows which way with a link in place of the switch, and Heiward's own `gameMode` waits, kept as you left it. Manor doesn't write it yet; a hire for gaming can also set Heiward's own `"gameMode": "on"` in its first settings.

## Dev Drives

A Dev Drive kept in an expandable virtual disk file (a `.vhdx` on another drive, as Windows' Dev Drive setup makes it) grows as it fills, and Windows never shrinks the file when things are deleted inside: the file can hold tens of gigabytes more than the drive uses. Heiward shows each such file under the Drives tab's **At a glance**: what the drive uses, the file's size on its host drive, how much more the file holds than the drive uses, and, once the job is on, how much of that can really come back (below). It measures without administrator rights, at the moment it's asked; a PC without such disks shows nothing.

When the files on one drive hold 10 GB or more than their drives use (4 GB when that drive is under 15% free), a card offers **Win back space from your Dev Drives at the next restart or shutdown**: some of that could come back, and the job, once on, measures how much. While it does, a **Dev Drives** tile at the top of the home page says how much the files don't use and opens the card, and Settings and the Developer area say in a line where its switch is. Nothing happens until you press **Turn on**, and Windows asks once for permission. Heiward then sets up a job in `%ProgramFiles%\Heiward\Dev Drives`, which only administrators can change, and two tasks in Task Scheduler's `\Heiward\Dev Drives` folder, and while a run is due a service for each drive, all run as SYSTEM:

- **Get ready**, once a day (Heiward's page also starts it, the only thing your account may do with it): it measures what each drive can give back (below), and when that's enough (10 GB, or 4 GB on a host drive under 15% free), it arms the next shutdown or restart, unless you chose to wait days between runs or the last runs didn't work (**How often**, below): it plans a step for each drive you said yes to, the most to win back first, starts a service for each, and registers the task below. It also puts back anything a run left undone.
- **A service for each step** (`HeiwardDevDrives1`, `HeiwardDevDrives2`, …), there only while a run is armed, and doing nothing then. As Windows next shuts down or restarts, once everyone has signed out, Windows tells them and waits for each in turn, as it does for its own updates (up to 20 minutes each; the run stops compacting 10 minutes after it starts). Each does its own drive: it measures it afresh, trims the blocks of its file that hold no data (below), detaches the drive, compacts its file read-only, and attaches it again as Windows had it, with the same volume at the same letters and folders. A drive something has a file open on is left as it is. The first step to run starts the run, and the last finishes it and removes the services. They're all one program (`HeiwardDevDrives.exe`), which the job builds in its folder as it's set up, from `service.cs`, with Windows PowerShell's own compiler, and the native code beside it, so a run doesn't compile anything first.
- **At the next restart**, as Windows next starts, while a run is armed: it puts back a drive a run left undone (the power went mid-run, say). It never compacts as Windows starts: you may sign in any moment, and your drives must be there when you do. If Windows started without the run (the power went), the next shutdown or restart has it, three times at most.

**What can come back, and how it's measured.** A virtual disk's file holds the drive in blocks (32 MB for a Dev Drive), and a compaction gives back only the blocks the file has let go of. It lets go of a block only when one trim covers it whole. So "the file minus what the drive uses" is only the most that could come back: on the first PC, a run that promised 50.21 GB that way won back 9.72 GB. Some of the rest lay in blocks that hold data too (ReFS spreads what it writes), and most of it in free blocks that ReFS's own trims never covered whole. ReFS trims in pieces at its 64 MB bands, and a Dev Drive's partition, 16 MB into its disk, lays those across half its blocks: ReFS's trim of a file over the free space let go of 2 of a scratch Dev Drive's 29 free blocks, and Windows' retrim (`defrag /L`), which said it trimmed 26, let go of none. So the job, as SYSTEM (Heiward's page can't):
- **measures**: each volume's map of the clusters it uses (`FSCTL_GET_VOLUME_BITMAP`), laid on its disk's blocks from where its partition starts, and the disk's own map of the blocks its file holds (`DeviceDsmAction_Allocation`, a question that changes nothing). What can come back is the blocks the file holds that hold no data, no more than the file beyond the blocks it keeps. It measures as it gets ready, as it arms, before each step and after each drive, and keeps what it found in `state.json`'s `blocks` for the page (`winBytes`). The card, the tile, whether a run is worth it, and how long the screen says each step takes all go by it. When the disk won't say which blocks its file holds, it goes by the file's size less the blocks holding data.
- **trims exactly those blocks**: a file takes the volume's free space for an instant (allocated, never written, gone when it closes), so nothing else can have those clusters meanwhile, and the blocks its clusters cover whole are trimmed through the volume, one block a range. On a scratch Dev Drive the file then let go of all 47 of its free blocks, the compaction gave back 1.16 GB where the count said 1.09 GB, and every file left on it read back the same. Where the volume's map doesn't match its disk (many blocks holding data that the file doesn't hold), or the volume won't take the trim, the file system's own trim is used, as before.

ReFS's slab consolidation (`defrag /K`) isn't used. It says it frees nothing ("pinned unmovable"); on a scratch drive it moved 0.44 GB in 2.4 seconds and emptied 19 blocks that the trim above then gave back, which wasn't measured on a drive in daily use.

**How much longer, and what the screen says.** The card says ahead of time how much longer the next shutdown or restart takes ("about 5 minutes longer"): what each drive can give back, at the speed the runs on this PC gave it back (20 seconds a gigabyte before the first: the first PC's took 148 seconds for 8 GB and 29 for 1.7), never more than the 10 minutes a run may compact and a minute to put the drive back. While it works, the screen says so, one line for each drive, as Windows' own updates do: *Heiward is giving back Dev Drive space. Don't turn off your PC. D: Dev Projects (1 of 2), about 4 minutes.*, then *… E: Dev Data (2 of 2), about 3 minutes.* It's a fixed line for each step: no percentage, and no time counting down while a drive is worked on.

Why that, and how it was found: with **Display highly detailed status messages** on (`VerboseStatus` 1 under `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System`), Windows shows the name of each service as it asks it to stop, and keeps the last one it showed while it waits. Two test restarts on this job's first PC (2026-12-14) settled what that allows:
- A service that wasn't listed was asked at once with Windows' other services, so the screen never showed its name; it stayed on another's ("Sensor Service") the whole time. Renaming the service every few seconds while Windows waited changed nothing on screen.
- Two services added at the end of `PreshutdownOrder` (under `HKLM\SYSTEM\CurrentControlSet\Control`, the list Windows waits for one after another, Windows Update's services first) were asked one after another, the second only once the first had stopped. The screen showed the first one's name, set before the restart, for as long as Windows waited for it, and then the second's, which the first had set just before it stopped. It never showed a name either one gave itself while Windows waited.

So each step has a service of its own, listed in order at the end of `PreshutdownOrder` while a run is armed, whose name is that step's line. The job names each one as it arms, from the speed measured so far, and as each step ends it names the next at the speed just measured, before Windows asks it. When a step won't compact (the run is out of time, say), its line says *finishing up* instead of a time. Only the job's own names are ever added to `PreshutdownOrder` or taken off it, every other stays as it is. They're checked at every **Get ready**, in case an update of Windows wrote the list afresh, and taken off once nothing is armed: the run done, failed or given up, the job disarmed, repaired or turned off. The detailed status messages setting is the same: on while a run is armed, and put back as it was after, as Fast Startup is (below). A value you had is kept, and one you set meanwhile stays (`detailsWas` in `state.json`). With **Remove Boot/Shutdown/Logon/Logoff status messages** on, Windows shows no messages, and the job leaves that alone.

Why as Windows shuts down: as Windows starts, a person who signs in within half a minute (with a PIN, a face or a finger) beat the run every time, and nothing on Windows Home can hold the sign-in screen for it (a startup script would, but it needs Group Policy's script extension, which Home leaves out). After you sign in, your drives are in use: compacting needs each one detached. As Windows shuts down, everyone has signed out already, and no one can sign in until it starts again.

Why not a sparse file, which would give space back as you delete, with no restart: Windows attaches a sparse virtual disk file only when asked with a flag of WSL's, and its own attach, which brings a Dev Drive back as Windows starts, refuses it ("must not be sparse"), so the drive wouldn't come back. Windows' own WSL calls its sparse virtual disks experimental (2.5.6 turned them off for possible data corruption, 3.0.2 offers them again, off by default), and the reports of corruption come from host drives near full. On a scratch Dev Drive, deleting 3 GB and retrimming gave nothing back at once either.

It never leaves a drive missing when you sign in: no one signs in while Windows shuts down, and nothing is compacted as Windows starts. On any failure the drive is attached again as it was. Its entry in Windows' list of drives to attach at boot (`AutoAttachVirtualDisks`) is backed up first and checked after. A run that ran out of time before it won anything, or that didn't come (the power went), makes it wait for the next time, three times at most.

**How often.** By default it wins back space whenever enough can come back: at the next shutdown or restart after **Get ready** finds enough, with no wait between runs. The card's **Wins back space** lets you choose: *whenever enough can come back*, *at most once a day*, *at most every 2* to *7 days* (counted from the last run), or *never (off)*. Off, the job stays set up but neither arms nor runs: anything armed is disarmed at once (Fast Startup, the detailed status messages and the services put back), and the card says it's off; choosing again turns it back on, with no setup. After a run that didn't work (it failed, or was given up with nothing won back), it waits before arming again, whatever you chose: a day after the first, then 2, 4 and at most 7 days after each next one in a row, so a drive that can't be compacted isn't tried at every shutdown. A run that works, or finds nothing to do, clears that.

How the choice reaches the job: it's written in the job's `plan.json` (`everyDays`, 0 to 7, and `off`), in the folder only administrators can change, by `hei devdrives --every` (`0` to `7`, or `off`) as administrator, so Windows asks once for permission each time you change it, as it does for **Turn on**. Then the job's **Get ready** runs at once, so it arms, or disarms, by the new choice. The job, as SYSTEM, reads the two values as data and range-checks them (a number outside 0 to 7 counts as the nearest); nothing you can write without administrator rights reaches it.

**Restart or shut down.** With Windows' Fast Startup on, **Shut down** doesn't shut Windows down whole: it hibernates Windows' own session, and the next start resumes it, so neither the services nor the task is sure to run. So while the job is armed, Heiward pauses Fast Startup (`HiberbootEnabled` 0 under `HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Power`), and that one start after a shutdown is a little slower. It's put back as it was once nothing is armed any more: the run done, failed or given up, the job disarmed (not enough to win back any more), repaired, turned off or removed with Heiward. Only what the job changed is put back: Fast Startup that was off is never touched, and a value you set in the meantime stays as you set it. The job notes the value it found in its own `state.json` (`fastStartupWas`), in the folder only administrators can change.

**An older job.** The job's files are written only by an administrator, so a Heiward update doesn't change a job already turned on. When this Heiward carries a newer one (its `$JobVersion`), the card says so with **Update it** (Windows asks once; `hei devdrives --update`): the drives you said yes to, the state and the arming stay as they were. A job set up before version 2 runs at a restart only, and the card says **Use Restart, not Shut down** until it's updated. One set up before version 3 runs as Windows starts, and signing in stops it: the card says so until it's updated. One set up before version 6 waits a fixed 3 days after each run and knows nothing of **How often**: until it's updated, the card shows its 3 days, and choosing how often updates it in the same step (one Windows prompt). Its plan said 3 days because every plan did (version 1): updated, that becomes no wait, and a plan written since keeps the days you chose.

The card then says when the next run is, what the last one won back and how long it took (the tile stays, quietly, while the next restart or shutdown is armed); without Manor a notification says so too. At a manor, a failed run goes to the staff through `GET /api/disk`'s warnings instead. **Remove it** takes the job off this PC: the services (and their names from `PreshutdownOrder`), the tasks and the folder (**Wins back space**'s *never (off)* keeps it set up instead). Removing Heiward removes the job too, at its next run. `hei devdrives` shows the same in a terminal (`--on`, `--off` to remove it, `--update`, `--every` and `--arm` do what the card does).

## Sharing the NPU

Other NPU tools on this PC can use the NPU at the same time. Heiward takes turns with the ones that use the same machine-wide lock, `%USERPROFILE%\.npu-agent\locks\npu`, whenever `%USERPROFILE%\.npu-agent` exists. (The folder name is historical, kept so every tool still finds the lock.) They wait their turn in the NPU queue they share (`npu.queue` next to the lock):
- **First come, first served.** Each tool waits in line, and the NPU passes straight to the next in line when the holder lets go.
- **A person first.** A request someone is waiting on goes ahead of a scan. A scan that has waited two minutes is served in its turn regardless.
- **Short turns.** Heiward holds the lock for at most 2 seconds at a time, then joins the back of the line, so a long scan shares the NPU instead of blocking it.
- A stuck holder is evicted after 10 minutes, and a waiter that crashed leaves the line within 15 seconds.

A tool that takes the lock without queueing, such as an older build, can still get in ahead of the line, but never at the same time as anyone else.

### The graphics cards too

The same tools now run models on graphics cards and the processor as well (the manor's accelerators, in the kit: `kit\spec\ACCELERATORS.md`), and Heiward takes part:
- **A card has its own lock and line.** When AI matching runs on a graphics card, Heiward takes that card's lock for each batch, as it does the NPU's: the folder `gpu-<name>` beside the NPU's lock (`gpu-nvidia-geforce-rtx-4090`, the card's name in lowercase with each run of other characters a dash; a second card of the same name ends `-2`), and its line `gpu-<name>.queue`, with the same rules. Heiward takes only a card's first lock; other tools may serve a card more than once at a time. The processor has no lock from Heiward: its turns are the manor's processor model server's, which Heiward doesn't use.
- **Auto without a working NPU uses a graphics card it has checked.** With `aiDevice` `auto`, AI matching runs on the NPU; with none (or one that's failing), on the graphics card in use once the GPU pack has run the model on it, with its current driver (`hei probe`, which the installer runs, and a scan or `hei setup` runs once for a card that hasn't been checked); otherwise on the processor.
- **A graphics card that can't be used on this PC is no card.** Windows can list a card nothing can use: a Windows Sandbox lists the host's, and opening it ends the check's process. When the check's process ends that way, hangs, or DirectML finds no device on the card, Heiward records the card as unusable in `gpu-checks.json` (no failure note, nothing in `heiward.log` that reads as a fault), runs AI matching on the processor or the NPU, and says so in one line in the page's Settings and in `hei status`. It checks that card again only after a driver or GPU pack update, or a restart. A card that has passed a check and then fails still shows as a failure.
- **A device that fails Heiward is left alone for 10 minutes.** When the NPU or a card can't run the model (its pack doesn't load, the model won't open, or it fails under a batch or a check), Heiward runs the scan's AI on the processor instead, notes the failure in its own `ai\accelerators\<id>.failed.json` beside its AI components (in the shared files' format), and says why in `heiward.log`, `hei status`, `hei status --json` (`lastFallback`) and the page's Settings. Auto leaves that device alone until 10 minutes have passed; the next success on it removes the note. These notes are Heiward's alone: the other tools' failure marks in `%USERPROFILE%\.npu-agent\accelerators` are about their model servers (GenieX, llama-server), not the runtimes Heiward runs in its own process, so Heiward neither reads nor writes them.
- **Games first.** While a game keeps the scan's own graphics card busy (a quarter of a 3D engine or more), scans step back; a game on another card doesn't slow them.

## Settings

`%LOCALAPPDATA%\Heiward\settings.json` (a [development build](#development-builds)'s is in `%LOCALAPPDATA%\Heiward-dev`). Every field has a default.

| Field | Default | |
|---|---|---|
| `scanAllDrives` | true | Every fixed drive, minus the folders above |
| `folders` | none | More folders to scan, e.g. a USB drive or `\\nas\photos` (the only ones when `scanAllDrives` is false). Scanned even inside a folder left out by default |
| `excludeFolders` | none | A path (`D:\Scans`), a folder name at any depth (`Backups`), or either with wildcards (`D:\Old\*`, `*.bak`). Wins over `folders` |
| `onRequestDrives` | none | Drives scanned only when you ask (`D:\`): right-click a drive on the page, **Scan only when I ask**. Scheduled scans, the home page's Scan now, automatic cleanup and the developer check leave them alone, not reading them at all, so an archive disk can sleep. Their photos and videos as their last scan found them still count: their sets stay listed, and a copy of one elsewhere is still found. Scan one from its own page: **Scan this drive now** reads only that drive (`hei scan --only D:\`, which every drive's page uses; `hei scan --drive D:\` reads it along with the drives scanned automatically). A folder's page on it has **Scan this folder now**, which reads only that folder and the folders in it (`hei scan --folder "D:\Photos\2019"`; right-click any scanned folder, **Scan now**, does the same) |
| `excludeExtensions` | none | e.g. `[".heic"]` |
| `aiDevice` | `auto` | `auto` (the NPU; without a working one, the graphics card once it has passed a check; else the CPU), `npu`, `gpu`, `cpu` |
| `gpu` | `""` | With more than one graphics card, the one for GPU work, by name as Windows lists it (a second card of the same model: `NVIDIA GeForce RTX 4070 #2`). It runs AI matching on the GPU, and decodes videos and iPhone photos. Empty: Windows' default, the card driving the main display. The installer and the page's Settings set it; a scan reads it when it starts |
| `scanEveryMinutes` | 60 with an NPU, 360 on a GPU or CPU | `0`: no scheduled scans, only "Scan now". Only new and changed files are processed |
| `scanOnBattery`, `minBatteryPercent` | true, 30 | |
| `scanSpeed` | `auto` | `auto`: Scan now, and scheduled scans while the review page is open, at full speed; other scans in the background. `background`: every scan in the background. `full`: every scan at full speed, scheduled ones too |
| `parallelism` | 0 | Files decoded at once; 0: every core but one at full speed, half of them in the background |
| `backgroundCpuPercent` | 0 | The most of the processor a background scan uses, in percent, the FFmpeg it starts included; 0: a quarter, and at most two cores' worth |
| `moreMemory` | true | The page's **Use more memory to scan faster**: in the background, the graphics chip decodes one video per 4 GB of memory at once (up to 8, about half a gigabyte each); `false`: two. Scans use less while a game or another 3D program runs either way |
| `keepHistory` | true | `false`: the page's History lists nothing new and keeps no file names; `heiward.log` leaves out developer paths and branch names too |
| `openPageAtSignIn` | true | Opens the page in the browser at sign-in: once a day, only when duplicates wait for review, not look-alikes (with automatic cleanup of duplicates on: only new sets it leaves to you). The page itself starts at sign-in either way |
| `port` | 18484 | The review page, at `http://heiward.localhost:18484/` (this PC and this Windows account only). A development build's is 28484. When another account's Heiward on the same PC already has the port, this account's page takes a free port of its own and saves it here |
| `toast` | true | A notification when a scan finds new duplicates, or automatic cleanup cleans some up. New look-alikes get none: they're on the page the next time you open it |
| `developerMode` | `off` | `on`: also check once a day for developer leftovers ([Developer mode](#developer-mode)); the switch in Settings sets it. An older file's `auto` counts as on only with automatic cleanup of developer leftovers on. With Manor installed and its `developerOptions` true or false, Manor's Developer options decide instead and this waits, kept for when they don't |
| `gameMode` | `off` | `on`: also look at your games once a day ([Game mode](#game-mode)); the switch in Settings sets it. With Manor installed and its `gameMode` true or false, Manor decides instead and this waits |
| `staleProjectDays`, `tempUntouchedDays` | 30, 1 | When build outputs, and temp files and Claude Code's ended sessions' temp files, are checked; temp files after a day at the least. Before 1.9.97 the temp setting was `tempOlderThanDays`, 7, which is now left behind |
| `windowsSignInHosts` | none | Servers the Developer area may sign in to with your Windows sign-in, by name (`"tfs"`, `"tfs.example.com:8080"`): an Azure DevOps Server at work. Any other gets only git's sign-in |
| `autoClean` | off | [Automatic cleanup](#automatic-cleanup): `duplicates`, `developer` and `games` (true/false), `developerKinds` (`branches`, `temp`, `buildOutputs`, `worktrees`, `systemImages`), `gameKinds` (`dumps`, `caches`, `leftovers`, `shaders`), `afterDays` (3; 0 to 90) |

## Commands

```
hei                 install (or, once installed, open the review page)
hei scan [--open]   scan now
hei stop            stop the scan that's running
hei pause           pause scheduled scans and stop the running one  [--minutes N] (without it: until resumed)
hei resume          resume scheduled scans
hei open            make sure the review page is up, and open it  [--no-browser]
hei status          settings, where AI matching runs, devices that failed lately, last scan, schedule, locks
hei status --json   the same essentials as one JSON object, for scripts and other tools (below)
hei scope [--count] what a scan looks at and leaves out
hei dev [--scan]    developer mode: build outputs, worktrees, caches, emulators, temp
hei dev --prune-branches <repo>   delete local branches merged into the remote's main/master (not at a manor with Reeve)
hei games [--scan]  game mode: installed games, leftovers, download caches, shader caches, crash dumps
hei auto            automatic cleanup: what's due and when  [--duplicates on|off] [--developer on|off] [--games on|off] [--after-days N]
hei devdrives       Dev Drives' files: what could come back, and the job that wins it back at a restart or shutdown  [--on] [--off] [--update] [--arm]
hei setup           get FFmpeg and the AI components  [--reuse-from <folder>]
hei install         [--dry-run] [--yes] [--device npu|gpu|cpu] [--gpu <number|name|default>] [--on-demand] [--scan-speed background|full|auto] [--no-browser] [--remove-github-copy] [--reuse-from <folder>]
hei uninstall       [--purge] [--dry-run]
```

`hei status --json` prints one JSON object on one line and nothing else (exit code 0). Times are UTC (`2026-10-01T14:00:00Z`) or `null`:

| Field | |
|---|---|
| `app` | `"heiward"` |
| `running` | Scheduled scans are on duty: not paused with `hei pause` or the page's Pause. Whether a scan task exists is `scheduled` |
| `stoppedSince` | When the pause began; `null` when not paused |
| `pausedUntil` | When a timed pause ends; `null` when not paused, or paused until you resume |
| `scheduled` | Settings ask for scheduled scans and the scan task is registered and turned on |
| `nextScan` | The scan task's next run as Task Scheduler words it (local time, the PC's format), or `null` |
| `scanning` | A scan is running now |
| `lastScan` | When the last report was made; `null` before the first scan with this version |
| `toReview` | Sets in that report you haven't decided on yet |
| `page` | `url`: the review page's address; `up`: whether it answers now |
| `summary` | One short sentence, e.g. "Scans every hour, next at 15:00. 3 sets to review." |
| `device` | Where AI matching last ran (the last scan, or the install's or `hei setup`'s check): `"npu"`, `"gpu"` or `"cpu"`; `null` when it's off or hasn't run |
| `accelerator` | The same as the manor's tools name it: `"npu"`, `"cpu"`, or the card's `"gpu-<name>"` |
| `card` | The graphics card's name as Windows lists it, when it ran on one; else `null` |
| `lastFallback` | When that work was meant for another device, from where to where and why, in one line (`"NPU to GPU: the Qualcomm Hexagon NPU pack failed to load (…)"`), or that it stopped (`"GPU failed: …"`); `null` when it ran where it was meant to |
| `developerMode` | Whether [developer mode](#developer-mode) is on now |
| `developerModeBy` | Who decides it: `"manor"` (Manor's Developer options) or `"heiward"` (Heiward's own switch) |

Other tools (such as Manor) can drive Heiward with these: `hei status --json` to see where it stands, `hei pause` and `hei resume` to stop and restart its scheduled scans (its page stays up either way), and `hei open --no-browser` to make sure its review page is up.

While the review page is up, its `GET /api/ping` answers `{"app":"heiward","store":…,"exe":…}`, where it stands as `hei status --json` says it, and its scans at a glance, the same four fields the kit gives the other agents, for Manor's employee cards. Times are UTC or `null`. It reads only small files Heiward keeps, counts the sets that wait again only when the report, the decisions, automatic cleanup's state or the settings change (or half an hour on), and keeps Task Scheduler's answer for half an hour, or until the run it names has come:

| Field | |
|---|---|
| `running` | On duty: scheduled scans aren't paused by `hei pause`, as in `hei status --json`. With it in the ping, Manor needn't run `hei status` every round |
| `stoppedSince` | When the pause began; `null` (but there) while on duty |
| `summary` | `hei status --json`'s one-line summary: "Scans every hour, next at 15:00. 3 sets to review." |
| `lastRunAt` | When the last scan ended, whoever started it (`last-scan.json`, which each scan writes as it ends). A scheduled scan that skipped itself (paused, on battery) or found another running didn't run. Before any scan wrote that file: when the last report was written; `null` before the first scan |
| `lastRunOk` | Whether that scan went through: a fresh report, or nothing new to scan. `false` when it failed, found none of its folders, or was stopped; `null` when unknown |
| `nextRunAt` | The scan task's next run, from Task Scheduler (a time already past moves on by the interval); `null` while paused, with scans only when asked, with no scan task (a development build has none), or when Task Scheduler's wording isn't a time this PC reads |
| `runningSince` | When the scan under way started; `null` when none is |
| `tour` | `true`: the page has a tour at `#/tour` (`wwwroot/tour.js`), as a kit agent's ping says, so Manor's hire flow offers **Take the tour**. The tour is Heiward's own: it also opens by itself the first time the page is opened after a new install, with or without Manor. The install leaves `tour-due.txt` in Heiward's data folder (an update doesn't), and the tour's end, done or skipped, removes it, rather than the browser remembering it: an Edge app window keeps a page's storage in the person's Edge profile, which uninstalling Heiward leaves as it was. **Take the tour** in About, and in Settings' Everything else, opens it again at `#/tour`, since the app window has no address bar; that tour's end writes nothing |
| `pictures` | `2`: the page compares pictures by look for another agent, [`POST /api/pictures/compare`](#pictures-compared-by-look-post-apipicturescompare), at this version (from 2, a black-and-white copy of a colour picture is `edited`, never a plain copy) |
| `busy` | What holds an update back, in words, or `null`: "scanning GAMING-010's photos and videos for it", or "WEASELDEV-01 is scanning this PC's photos and videos". Manor installs an update only while it's `null`, since an update stops the page and the scan with it. Each scan holds it at most a day from its start; past that the update goes in, and the scan picks up where it stopped when it's asked again. The copy that updates itself from GitHub waits the same way |

### Disk space for the manor: `GET /api/disk`

Heiward measures the PC's disks for the whole manor, so the other agents ask it rather than measure again (the Surveyor's PC check reads it, and it replaces Reeve's disk-caches job). Once a day, starting a minute after the review page starts, its process measures the big tool caches on a thread below normal priority. The reading is saved to `disk.json` in Heiward's folder, and `GET /api/disk` answers from it, with each fixed drive's size and free space as Windows gives them at the request: nothing is measured for a request. It's read-only and for this PC only, like the rest of the page: it answers only on 127.0.0.1 and to its own names (a foreign `Host` gets 421), sends no CORS headers (another web page can't read it), and needs no token, as `/api/ping` doesn't (a POST without the page's token gets 403, as everywhere on the page).

```json
{
  "app": "heiward",
  "measuredAt": "2026-10-04T13:00:00Z",
  "previousAt": "2026-10-03T13:00:00Z",
  "everyMinutes": 1440,
  "status": "warn",
  "warnings": ["C:\\ is below 15% free: 120 GB free of 1000 GB (12%)", "gradle grew 6 GB since the reading before (1 GB to 7 GB)"],
  "thresholds": { "alertPercentFree": 10, "warnPercentFree": 15, "cacheGrowthBytes": 5368709120 },
  "drives": [
    { "root": "C:\\", "label": "Windows", "totalBytes": 1073741824000, "freeBytes": 128849018880, "percentFree": 12, "level": "warn" }
  ],
  "caches": [
    { "name": "gradle", "path": "C:\\Users\\me\\.gradle", "bytes": 7516192768, "files": 1234, "grewBytes": 6442450944, "sameAs": null },
    { "name": "npm-cache", "path": "C:\\Users\\me\\AppData\\Local\\npm-cache", "bytes": 1073741824, "files": 99, "grewBytes": null, "sameAs": null }
  ],
  "cachesBytes": 8589934592,
  "virtualDisks": [
    { "file": "C:\\Dev Data.vhdx", "name": "E: Dev Data", "letters": ["E:\\"], "label": "Dev Data", "devDrive": true, "host": "C:\\",
      "fileBytes": 79886548992, "maxBytes": 80530636800, "usedBytes": 54871662592, "slackBytes": 25014886400, "growBytes": 644087808,
      "hostFreeBytes": 20186705920, "beyondHostBytes": 0 }
  ],
  "winBack": { "on": false, "worthBytes": 25014886400, "armed": false, "armedBytes": null, "waitsUntilUtc": null, "lastRun": null }
}
```

| Field | |
|---|---|
| `measuredAt` | When the caches were measured (UTC); `null` before the first reading, and then `caches` is empty (`status` is `"unknown"` only when Windows gave no drive either) |
| `previousAt` | The reading before, which `grewBytes` compares with; `null` for the first |
| `everyMinutes` | How often the caches are measured: 1440, once a day |
| `status` | `"alert"` when a drive is below `alertPercentFree`; `"warn"` when one is below `warnPercentFree`, or a cache grew more than `cacheGrowthBytes` since the reading before; else `"ok"`. The thresholds are those Reeve's disk-caches job had: 10%, 15% and 5 GB |
| `warnings` | One line for each of those, drives first, then the Dev Drives job's (below) |
| `drives` | Every fixed drive that's ready, as it is at the request: `root` (`C:\`), `label`, `totalBytes`, `freeBytes` (free to this user), `percentFree` (one decimal) and `level` (`ok`, `warn` or `alert`, by the thresholds) |
| `caches` | The caches that exist, with `bytes` and `files` (links aren't followed, so nothing is counted twice), and `grewBytes` since the reading before (less than 0 when it shrank; `null` when that reading didn't have it). By the names Reeve's job used: `foundry` (`~\.foundry`), `geniex-cache` (`~\.cache\geniex`), `reeve` (`~\.reeve`), `gradle` (`~\.gradle`), `npm-cache` (`npm_config_cache`, else `%LOCALAPPDATA%\npm-cache`), `pnpm` (`%LOCALAPPDATA%\pnpm`), `android-sdk` (`%LOCALAPPDATA%\Android\Sdk`); and `nuget` (`~\.nuget\packages`) and `pip` (`%LOCALAPPDATA%\pip\Cache`). Where the Claude app is installed, `npm-cache`, `pnpm` and `android-sdk` are also measured in its package's `LocalCache\Local`, as `npm-cache (Claude package)` and so on: AppData writes made from a Claude session land there. |
| `sameAs` | For a Claude package copy that shows exactly the same files as the cache it's named after (a reading from a process whose AppData is redirected there): that cache's name. It isn't counted twice |
| `cachesBytes` | All the caches together, each counted once |
| `virtualDisks` | Every expandable virtual disk attached ([Dev Drives](#dev-drives)), measured at the request (kept a minute), Windows' own boot disk left out; empty on a PC without. `fileBytes`: the file's size on its `host` drive; `usedBytes`: what its volumes use; `slackBytes`: the difference, what a compaction can give back at most; `winBytes`: what it can really give back, the blocks its file holds that hold no data, as the job last measured them (`null` until it has: see [What can come back](#dev-drives)); `growBytes`: how much more the file can grow (`maxBytes` is the disk's size); `beyondHostBytes`: how much of that its host drive doesn't have free. Those two are for information only: no warning, alarm or notification comes of them |
| `winBack` | The [Dev Drives](#dev-drives) job, `null` on a PC without such disks: `on`, `worthBytes` (what a run could win back now: 0 when it isn't worth a restart; with the job off, or an older one, the files' slack, the most that could), `measured` (`worthBytes` is what the job measured can come back), `off` (set up, and turned off on the card), `everyDays` (the days it waits after a run before it arms again: 0, whenever enough can come back, to 7), `armed` and `armedBytes` (the next restart or shutdown runs it), `waitsUntilUtc` (it may arm again from then: a run was under `everyDays` ago, or the last didn't work), `lastRun` (`endedUtc`, `at`: `shutdown` as Windows shut down or restarted, or `start` as it started, `outcome`: `done`, `failed`, `stopped`, `skipped` or `waited`, `why`, `wonBytes`, `seconds`) |

The job's warnings come after the drives' and the caches', and each starts `Dev Drives: `, never a drive's root: one while the job is off and enough could come back, one for a drive it compacts that isn't attached as it was, and one for a failed run (for 4 days). They make `status` `"warn"`.

### The drives at a glance for Manor: `GET /api/glance`

Manor's disk tile asks once a minute for the home page's "At a glance": `{"glance": …}`, the same object as `/api/state`'s `glance`. That's the drives' size, used and free space, the used space by kind, the photos and videos by type, the drives nearly full, and what could be reclaimed (duplicates, developer items, games, the Recycle Bin). `byDrive` lists each drive counted, in Windows' order, for Manor to show one by one: its `root` (`C:\`), its `label` in Windows (empty when it has none), its `type` (`fixed`, or `removable` for a USB drive), `totalBytes` and `freeBytes`. They add up to the totals. A Heiward before it sends no `byDrive`. It reads only what the glance needs: the report, the index, your decisions, and the developer and games reports when those modes are on. It leaves out the review lists, the History and the settings `/api/state` reads and sends: on this PC, about 1 KB against 77 KB. It's read-only, for this PC only and needs no token, as `/api/disk` is. The Recycle Bin's size is read at most every 5 minutes, and again after Heiward moves files there.

### Pictures compared by look: `POST /api/pictures/compare`

Heiward lends its eye for pictures to the other agents on this PC. Chamberlain asks it when it finds two documents with the same words: two documents are duplicates only when they hold the same pictures too, so it takes the pictures out of both (a Word document's or a presentation's images, a PDF's) and, when their bytes differ, asks Heiward whether they are the same pictures. Nothing of this needs Manor or Chamberlain: any program on this PC with the page's token may ask.

Each picture in `a` is paired with its best partner in `b`, one to one, and each pair is judged by the review page's own rules for photos: the same bytes are `identical`; a grayscale match of 99.5% or more, with its colours kept, is the same picture, pixel for pixel, `smaller` (a lower resolution), `compressed` (fewer bytes) or `resaved`: the plain copies the page pre-checks. A black-and-white copy matches its colour picture in gray, but has lost its colours: it's `edited`, so two documents with one picture in colour and the other in black and white aren't the same. A warmer or cooler copy is still a plain copy here: the AI's small frames compared can't tell its tint from a resize's. Below that, the AI's cosine says `edited` (97% or more: the same picture with a colour change, a filter, a retouch) or `variant` (a crop, a mirror, another shot). An animated picture is never a plain copy of another (only its first frame is compared). A picture less than 75% alike to every other has no partner, as it would leave a set on the page. The AI model is asked only about the pictures the pixels leave undecided, on the device the scans use and in its turn in the NPU's (or the graphics card's) line, behind a scan or another program's work; its session closes after a minute without a question.

The request is JSON, every picture's bytes as base64, at most 64 pictures a side and 32 MB in all; anything Windows decodes is read (JPEG, PNG, GIF, BMP, TIFF, and WebP, HEIC and the rest where Windows has the codec):

```json
{ "a": ["/9j/4AAQSkZJRg…", "iVBORw0KGgo…"], "b": ["iVBORw0KGgo…", "/9j/4AAQSkZJRg…"] }
```

```json
{
  "same": true,
  "pairs": [
    { "a": 0, "b": 1, "relation": "compressed", "similarity": 0.9987 },
    { "a": 1, "b": 0, "relation": "identical", "similarity": 1 }
  ],
  "unmatchedA": [],
  "unmatchedB": [],
  "undecodable": { "a": [], "b": [] },
  "device": null
}
```

| Field | |
|---|---|
| `same` | `true` only when both sets hold as many pictures, every one decoded and paired, and every pair is a plain copy (`identical`, `smaller`, `compressed` or `resaved`). Two empty sets are the same |
| `pairs` | Each pair, by the pictures' indexes in `a` and `b`: `relation` is what one is to the other, as the review page says it (of the two, the one Heiward would keep is the higher resolution, then the larger file), and `similarity` (0 to 1) how alike they are: the grayscale match, or the AI's cosine for `edited` and `variant` |
| `unmatchedA`, `unmatchedB` | The decoded pictures with no partner on the other side |
| `undecodable` | The pictures Windows couldn't decode (not a picture, a codec this PC lacks, or over 64 million pixels), by side |
| `device` | Where the AI model ran: `"NPU"`, `"GPU"` or `"CPU"`; `null` when the pixels decided everything and it wasn't asked |

It needs the page's token, as every POST does (another program reads it from the page's `<meta name="agent-token">`), and sends no `Origin` or the page's own. A request with no token gets 403; one over the limits, or that isn't such JSON, 400 with `{"error": …}`. While a full-screen program or a game keeps the graphics card busy (as a scan steps back for), or Heiward is paused, it answers 503 with `{"error": …}` and a `Retry-After` header (seconds). Whether two sets are the same is the pixels' answer alone (the model only pairs up pictures that are already not plain copies), so while a scan has the model, AI matching isn't installed, or the model couldn't run, the pixels answer by themselves: the same `same`, with `device` `null`. It reads no file, keeps nothing, writes nothing but log lines, and never starts a scan or changes Heiward's settings. One comparison runs at a time; `GET /api/ping`'s `pictures` is the route's version.

## The review page

It's laid out like File Explorer, so you can go where you care most instead of scrolling every duplicate on the PC:

- **This PC:** tiles at the top answer the page's questions (the free space, the copies to review and the space they take, the developer files and games when those modes are on, and what you've freed so far), each opening its tab. A **Dev Drives** tile joins them while the [Dev Drives](#dev-drives) card offers something to win back, and while the job waits for the next restart or shutdown. The tabs, at every width, show two parts side by side on a wide window, one above the other in a narrow one, and the page stops at 1680 pixels wide, centred:
  - **Drives:** a card per drive with its free space, how many photos and videos it holds, how long its last scan took, and its sets of copies and space to free, beside **At a glance**, all the drives together.
  - **Duplicates:** the photos and videos by file type, beside the folders where cleaning up frees the most.
  - **Developer** and **Games** (with those modes on): the area's card, beside each kind of thing it found as a bar, opening its page.
  - **History:** what was freed, all told, in the last 30 days and a bar a week for the last 12 weeks, beside the list of what you've done, the newest 25 first:
  - A folder's cleanup, or its **Skip all**, is one line.
  - **Clear history** empties the list and forgets the file names in it. Sets you kept stay hidden, and "freed so far" stays.
  - **Keep a history** off (in Settings) lists nothing new.
  - **Before the first scan,** Duplicates says once, across the tab, what it will show, with **Scan now**; History, until something is cleaned up, says how to free space (automatic cleanup in Settings, the copies to review).
  - **While a scan runs,** each drive it reads shows how far it has got: finding the files, then checking them, which every drive does at its own pace ("Checking files · 1,234 of 5,678"), then comparing them all together. A line above the cards says whether it runs in the background or at full speed. Drives it leaves alone (nothing changed, or scanned only when you ask) keep their details.
- **A folder:** the navigation tree on the left and the folder on the right:
  - Its subfolders in a details view you can sort by space to free, with only the duplicates that touch this folder below.
  - Copies and look-alikes are shown separately.
  - A copy kept in another folder is dimmed and says so.
  - One button moves every ticked copy in the folder to the Recycle Bin, keeping the kept file of each set.
- **Exempt folders** (system, programs, games, code, other accounts) are greyed out with the reason. Many of them together fold into one row. Folders without photos or videos are hidden behind a "show" link.

**Home**, with Heiward's icon at the left of the title bar, goes back to This PC from anywhere.

**The tour:** it opens by itself the first time the page is opened after a new install, and walks through what Heiward does, the choices that are yours, and the page, part by part. **Take the tour** opens it again: a button in About, and a link at the foot of Settings' Everything else. It runs over This PC and ends there, and Back returns to About or Settings. Each time it walks the parts showing then, so a Games or Developer area turned on since is in it. While a new install's first scan waits, its last step asks when that scan runs. The banner that asks the same waits through the setup (its Done too) and the tour, and asks on the home page if the tour ends without an answer. Its Your choices step leaves out game mode and developer mode where the setup asked them: always for the Store version, and for the copy from GitHub when the page ran its setup window.

**Back, Forward and Up:** **Back** goes to the last page you were on (This PC, Settings, About, the Developer or Games area, or a folder view) and skips the steps inside it, so from a folder three levels down it goes straight back to where you came from. **Forward** does the same the other way: to the next page, past its steps, to the last folder (or part of an area) you had open there. **Up** goes one folder up, and from a drive's root back to This PC; in an area, from one of its parts to the area's first page, and from there to This PC.

**Back to the manor:** with Manor installed (its `settings.json` and `app` folder in `%USERPROFILE%\.manor`, or `MANOR_HOME`), the title bar starts with Manor's icon and "Back to" its name, a link to Manor's page, as on every agent's page in the manor; a narrow window shows the icon alone. Heiward serves the icon from its own address: the one Manor's page shows (kept for ten minutes), else the one in Manor's app folder, else a plain house, and never an SVG with anything in it that runs. Without Manor, the title bar is as it was.

**Castellan:** without Castellan installed, About (the (i) button in the title bar) has a short card on the household staff Heiward belongs to, with its prices and a link to its site, castellan-software.com (`ManorCard.cs`; shown since 1.9.24, on the home page until it moved into About). It's text in the page: nothing is fetched or sent for it, and the site is asked for nothing unless you open the link. With Castellan installed there's no card: **Back to the manor** says where Heiward works. Heiward is the same, and as complete, either way.

**Where AI matching runs:** a badge in the title bar. It's green ("NPU ready", and "Running on the NPU" while a scan is matching pictures and video frames there: a scan spends most of its time listing, reading and comparing files, when the NPU rests). Otherwise it names the device and why: "No NPU available", "Unsupported NPU" (an NPU this version can't drive yet), "NPU not set up" (its pack isn't downloaded), or "NPU fell back" (it couldn't run the model; `heiward.log` says why). The install, `hei setup` and every scan write this to `ai-status.json`, so the page reads one small file and is right from the first visit.

**Scanning on its own:** the title bar has the controls, and a banner says when Heiward isn't scanning by itself.
- **Scan now** turns into **Stop scan** while a scan runs: the scan stops within a second, without a report (`hei stop`).
- **Pause** stops the scan that's running, and scheduled scans skip themselves: for an hour, 4 hours, until tomorrow morning, or until you resume (`hei pause`, `hei resume`). Scan now still works while paused.
- **Its scan task gone or turned off** in Task Scheduler: **Turn them back on** registers it again.
- **Heiward not running** (it stopped, or the PC slept): the page stays as it was, says so, and offers **Start Heiward**, a `heiward://start` link the installer registers. Once Heiward is back, the page reloads by itself.

**Settings:** the gear in the title bar opens every switch in one place: **Scans run** (in the background, at full speed when you're here, or always at full speed), **Automatic cleanup**, **Keep a history** (with Clear history), **Game mode** ([Game mode](#game-mode)), **Developer mode** (with Manor installed, Manor's Developer options decide that one: [Developer mode](#developer-mode); while they're off, the card isn't shown at all), and **Update by itself** for the copy installed from GitHub. On a wide window they sit in two columns. It also shows what the settings file sets that the page has no switch for (what's scanned, skipped file types, where AI matching runs), and where the file is.

**Themes:** the palette button in the title bar picks Match Windows (the default), Light, Dark, or one of six colour themes: Arcade, Onyx, Carbon, Tinsel, Rose Gold and Quest. The choice is kept in the browser. With Manor installed, Manor chooses the theme for every page in the manor, Heiward's too: the page follows the `theme` in Manor's `settings.json` from its next load, and the palette shows it, with a link to change it in Manor.

Folder names are read live from disk; counts come from the last scan (`index.json` next to the report).

## The review page is local only

- It listens on 127.0.0.1 and answers only its own names (`heiward.localhost`, `127.0.0.1`, `localhost`), so a DNS-rebinding page can't reach it. Browsers resolve every `*.localhost` name to this PC themselves, so `heiward.localhost` needs no hosts file and can't be pointed elsewhere.
- Every button needs a token that exists only inside the page it served, plus a same-origin Origin header.
- Thumbnails are served only for files in the current report.
- It stays up, as every agent's page does: the sign-in task starts it, and each scheduled scan and each install start it again if it has gone. Pausing stops scans, not the page.
- With Manor installed, it asks Manor's page on this PC (127.0.0.1) for Manor's icon, and serves it only when nothing in it runs.

## Build

```
powershell -ExecutionPolicy Bypass -File tools\kit.ps1
dotnet build HEI.Agent -c Release
dotnet test HEI.Core.Tests -c Release
dotnet test HEI.Agent.Tests -c Release
dotnet publish HEI.Agent -c Release -r win-arm64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
```

Use `-r win-x64` for Intel and AMD PCs. The single file (`hei.exe`) is about 50 MB. Set `HEIWARD_HOME` to keep a test copy's settings and report somewhere else.

The icon (`heiward.ico`, and `wwwroot\heiward.png` for notifications) is rendered from `wwwroot\favicon.svg` by `make-icon.ps1`; run it again after changing the mark.

### The kit

Heiward shares the kit that Castellan's agents are built on. `kit.json` pins its version and the parts Heiward takes: for now the `spec` part, the rules Heiward keeps with every program that takes turns on the NPU and the graphics cards (`NPU-QUEUE.md` and `ACCELERATORS.md`), and the cases each of them runs unchanged (`npu-queue-vectors.json`, which `NpuLockTests` and `AcceleratorsTests` run).

`tools\kit.ps1` fills the git-ignored `kit\` with them, at the pinned version (`kit\spec\…`), and does nothing when they're already there. It takes the first of: `-From <dir>` or `STEWARD_KIT`, a kit tree, for development; `..\Steward\kit` at that version; `%USERPROFILE%\.steward\kits`, the cache every agent on the PC shares; then the kit release `kit-v<version>` on GitHub, over HTTPS with no sign-in, checked against its `SHA256SUMS.txt`. `STEWARD_RELEASES` names where those releases are: GitHub's CI sets it to the kit's public releases on Manor-releases (`https://github.com/Jcollier0120/Manor-releases/releases/download`), which any build downloads with no sign-in. Until it has run, HEI.Core.Tests doesn't build, and says so. `release.ps1`, `store.ps1` and the pull-request build run it first, and a release takes only the pinned kit.

Never edit `kit\`: the kit changes upstream, as a new kit version. A new version comes in a pull request of its own that moves the pin and raises Heiward's version, after running `tools\kit.ps1` and `dotnet test HEI.Core.Tests`. New or changed cases fail here until the C# follows them.

### Development builds

A `hei.exe` built in a checkout is a development build: a folder above it (up to eight) holds `.git`, a folder or a git worktree's file. It runs beside the installed Heiward without touching it:
- its settings, report and caches are in `%LOCALAPPDATA%\Heiward-dev`, not `%LOCALAPPDATA%\Heiward`;
- its review page is on port 28484, not 18484. A `port` in its own settings.json stands, unless it's the installed copy's 18484;
- it has no scheduled tasks: it scans when you press Scan now, or run `hei scan`.

The NPU lock is the same machine-wide one, and so are the graphics cards' locks. To try one without the installed tools seeing it, point `NPU_AGENT_NPU_LOCK` at a scratch folder's `locks\npu`: the cards' locks go beside it. Its failure notes are its own, in its `ai\accelerators`. `HEIWARD_HOME` overrides the data folder as before, and then the port is 18484 unless settings.json says otherwise.

`hei install` and `hei uninstall` act on the installed copy, from a development build too: install copies the exe to `%LOCALAPPDATA%\Programs\Heiward`, and the settings, downloads, tasks and shortcuts it sets up are the installed copy's. To try development work as the real Heiward, build a release with `release.ps1` (below) and run it, as you would a download.

### Making a release

From the repository root, on the commit to release, with the .NET 10 SDK and the GitHub CLI (`gh`, signed in) on PATH:

```
powershell -ExecutionPolicy Bypass -File HEI.Agent\release.ps1 -Publish
```

It builds `Heiward-<version>-x64.exe` and `Heiward-<version>-arm64.exe` into `artifacts\heiward`, signs them, writes `SHA256SUMS.txt`, puts `LICENSE.txt` and `THIRD-PARTY-NOTICES.txt` beside them, then creates the release `v<version>` at the commit it built and uploads all five. It signs only with a certificate in `Authenticode.cs`'s `PublisherCertificates` that the release before already pinned: the installed copies update themselves only to an exe signed by one they know ([Renewing the certificate](#renewing-the-certificate)). After a package is added or updated, or a download's pin raised, run `tools\notices.ps1` to write `THIRD-PARTY-NOTICES.txt` again (`NoticesTests` fail until then). The version is `VersionPrefix` in `HEI.Agent.csproj`. It refuses to publish with uncommitted changes, or when that release already exists.

- It fills the kit first (`tools\kit.ps1`, above), at the version `kit.json` pins, and refuses a kit tree from `STEWARD_KIT`.
- Without `-Publish` it only builds.
- `-Notes <text or file>` replaces the default release notes, which say which file to download and what Windows says on the first run.

**Signing.** Each exe is signed with the publisher's code-signing certificate (`-Thumbprint`, in `Cert:\CurrentUser\My`) by the Windows SDK's signtool, and timestamped (`-TimestampUrl`, RFC 3161), so the signature outlives the certificate. Then `signtool verify /pa` must pass. Install signtool once:

```
winget install Microsoft.WindowsSDK.10.0.26100 --override "/features OptionId.SigningTools /quiet /norestart"
```

- The certificate's key is in Certum's cloud. **SimplySign Desktop** must be running and connected (your SimplySign ID and the token from its phone app). The script checks this before it builds, by signing a throwaway copy of signtool: SimplySign Desktop left running after its session has ended keeps the certificate in the store, but signtool can't reach its key ("No certificates were found that met all the given criteria"). Nor can it when SimplySign Desktop runs without its virtual card ("The specified CSP could not be found": the key's provider, SimplySign CSP, isn't there): disconnect and connect it again, or reinstall it if that doesn't help. Neither failure is tried again: it stops at once and says to connect.
- It always runs the **x64** signtool. SimplySign's key provider comes as x64 and x86 DLLs only, which an Arm64 process can't load; on an Arm64 PC, Windows runs the x64 signtool emulated.
- A sign that fails is tried three times (the timestamp server fails now and then). One that hangs for 5 minutes stops the release: SimplySign's sign-in is likely waiting.
- With `-Publish` it won't release unsigned files. `-Unsigned` builds and publishes without signing, on a PC without the certificate. Without `-Publish`, a PC that can't sign builds unsigned files and says why.
- The Store package (`store.ps1`) isn't signed here: Microsoft signs it after certification.

GitHub attaches the source code to every release by itself.

### Renewing the certificate

The publisher's certificate from Certum is valid for a year. The one in use, `6B654D9C34800D4307D42ACD63B925EDA5CE8D33`, **expires on 2027-10-11**. A renewed certificate has a new thumbprint, and an installed copy updates itself only to an exe signed by a certificate it already pins (`Authenticode.PublisherCertificates`). A release signed only by a certificate the copies don't know is downloaded and thrown away, by every copy. So the renewal goes in this order, while the current certificate still signs:

1. **Get the renewed certificate** from Certum, into the same SimplySign account. With SimplySign Desktop connected it's in `Cert:\CurrentUser\My` beside the current one, and this lists both with their thumbprints and expiry:

   ```
   Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert | Format-List Subject, Thumbprint, NotAfter
   ```

2. **Pin it.** Add its thumbprint and the UTC day of its `NotAfter` to `PublisherCertificates` in `HEI.Agent\Authenticode.cs`, beside the current one: `("<thumbprint>", new DateOnly(<year>, <month>, <day>))`. Keep the current one. What it signed stays valid after it expires, as it's timestamped, and FFmpeg's DLLs (the manor's `ffmpeg-v8.1.3-6`) are signed by it.
3. **Release that, signed with the current certificate**: `release.ps1 -Publish`, with its default `-Thumbprint`. Every copy that installs it trusts both certificates.
4. **Give the copies time.** They look once a day, and Manor updates the copies it employs on its rounds. Leave weeks, not days, before the next step, as long as the current certificate lasts. A copy that stays switched off through all of it can't update by itself once releases are signed by the renewed certificate alone: it takes one download by hand.
5. **Sign with the renewed certificate**: `release.ps1 -Publish -Thumbprint <new>`, then make the new thumbprint `release.ps1`'s default `-Thumbprint`. From the day the current certificate expires, only the renewed one signs.

`release.ps1` holds to the order:
- it signs only with a certificate that the release before this one already pins, read from that release's tag (`git show v<version>:HEI.Agent/Authenticode.cs`), so step 5 can't come before step 3 is out;
- it checks that `Authenticode.cs` records the expiry the certificate itself has;
- from three months before the last pinned certificate expires, it warns at every run.

From the same day, `AuthenticodeTests.ARenewedCertificate_IsPinnedInTime` fails, and with it every pull request's build, until a certificate that outlasts the current one is pinned. For the current certificate that's **2027-07-11**. The test's message names these steps.

The Store package needs none of this: Microsoft signs it. `store.ps1` does check that FFmpeg's programs are signed by a certificate `Authenticode.cs` pins, which is one more reason to keep the expired one there.

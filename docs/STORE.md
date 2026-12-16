# Microsoft Store

In the Store, Heiward is an MSIX package that Microsoft signs after certification. People who install it from there get no "Windows protected your PC" prompt, and Smart App Control lets it run. Publishing it costs nothing: individual developer accounts are free.

[`HEI.Agent/store.ps1`](../HEI.Agent/store.ps1) builds the package: `Heiward-<version>.msixbundle` with an x64 and an arm64 package, in `artifacts\store`. Its manifest is [`HEI.Agent/Store/AppxManifest.xml`](../HEI.Agent/Store/AppxManifest.xml).

```
powershell -ExecutionPolicy Bypass -File HEI.Agent\store.ps1
```

## What's in the package

- **`hei.exe`** and the .NET runtime, published as separate files rather than one: the single-file exe from GitHub unpacks its native libraries into `%TEMP%` at startup, where the package's signature doesn't cover them.
- **`Heiward.exe`**, the Start menu entry. It's `hei.exe`'s .NET app host with the Windows GUI subsystem, so it runs `hei open` without a console window.
- **A desktop shortcut** (`desktop7:Shortcut`), which Windows adds and removes with the app.
  - It starts `Heiward.exe` by its path, without the package's identity.
  - Heiward notices (its folder has an `AppxManifest.xml`) and hands over to the packaged app, as the Start menu starts it: `IApplicationActivationManager`, with the app ID worked out from the manifest's name and publisher.
  - It never takes itself for the GitHub download.
- **`heiward:` links** (`windows.protocol`): the review page's "Start Heiward", when it can't reach Heiward.
  - `heiward://start` starts it in the background, and the page reloads by itself.
  - Any other `heiward:` link opens the page.
- **The `hei` command** in a terminal, as an app execution alias. The alias's path, `%LOCALAPPDATA%\Microsoft\WindowsApps\hei.exe`, stays the same across updates while the package's own folder changes with every version. That makes it the path for the scheduled tasks.
- **FFmpeg** in `bin\`, where Heiward looks for it first, so nothing is downloaded after install. Its licenses and build notes are in `licenses\FFmpeg`.
  - It's the lean LGPL build from [ffmpeg-winarm64-lean](https://github.com/Jcollier0120/ffmpeg-winarm64-lean), `n8.1.3-6`, from the manor's public releases (`ffmpeg-v8.1.3-6`), for both arm64 and x64: the same files the GitHub exe downloads.
  - Every `.exe` and `.dll` in it is signed by Heiward's publisher and timestamped. `store.ps1` pins each archive by SHA-256 and stops on a mismatch, then checks every program it puts in `bin\` with `Get-AuthenticodeSignature`: valid, by a certificate `Authenticode.cs` pins, timestamped. The Store's own signature covers the package on top.
  - It has Media Foundation's encoders (`hevc_mf`, `h264_mf`, `av1_mf`), which reach the PC's hardware video encoder. Heiward only decodes, but other apps that find this FFmpeg can encode with it.
- **Logos** in `Store\Assets`, rendered from `wwwroot\favicon.svg` by `make-icon.ps1`, and a `resources.pri` that lets Windows pick one per size. The Store listing's own logos, uploaded in Partner Center rather than packed, are rendered with them into `docs/store-listing`.

## Partner Center

Heiward is registered under the publisher **Jeremy Collier**, with Store ID `9NX5K0L4CW3D` and package family `TheNexus.Heiward_mcanr0hfqkj1g`. The manifest's identity (**Product management > Product identity**) is filled in. The account's publisher display name was **The Nexus** until December 2026: the reserved identity (`TheNexus.Heiward`, its `CN=` publisher and its package family) kept that name, but the manifest's `PublisherDisplayName` must be the account's current display name, or the Store refuses the package. The Apps & Features entry of the copy from GitHub names the same maker (`Installer.Publisher`), and a test keeps the two the same.

### Releasing

1. **Build the bundle** from a clean checkout of `master`, with `store.ps1` (above). The package's version is `VersionPrefix` in `HEI.Agent.csproj` with a `.0`; every submission needs a higher one than the last.
2. **The first submission goes to a private audience.** The Store installs a flight only for an app that has a published submission, and an app published to everyone can't go back to private. So the first one is the test (**Pricing and availability > Visibility > Private audience**), with a known user group holding your personal Microsoft account's email address.
3. **Install it from the Store** with the link Partner Center gives for the private audience, and try it on each architecture you can: setup, a scan, Scan now, the desktop shortcut, a `heiward:` link, `hei` in a terminal, and a notification.
   - First remove any copy registered from a build folder (`Get-AppxPackage TheNexus.Heiward | Remove-AppxPackage`). It has the same identity, so the Store can't install next to it. Removing it deletes its AI components and setup marker: setup runs again, with the settings and history kept.
4. **Go public:** a new submission with **Public audience**. It may go through certification again. While it's a draft in Partner Center, the scheduled runs from CI wait for it (below).

### Releasing from CI

[`.github/workflows/store.yml`](../.github/workflows/store.yml) runs `store.ps1` on GitHub's Windows runner for every release of Heiward, as an early check that the release builds, and keeps the bundle as the run's artifact (**Actions > Microsoft Store**, 30 days). So step 1 above is done for you: the bundle for the first, private submission can be downloaded from there. A release sends nothing to the Store. Tags that aren't Heiward's (VDF's `v4.1.1` and the like) are skipped.

Once the app has a published submission, the workflow sends the newest release to the Store itself, twice a week: **on Tuesdays at 14:00 and on Fridays at 10:00 New York time** (the same hours in summer and winter). If the Store already has that version, or one is still in progress, the run sends nothing. Each submission copies the last one's listing, pricing and audience, with the new bundle in place of the old. Its **What's new in this version** is written from `CHANGELOG.md`: every version since the one the Store has, newest first, in plain text and cut to the Store's 1500 characters. It goes to certification; the Store publishes it when it passes, and Windows updates the installed copies.

To set that up, once:

1. **Make the app Partner Center is reached through.** In Partner Center, **Account settings > User management > Microsoft Entra applications**: **Create Microsoft Entra application** (if it asks, first associate your account with a Microsoft Entra tenant: an individual account gets one free). Give it the **Manager** role. Open it and **Add new key**: note its **Client ID**, its **Key** (shown once) and the **Tenant ID** on the same page. Your **Seller ID** is under **Account settings > Legal info > Developer**. One app serves all your Store apps: if you made it already for Castellan's weekly Store job, use the same one and its key here.
2. **Add the 4 secrets** to the repository (GitHub, **Settings > Secrets and variables > Actions > Secrets**): `PARTNER_CENTER_TENANT_ID`, `PARTNER_CENTER_CLIENT_ID`, `PARTNER_CENTER_CLIENT_SECRET` (the key) and `PARTNER_CENTER_SELLER_ID`.

That's all. Sending starts by itself on the first Tuesday or Friday after the first submission is published ([Releasing](#releasing), steps 2 and 3); until then, each scheduled run leaves a notice that says so and sends nothing.

**To switch it off**, add the repository variable `STORE_SUBMIT` (the same page, **Variables**) set to `false`. The bundle is still built and kept. Delete the variable to switch it on again.

The key expires (you choose when, up to two years). When it has, the scheduled runs fail and GitHub emails you: make a new key in step 1 and replace `PARTNER_CENTER_CLIENT_SECRET` (and the same key wherever else the app is used).

What it does by itself:

- **Only the newest release.** Each scheduled run asks Partner Center first (on Linux, in about a minute) and builds nothing unless there's a release to send. The releases since the last run go to the Store together, as the newest one, and its What's new covers them all.
- **One submission at a time.** Partner Center keeps one submission in progress per app. So the newest release waits while another is in certification, or while a draft is in Partner Center (yours, or one left for you to send), and is never sent in place of either: a release sent on Tuesday that's still in certification on Friday holds Friday's run. The run passes, with a notice that names the version waiting and what holds it, and the next scheduled run (Tuesday afternoon or Friday morning) looks again. A submission whose commit failed is replaced.
- **A failed certification** waits for you. The run warns; Partner Center's report says why. Once you delete that submission in Partner Center (or fix it and send it again), the next scheduled run sends the newest release.
- **A run that fails halfway** deletes the draft it made, so the draft doesn't hold later releases back. The run fails, and the next scheduled run tries again.
- **A second chance the same day.** GitHub may start a scheduled run late when it's busy, and sometimes drops it. So each of the two runs is scheduled three times, in UTC: Tuesday's at 18:00, 19:00 and 21:00, Friday's at 14:00, 15:00 and 17:00. Each goes on only when it's Tuesday from 14:00 or Friday from 10:00 in New York (`HEI.StoreSubmit when`): two or three of them each Tuesday and each Friday, one after another. Once one has sent the release, the later ones find it on its way to the Store and send nothing. If GitHub drops all three, run it by hand (below), or the next scheduled run sends it.

To send the newest release now instead of at the next scheduled run, to send a release again, or to look before it goes to certification: **Actions > Microsoft Store > Run workflow**, with the release's tag (empty: the newest), and **Leave the submission as a draft** checked to send it yourself from Partner Center. The scheduled runs wait until you send or delete that draft.

To check that everything is set up, without sending anything: the same **Run workflow**, with **Dry run** checked. It signs in to Partner Center and asks it, then says what a real run would do now (send that release, or wait and why) and the What's new it would write. It builds nothing and leaves Partner Center as it is.

To see the What's new a submission would get, when the Store has 1.9.130:

```
dotnet run --project HEI.StoreSubmit -- notes --target 1.9.137 --after 1.9.130 --changelog CHANGELOG.md
```

[`HEI.StoreSubmit`](../HEI.StoreSubmit) does the talking with Partner Center (its [submission API](https://learn.microsoft.com/windows/uwp/monetize/manage-app-submissions)): the check, the What's new and the commit. `msstore publish --noCommit` uploads the bundle. It ships in no copy of Heiward, and `StoreSubmitTests` test it against the API's JSON.

### What each page asks

**Pricing and availability:** Free, in every market. Visibility as in step 2 above.

**Properties:**
- **Category:** Utilities & tools.
- **Privacy policy URL:** `https://github.com/Jcollier0120/Heiward/blob/master/docs/PRIVACY.md` ([PRIVACY.md](PRIVACY.md)). The Store requires one because Heiward reads the user's photos and videos.
- **Website:** `https://castellan-software.com/heiward`
- **Support contact info:** `https://github.com/Jcollier0120/Heiward/issues`
- **System requirements:** Windows 11, version 24H2 or later, on an x64 or Arm64 PC: Heiward runs on .NET 10, which Microsoft supports on Windows 11 from 24H2. The manifest's `MinVersion` (10.0.26100.0) keeps the Store from offering it to an older Windows. An NPU (Qualcomm Snapdragon, Intel Core Ultra or AMD Ryzen AI) is recommended, not required.

**Age ratings:** the questionnaire's app category is the one for utilities and productivity apps, not games. Heiward has no user-to-user contact, no sharing of the user's location, no purchases and no web browsing, so every answer is No.

**Packages:** `artifacts\store\Heiward-<version>.msixbundle`.

**Store listings (English, United States):**
- **Description:**
  ```
  Heiward keeps your Windows PC tidy in the background. It finds duplicate photos and videos and, in developer mode, stale developer files, then lists them on a review page on your PC. Nothing is removed until you say so, and files you check go to the Recycle Bin. Once you trust what it suggests, it can clean up by itself.

  Light on power. AI matching runs on the NPU where there is one (Qualcomm Snapdragon, Intel Core Ultra, or AMD Ryzen AI), with hourly scans. Otherwise it uses the graphics card or the processor, every 6 hours on AC power, or only when you ask. Scheduled scans run in Windows' efficiency mode.

  The whole PC, minus what isn't yours. Every fixed drive, leaving out Windows, programs, games, app data and code repositories. Cloud-only files are never downloaded. Right-click a folder on the page to include it or leave it out.

  Laid out like File Explorer. A card per drive, a folder tree, and the duplicates of the folder you're in. Only identical files and pixel-level copies are checked for you. Burst shots and pictures less than 75% alike aren't offered as look-alikes.

  Developer mode, repository by repository. Each repository's open pull requests, from GitHub, Azure DevOps and TFS, GitLab, Bitbucket, Gitea or Forgejo, with those ready to merge or waiting for a review first. Then its build outputs, finished worktrees, and a button that prunes local branches already merged into main, plus package caches, unused emulator images and old temp files.

  Automatic cleanup, when you're ready. Two switches let it clean plain copies and developer leftovers by itself, a few days after listing them, with a "Leave it" button on each. Edits, look-alikes, cloud-synced copies and anything that looks like a backup always wait for you.

  Private. No account, no ads, no telemetry: nothing about you or your files leaves your PC. Only developer mode, if you turn it on, asks the services that host your code for their open pull requests.

  Heiward is free and open source (AGPL-3.0). The source is at github.com/Jcollier0120/Heiward.
  ```
- **What's new in this version:** empty for the first submission, as Microsoft asks. From then on, the workflow writes it from the changelog ([Releasing from CI](#releasing-from-ci)).
- **Product features** (one per line in Partner Center):
  ```
  Finds duplicate photos and videos on every fixed drive, including copies in other formats and sizes
  AI matching on the NPU, the graphics card or the processor
  A review page laid out like File Explorer: a card per drive, a folder tree, and each folder's duplicates
  Nothing is removed until you say so, and removed files go to the Recycle Bin
  Developer mode: each repository's open pull requests, then its build outputs, worktrees and merged branches
  Optional automatic cleanup of plain copies and developer leftovers, with a "Leave it" button on each
  Scheduled scans in Windows' efficiency mode; Scan now runs at full speed
  Cloud-only files are never downloaded
  Match Windows, Light, Dark, and six colour themes
  No account and no telemetry: nothing leaves your PC
  ```
- **Store logos** (from `docs/store-listing`, rendered by `make-icon.ps1` with the package's logos; without them the Store enlarges the package's 50 px logo for its tiles):
  - **1:1 Box art:** `box-art-2160.png` (2160 × 2160).
  - **1:1 App tile icon:** `app-tile-icon-300.png` (300 × 300).
- **Screenshots** (2560 × 1600, from `docs/screenshots`), in this order, with these captions:
  1. `home.png`: `A card per drive or folder with its sets of copies, developer cleanup, and where cleaning up frees the most`
  2. `duplicates.png`: `A folder and its duplicates. Each set keeps one file; the copies go to the Recycle Bin`
  3. `developer.png`: `Developer cleanup, project by project (Carbon theme)`
  4. `themes.png`: `Match Windows, Light, Dark, or one of six colour themes (Quest here)`
- **Search terms** (up to 7): `duplicate photos`, `duplicate videos`, `duplicate finder`, `disk cleanup`, `photo cleanup`, `NPU`, `developer cleanup`.
- **Copyright and trademark info** (a licence notice, so it names the code Heiward includes): `© 2026 Jeremy Collier. Includes code from Video Duplicate Finder (© 0x90d and contributors), under the AGPL v3.`
- **Additional license terms:** `Heiward is free software under the GNU Affero General Public License v3: https://www.gnu.org/licenses/agpl-3.0.html. Its source code is at https://github.com/Jcollier0120/Heiward.`

**Submission options:**
- **Why it needs `runFullTrust`** (a restricted capability):
  ```
  Heiward is a desktop app (full trust). It scans the user's fixed drives for duplicate photos and videos, schedules its scans with Task Scheduler, moves the files the user picks to the Recycle Bin, and serves its review page to the user's browser on 127.0.0.1 only.
  ```
- **Notes for certification:**
  ```
  Heiward's window is a page in the default browser, served by Heiward on http://127.0.0.1:18484. No account or sign-in is needed.

  1. Start Heiward from the Start menu. The page opens with first-run setup.
  2. Pick where the AI runs (the NPU when the PC has one, otherwise the graphics card or the processor) and how hard scans work, then start. Setup downloads the AI components (ONNX Runtime, a small image model and a smaller text-reading model from GitHub and NuGet; about 215 MB more for the graphics card), so the PC needs internet access.
  3. The first scan starts by itself (unless "Only when I press Scan now" was chosen: then Scan now starts it); its progress is on the page. With few photos on the PC it finds little: copy a photo to a second folder to see a set of duplicates. Check a copy and move it to the Recycle Bin.
  4. "hei" in a terminal is the command line (hei --help).
  ```

## Trying a build locally

With Developer Mode on (**Settings > System > For developers**), register an unpacked package without signing it:

```
Add-AppxPackage -Register artifacts\store\layout-x64\AppxManifest.xml
```

Use `layout-arm64` on an Arm PC. To remove it: `Get-AppxPackage TheNexus.Heiward | Remove-AppxPackage`. Removing it deletes its storage (the AI components and the setup marker), so the next install runs setup again.

- **A new build of an installed copy:** stop its processes and copy the files over the registered folder. It runs the new files at once.
- **A changed manifest:** Windows re-registers it only under a higher version. Raise the fourth number in the registered copy's `AppxManifest.xml` (1.6.0.1 for 1.6.0). Store packages keep it at 0.

## How the Store version runs

`StorePackage.IsPackaged` tells Heiward it runs from the package: `GetCurrentPackageFamilyName` names Heiward's package family, and the exe is in the package's folder.

- **Another app's identity:** a process can get the identity of the packaged app that started it, and its environment. Settings > Apps starts the GitHub copy's uninstall that way.
  - The uninstall would see Settings' package family (`windows.immersivecontrolpanel_cw5n1h2txyewy`) and take itself for the Store version. It then only turned the scans off, and sent you back to Settings.
  - In that environment, registry changes stay in Settings' private view of HKCU. So do those of every program started from it, `reg.exe` included.
  - So the uninstall hands over to a one-time task, `\Heiward (<account>)\Uninstall`. Task Scheduler starts it outside any package; that run removes Heiward and the task.
- **Its tasks:** each Windows account's are in a Task Scheduler folder of its own, `\Heiward (<account>)`, named after the account's profile folder, as Castellan names each program's: Task Scheduler's names are the PC's, not each account's. The Store updates Heiward without its install, so a Store version's tasks of an older name (`\Heiward\Scan`, or `\Heiward\<user>\Scan` where another account held that) move once its page is up, and until then are still found by that name. Only this account's own move, by the user the task runs as: another account's are never touched.

- **First run:** it happens on the review page, because a Store install has no console (`StoreSetup`).
  - **The NPU:** when setup finds one this version supports, it shows an "NPU detected" card with the NPU's name, the chip's name as Windows lists it, and that the AI runs there.
  - **Where the AI runs:** the NPU (recommended) when there is one, the graphics card, or the processor. Picking the GPU or CPU next to an NPU brings up advice against it.
  - **When to scan:** every 6 hours on AC power, or only on Scan now. Asked when the AI runs on the GPU or CPU; on the NPU, scans run hourly.
  - **How hard scans work:** asked on every PC.
    - **In the background:** Windows' efficiency mode, low priority. Slower.
    - **At full speed:** as many cores as it takes, at normal priority.
  - **A copy from GitHub:** when one is installed, and isn't Castellan's (below), a checked box removes it. The page says why: the Microsoft Store keeps this version up to date by itself.
    - The removal takes the copy's processes, shortcuts, notification name, `heiward:` links, Apps & Features entry and folder.
    - A one-time task, `\Heiward (<account>)\Remove GitHub copy`, deletes the registry keys with `reg.exe`, then itself. The package's registry changes stay inside the package: its view of HKCU shows them gone while the user's keys stay. So do the changes of every program it starts, so `reg.exe` started from the package wouldn't do. Task Scheduler starts its tasks outside it.
    - A `Heiward.lnk` is deleted only when it names the GitHub copy's folder: the Store version's desktop shortcut has the same name.
    - Settings, the report and the history stay: the Store version uses them.
    - It runs after the AI components were copied from that folder, and before the Store version's tasks take over the same names.

  The page then runs `hei install --yes` with the answers, shows its output, and switches to the home page once the first scan starts (or, with scans only on demand, once it is set up: no scan starts until Scan now). The GitHub installer asks the same speed question in its console.
- **Castellan's copy:** Castellan installs Heiward from GitHub and keeps it up to date itself, so when the copy from GitHub is Castellan's (Manor's `agents.json` employs `heiward`, and the first of that entry's `paths.hei` that exists is the copy's `hei.exe`), the Store version stands aside (`CastellanCopy`). Its page says Castellan already keeps Heiward on this PC and up to date, links to that copy's page, and says this app can be uninstalled in **Settings > Apps**. It removes nothing and sets nothing up (`hei install` refuses), so its tasks never replace that copy's; and its page is on a free port of its own, never stops that copy's, and stops once nobody looks at it.
- **The review page's port:** both versions use it. When a GitHub copy's page answers there (its ping doesn't say `"store":true`), the Store version stops that copy first, so its own page, and its setup, is the one that opens. Never Castellan's copy (above).
- **The installer:** the package is the install.
  - There's no copy to `%LOCALAPPDATA%\Programs`, no shortcuts, no notification name and no Apps & Features entry: the package has all of those.
  - The AI components are copied from a GitHub copy's folder when there is one, otherwise downloaded. FFmpeg is in the package already.
  - The text-reading model (PaddleOCR's PP-OCR, about 4 MB, Apache-2.0, from the manor's public releases, `ocr-model-v2`) is downloaded with them, not packed, like the image model: it runs on the ONNX Runtime the AI components bring and sits beside them with its license and notice, and a new version of it needs no new package. Until it's there, pictures are judged by their look alone, as before.
  - `hei uninstall` stops the scheduled scans and points to **Settings > Apps**.
- **Storage:** the package's folder is read-only.
  - The AI components and the setup marker go in the package's own storage, `%LOCALAPPDATA%\Packages\TheNexus.Heiward_mcanr0hfqkj1g\LocalCache`, which Windows removes with the app.
  - Settings, the report, the history and thumbnails stay in `%LOCALAPPDATA%\Heiward`, on purpose. They're shared with a GitHub copy, so moving to the Store keeps them, and they outlive an uninstall, as they do after `hei uninstall` without `--purge`.
- **Scheduled tasks:**
  - They run the `hei` alias, not the package's `hei.exe`.
  - Uninstalling an MSIX runs none of Heiward's code. So each task first checks through cmd that the alias still exists, and deletes itself when it doesn't.
- **Notifications:** sent under the package's own app ID, `<PackageFamilyName>!Heiward`, which already has the name and logo.

A GitHub copy kept alongside uses the same task names: whichever set up last runs the scheduled scans.

## Not tried yet

**A Store install.** The package has only run registered from a build folder, which is writable and unsigned. From the Store it runs from `WindowsApps`, read-only and signed by the Store. The private-audience submission ([Releasing](#releasing), step 2) is the first time it does.

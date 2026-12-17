# Copyright (C) 2026 Jeremy Collier. Part of Heiward, under the GNU Affero General Public License (see LICENSE).
#
# Heiward's Dev Drives job: wins back the space a Dev Drive's (or any expandable virtual disk's) file holds on its
# host drive beyond what the drive uses. Windows never shrinks those files by itself.
#
# Heiward writes this script, VhdNative.cs and plan.json into %ProgramFiles%\Heiward\Dev Drives when the person turns
# the job on (one Windows prompt), where only administrators and SYSTEM can change them. Everything it runs as SYSTEM
# is in that folder: it reads nothing a user can write. It compacts only the disks plan.json lists, the ones the
# person saw on the card and said yes to.
#
#   -Mode SetUp    (Heiward's setup, as administrator, also when it updates these files): builds its helpers (the native
#                  code, and the services' program, from the files beside it), registers "Get ready", then arms as below.
#   -Mode Arm      ("Get ready", as SYSTEM, daily; the person's Heiward may start it, nothing more; and Heiward's setup, as
#                  administrator, when the person chooses how often on its page): puts back anything a run left undone,
#                  measures what each disk can really give back (below), then arms the next shutdown or restart if enough
#                  could come back (Arm-Wait: whenever it can, unless the person chose to wait days between runs, or the
#                  last runs didn't work): plans a step for each disk, starts a service for each, and registers the
#                  one-time task for the next start of Windows. Turned off on Heiward's page (plan.json's off), it only
#                  puts back and disarms.
#   -Mode Shutdown (step <Step>'s service, as SYSTEM, as Windows shuts down or restarts, once everyone has signed out;
#                  Windows waits for it, and asks the steps one after another): that step's disk: trim its free space
#                  while attached, detach it, attach it read-only, compact it, detach it, attach it again as Windows had
#                  it. The first step to run starts the run, the last finishes it and disarms. Stops compacting
#                  $ShutdownMinutes after the run started, the drive put back first. As a step ends, it names the next
#                  step's service for the screen (Name-Next).
#   -Mode Boot     (that task, as SYSTEM, as Windows starts): puts back what a run cut short left undone (the power went
#                  mid-run, say). It never compacts as Windows starts: someone may sign in any moment, and their drives
#                  must be there. If Windows shut down without the run (the power went), it waits for the next shutdown
#                  or restart, up to maxTries times.
#   -Mode Repair   puts back AutoAttachVirtualDisks entries and attaches approved disks that aren't (and Fast Startup, the
#                  detailed status messages and the services, when nothing is armed).
#   -Mode Remove   (turning it off, as administrator): repairs, puts Fast Startup and the detailed status messages back,
#                  then removes the services, both tasks and this folder.
#   -Mode Measure  prints the attached virtual disks as JSON (block by block too, as administrator).
#
# What can come back: a disk's file holds it in blocks (32 MB for a Dev Drive), and a compaction gives back only blocks
# the file has let go of, and it lets go only of a block a single trim covers whole. On this job's first PC a run that
# promised 50 GB ("the file minus what's used") won back 9.7: some of that space lay in blocks holding data too (ReFS
# spreads what it writes), and most of the rest in free blocks ReFS's own trims never covered whole (they come in
# pieces at its 64 MB bands, which a Dev Drive's partition, 16 MB in, lays across half its blocks). So the job:
#   - reads each volume's map of the clusters it uses and the disk's map of the blocks its file holds (as SYSTEM:
#     Heiward's page can't), counts the blocks the file holds that hold no data (VhdNative.cs's MeasureBlocks), and
#     decides, promises and times everything by those (Measure-Blocks); state.json's blocks keeps what it found;
#   - trims exactly those blocks itself, one a range, while a file of its own holds the free space (Trim-Free).
#
# Why as Windows shuts down: as Windows starts, a person signing in within half a minute (a PIN, a face) beat the run
# every time, and nothing on Windows Home holds the sign-in screen for it (a startup script needs Group Policy's script
# extension, which Home leaves out). As Windows shuts down or restarts, everyone has signed out already, and Windows waits
# for a service that asks (SERVICE_CONTROL_PRESHUTDOWN, as it does for its own updates) on every edition. The services,
# HeiwardDevDrives1, 2, ... (one program, HeiwardDevDrives.exe, built from service.cs at setup), are there only while a
# run is armed.
#
# What the screen says meanwhile: with "Display highly detailed status messages" on (VerboseStatus), Windows shows the
# name of the service it asks as it shuts down, as it asks it, and keeps it while it waits; a name changed while it waits
# never reaches the screen. Windows waits for the services listed in PreshutdownOrder one after another (Windows Update's
# first). So while a run is armed, each disk has a service of its own, listed in order at the end of PreshutdownOrder,
# whose name is its step's line (Step-Line): "Heiward is giving back Dev Drive space. Don't turn off your PC. D: Dev
# Projects (1 of 2), about 4 minutes." Each is named as the job arms, at the speed measured so far, and the next step's
# again as a step ends, at the speed just measured. Detailed status messages are on, and the names listed, only while a
# run is armed, and put back after, as Fast Startup is (below): only the job's own names are ever taken off the list.
# Tested on this job's first PC (2026-12-14): the screen showed each listed service's name, set before Windows asked it,
# for as long as Windows waited for it, and no change of name made while it waited.
#
# Never leaves a drive missing when someone signs in: no one signs in while Windows shuts down, and as Windows starts a
# sign-in that starts mid-run stops it, the disk attached again first. On any failure the disk is attached again
# read-write and its AutoAttachVirtualDisks entry put back.
#
# A shutdown starts it too, not only a restart. With Windows' Fast Startup on, Shut down only hibernates Windows' own
# session and the next start resumes it: no boot, so the task wouldn't run. While the task is armed, Fast Startup is
# paused (HiberbootEnabled 0), and put back once nothing is armed any more: the run done, failed or given up, the job
# disarmed, repaired or turned off. Only what the job changed is put back: Fast Startup that was off is never touched,
# and a value someone set in the meantime is left as they set it.
param(
	[ValidateSet('SetUp', 'Arm', 'Shutdown', 'Boot', 'Repair', 'Remove', 'Measure')]
	[string]$Mode = 'Boot',
	[string]$Folder = $PSScriptRoot,
	# The step a service runs as Windows shuts down (the Shutdown mode): 1 for the first.
	[int]$Step = 1,
	# Tests on scratch disks only: a file whose being there stands for someone signing in, in place of Windows' sessions.
	[string]$SignInFile = ''
)

$ErrorActionPreference = 'Stop'
# This job's version. Heiward reads it here and in the copy it carries, and offers to update an older job on this PC
# (2: a shutdown starts it too; 3: it runs as Windows shuts down or restarts, once everyone has signed out; 4: it goes by
# what can really come back, its files' blocks that hold no data, and notes that for the page; 5: each step measures its
# disk before it compacts it, so its trim takes those blocks: 4's steps didn't, and fell back to the file system's trim;
# 6: no fixed wait of 3 days between runs, but the person's choice on Heiward's page (whenever enough can come back, at
# most every 1 to 7 days, or off), and a wait after runs that didn't work).
$JobVersion = 6
# How often (plan.json's everyDays and off, which Heiward's setup writes as administrator when the person chooses on its
# page; read here as data, and range-checked: Plan-Every). A plan of version 1, from an older Heiward, always said 3 days,
# the fixed wait it had then: none now.
$MostEveryDays = 7
$OldEveryDays = 3
$PlanVersion = 2
# The most the job waits after runs in a row that didn't work (Back-Off-Days).
$MostBackOffDays = 7
$AutoAttach = 'HKLM:\SYSTEM\CurrentControlSet\Control\AutoAttachVirtualDisks'
# The services Windows waits for as it shuts down, a step each: this and the step's number (HeiwardDevDrives1, 2, ...),
# all the program built into this folder at setup (service.cs).
$ServiceName = 'HeiwardDevDrives'
$ServiceExe = Join-Path $Folder 'HeiwardDevDrives.exe'
# Where Windows keeps PreshutdownOrder: the services it waits for one after another as it shuts down.
$OrderKey = 'HKLM:\SYSTEM\CurrentControlSet\Control'
# How each step's line, its service's name, begins (Step-Line).
$Showing = "Heiward is giving back Dev Drive space. Don't turn off your PC."
# A run as Windows shuts down stops compacting this long after it started, the drive put back first (Windows waits up to
# 20 minutes for each step: service.cs's WaitMinutes).
$ShutdownMinutes = 10
# How long a disk takes, in seconds for each gigabyte it gives back, until a run here measured its own (DevDrives.cs's
# SecondsPerGB): what the screen says is left, and the card how much longer a shutdown takes. This job's first PC
# (2026-12-15): 148 s for 8.00 GB and 29 s for 1.72 GB, about 18 s a gigabyte.
$SecondsPerGB = 20
$LeastSeconds = 30
# Where Windows keeps Fast Startup's switch (HiberbootEnabled: 1 on, 0 off).
$PowerKey = 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power'
# Where Windows keeps "Display highly detailed status messages" (VerboseStatus: 1 on; 0 or none, off).
$PolicyKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
$PlanFile = Join-Path $Folder 'plan.json'
$StateFile = Join-Path $Folder 'state.json'
$RunningFile = Join-Path $Folder 'running.json'
$BackupFile = Join-Path $Folder 'backup.json'
$LogFile = Join-Path $Folder 'log.txt'
$RunsKept = 20
# Free on each volume while its free space is trimmed (and 2% of it, when more).
$KeepFreeBytes = 1GB

function Now { (Get-Date).ToUniversalTime() }
function Iso([datetime]$t) { $t.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ') }

function Log([string]$line) {
	try {
		if ((Test-Path $LogFile) -and (Get-Item $LogFile).Length -gt 1MB) {
			$keep = Get-Content $LogFile -Tail 2000
			Set-Content -Path $LogFile -Value $keep -Encoding UTF8
		}
		Add-Content -Path $LogFile -Value ("{0} [{1}] {2}" -f (Iso (Now)), $Mode, $line) -Encoding UTF8
	} catch { }
}

function Read-Json([string]$path) {
	if (-not (Test-Path -LiteralPath $path)) { return $null }
	try { return Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json } catch { Log "can't read ${path}: $($_.Exception.Message)"; return $null }
}

function Write-Json([string]$path, $value) {
	$tmp = "$path.tmp"
	[IO.File]::WriteAllText($tmp, (ConvertTo-Json -InputObject $value -Depth 8), (New-Object Text.UTF8Encoding $false))
	Move-Item -LiteralPath $tmp -Destination $path -Force
}

# The native code as setup built it (VhdNative-<its source's hash>.dll), so a run starts without compiling it first; the
# source itself, compiled now, when there's no such build of it.
function Native-Dll {
	$sha = [Security.Cryptography.SHA256]::Create()
	try { $hash = -join @($sha.ComputeHash([IO.File]::ReadAllBytes((Join-Path $Folder 'VhdNative.cs'))) | Select-Object -First 8 | ForEach-Object { $_.ToString('x2') }) }
	finally { $sha.Dispose() }
	return Join-Path $Folder "VhdNative-$hash.dll"
}

function Load-Native {
	if ('HeiVhd.Disks' -as [type]) { return }
	try {
		$dll = Native-Dll
		if (Test-Path -LiteralPath $dll) { Add-Type -Path $dll; return }
	} catch { Log "the native code as built didn't load: $($_.Exception.Message)" }
	Add-Type -Path (Join-Path $Folder 'VhdNative.cs') -IgnoreWarnings
}

# As Windows shuts down (the Shutdown mode), no one is signed in, and no one can sign in until it starts again.
$script:ShuttingDown = $false
# When a run as Windows shuts down stops compacting; never for one as Windows starts.
$script:Until = [datetime]::MaxValue

function Test-SignedIn {
	if ($script:ShuttingDown) { return $false }
	if ($SignInFile) { return (Test-Path -LiteralPath $SignInFile) }
	return ([HeiVhd.Native]::SignedIn().Count -gt 0)
}

function Test-OutOfTime { return (Get-Date) -gt $script:Until }

function Same([string]$a, [string]$b) { return [string]::Equals($a, $b, [StringComparison]::OrdinalIgnoreCase) }

# ---------------------------------------------------------------- the plan and the state

function Load-Plan {
	$plan = Read-Json $PlanFile
	if (-not $plan -or -not $plan.disks) { throw "no plan in $Folder" }
	return $plan
}

function Load-State {
	$s = Read-Json $StateFile
	if (-not $s) { $s = [pscustomobject]@{} }
	foreach ($name in 'armedUtc', 'armedBytes', 'armedFiles', 'tries', 'lastRunUtc', 'misses', 'missedUtc', 'runs', 'fastStartupWas', 'fastStartupPausedUtc', 'detailsSetUtc', 'detailsWas', 'ranAtShutdownUtc', 'steps', 'run') {
		if (-not ($s.PSObject.Properties.Name -contains $name)) { $s | Add-Member -NotePropertyName $name -NotePropertyValue $null }
	}
	if (-not ($s.PSObject.Properties.Name -contains 'blocks')) { $s | Add-Member -NotePropertyName 'blocks' -NotePropertyValue @() }
	if ($null -eq $s.tries) { $s.tries = 0 }
	if ($null -eq $s.misses) { $s.misses = 0 }
	if ($null -eq $s.runs) { $s.runs = @() }
	return $s
}

function Save-State($s) { Write-Json $StateFile $s }

function Add-Run($s, $run) {
	$s.runs = @(@($run) + @($s.runs) | Select-Object -First $RunsKept)
	Save-State $s
}

# ---------------------------------------------------------------- how often

# The days the job waits after a run before it arms again, as the person chose on Heiward's page (DevDrives.cs's Every):
# plan.json's everyDays, a whole number from 0 (whenever enough can come back) to $MostEveryDays; anything else counts as
# the nearest of those. A plan an older Heiward wrote (version 1: every Heiward wrote its version) always said
# $OldEveryDays, the fixed wait it had then: none now. A plan set to 0 by hand meant none too.
function Plan-Every($plan) {
	$days = 0
	try { $days = [int]$plan.everyDays } catch { $days = 0 }
	$version = $PlanVersion
	if ($null -ne $plan.version) { try { $version = [int]$plan.version } catch { $version = $PlanVersion } }
	if ($version -lt $PlanVersion -and $days -eq $OldEveryDays) { return 0 }
	return [int][math]::Max(0, [math]::Min($MostEveryDays, $days))
}

# Turned off on Heiward's page (plan.json's off, true and nothing else): the job neither arms nor runs, set up still.
function Plan-Off($plan) { return ($plan.off -is [bool]) -and $plan.off }

# How long the job waits after the last of <misses> runs in a row that didn't work (DevDrives.cs's BackOffDays): a day,
# then 2, 4, and at most $MostBackOffDays. A drive that can't be compacted isn't tried at every shutdown.
function Back-Off-Days([int]$misses) {
	if ($misses -le 0) { return 0 }
	return [int][math]::Min($MostBackOffDays, [math]::Pow(2, [math]::Min($misses - 1, 3)))
}

function Days-Text([int]$days) { if ($days -eq 1) { return 'a day' } else { return "$days days" } }

# Why the job doesn't arm now, although enough could come back: a run under the person's days ago (Plan-Every), or runs
# that didn't work lately (Back-Off-Days). Nothing when it may arm.
function Arm-Wait($plan, $s) {
	$every = Plan-Every $plan
	if ($every -gt 0 -and $s.lastRunUtc) {
		try {
			if (((Now) - [datetime]::Parse([string]$s.lastRunUtc).ToUniversalTime()).TotalDays -lt $every) { return "the last run was under $(Days-Text $every) ago" }
		} catch { }
	}
	$misses = 0
	try { $misses = [int]$s.misses } catch { $misses = 0 }
	if ($misses -gt 0 -and $s.missedUtc) {
		$wait = Back-Off-Days $misses
		try {
			if (((Now) - [datetime]::Parse([string]$s.missedUtc).ToUniversalTime()).TotalDays -lt $wait) {
				return "$(if ($misses -eq 1) { 'the last run' } else { "the last $misses runs" }) didn't work: it waits $(Days-Text $wait) before trying again"
			}
		} catch { }
	}
	return $null
}

# Notes whether <run> worked, for Arm-Wait. One that didn't (it failed, or was given up with nothing won back: out of
# time, cut short, or Windows never ran it) counts in $s.misses, and the job waits after it; one that worked, or found
# nothing to do, clears them. One that tries again at the next shutdown or restart, still armed, leaves them as they
# are: maxTries counts those.
function Note-Miss($s, $run, [bool]$disarm) {
	$won = [long]$run.wonBytes -gt 0
	if ($run.outcome -eq 'failed' -or ($disarm -and -not $won -and ($run.outcome -eq 'stopped' -or $run.outcome -eq 'waited'))) {
		$s.misses = [int]$s.misses + 1
		$s.missedUtc = $run.endedUtc
		Log "that's $([int]$s.misses) run$(if ([int]$s.misses -ne 1) { 's' }) in a row that didn't work: it waits $(Days-Text (Back-Off-Days ([int]$s.misses))) before arming again"
	}
	elseif ($run.outcome -eq 'done' -or $run.outcome -eq 'skipped' -or $won) { $s.misses = 0; $s.missedUtc = $null }
}

# ---------------------------------------------------------------- Fast Startup

# HiberbootEnabled as Windows has it: 1 on, 0 off, null when it isn't there.
function Get-FastStartup {
	try { return [int](Get-ItemProperty -LiteralPath $PowerKey -Name HiberbootEnabled -ErrorAction Stop).HiberbootEnabled } catch { return $null }
}

function Set-FastStartup([int]$value) {
	Set-ItemProperty -LiteralPath $PowerKey -Name HiberbootEnabled -Value $value -Type DWord
}

# Pauses Fast Startup while the job is armed, so a shutdown boots Windows afresh and the task runs. The state notes it
# first: a step cut short between the two then leaves Fast Startup as it was, which Resume-FastStartup leaves alone.
function Pause-FastStartup($s) {
	if ($null -ne $s.fastStartupWas) { return } # paused already, by this job: whatever it is now is the person's
	$was = Get-FastStartup
	if ($was -ne 1) { return } # off (or never set): nothing to pause
	$s.fastStartupWas = $was
	$s.fastStartupPausedUtc = Iso (Now)
	Save-State $s
	try { Set-FastStartup 0; Log 'paused Fast Startup until the run, so a shutdown starts it too' }
	catch { Log "couldn't pause Fast Startup: $($_.Exception.Message)" }
}

# Puts back what Pause-FastStartup changed, and only that: a value someone set meanwhile stays. Fast Startup is set back
# first, then the note cleared: cut short between the two, the next call finds it on and only clears the note.
function Resume-FastStartup($s) {
	if ($null -eq $s.fastStartupWas) { return }
	$now = Get-FastStartup
	if ($now -eq 0) {
		try { Set-FastStartup ([int]$s.fastStartupWas); Log 'Fast Startup is back as it was' }
		catch { Log "couldn't put Fast Startup back: $($_.Exception.Message)"; return }
	} else { Log "Fast Startup was changed meanwhile ($(if ($null -eq $now) { 'removed' } else { $now })): left as it is" }
	$s.fastStartupWas = $null
	$s.fastStartupPausedUtc = $null
	Save-State $s
}

# Paused exactly while the task is armed: a job armed before it paused Fast Startup gets it paused, and a run that
# never came (the task gone, nothing to arm) puts it back.
function Sync-FastStartup($s, [bool]$armed) {
	if ($armed) { Pause-FastStartup $s } else { Resume-FastStartup $s }
}

# ---------------------------------------------------------------- what the screen says as Windows shuts down

# VerboseStatus as Windows has it: 1 on, 0 off, null when it isn't there (off).
function Get-Details {
	try { return [int](Get-ItemProperty -LiteralPath $PolicyKey -Name VerboseStatus -ErrorAction Stop).VerboseStatus } catch { return $null }
}

# Turns on "Display highly detailed status messages" while the job is armed, so the screen names the service Windows waits
# for, whose name is its step's line. Noted first, as Fast Startup is: only what the job changed is put back.
function Show-Details($s) {
	if ($s.detailsSetUtc) { return } # on already, by this job: whatever it is now is the person's
	$was = Get-Details
	if ($was -eq 1) { return } # on already, by the person
	$s.detailsWas = $was
	$s.detailsSetUtc = Iso (Now)
	Save-State $s
	try {
		if (-not (Test-Path -LiteralPath $PolicyKey)) { New-Item -Path $PolicyKey -Force | Out-Null }
		Set-ItemProperty -LiteralPath $PolicyKey -Name VerboseStatus -Value 1 -Type DWord
		Log 'turned on detailed status messages until the run, so the screen says how it goes'
	} catch { Log "couldn't turn on detailed status messages: $($_.Exception.Message)" }
	try { if ([int](Get-ItemProperty -LiteralPath $PolicyKey -Name DisableStatusMessages -ErrorAction Stop).DisableStatusMessages -eq 1) { Log 'status messages are turned off on this PC: the screen won''t say how the run goes' } } catch { }
}

# Puts back what Show-Details changed, and only that: the value it had, or none; a value someone set meanwhile stays.
function Hide-Details($s) {
	if (-not $s.detailsSetUtc) { return }
	$now = Get-Details
	if ($now -eq 1) {
		try {
			if ($null -eq $s.detailsWas) { Remove-ItemProperty -LiteralPath $PolicyKey -Name VerboseStatus -ErrorAction Stop }
			else { Set-ItemProperty -LiteralPath $PolicyKey -Name VerboseStatus -Value ([int]$s.detailsWas) -Type DWord }
			Log 'detailed status messages are back as they were'
		} catch { Log "couldn't put detailed status messages back: $($_.Exception.Message)"; return }
	} else { Log "detailed status messages were changed meanwhile ($(if ($null -eq $now) { 'removed' } else { $now })): left as they are" }
	$s.detailsWas = $null
	$s.detailsSetUtc = $null
	Save-State $s
}

function Sync-Details($s, [bool]$armed) {
	if ($armed) { Show-Details $s } else { Hide-Details $s }
}

# How long a disk takes, in seconds for each gigabyte it gives back: at the speed this PC's runs measured (each disk that
# gave back a gigabyte or more, its seconds for what it gave back; the disks of the run working now too), else
# $SecondsPerGB. A compaction moves a block from the file's end into each block given back: its time goes with what it
# gives back, not with the file's size. As DevDrives.cs's Rate, for the card.
function Get-Rate($s) {
	$done = @(@(@($s.run) + @($s.runs) | Where-Object { $_ }) | ForEach-Object { @($_.disks) } | Where-Object { $_ -and $_.outcome -eq 'done' -and [double]$_.seconds -gt 0 -and [long]$_.wonBytes -ge 1GB })
	if (-not $done.Count) { return [double]$SecondsPerGB }
	$seconds = ($done | Measure-Object seconds -Sum).Sum
	$gb = ($done | Measure-Object wonBytes -Sum).Sum / 1GB
	return [double]($seconds / $gb)
}

# About how long a disk takes: what it can give back (Blocks) at <rate>, never less than $LeastSeconds.
function Estimate-Seconds($d, [double]$rate) { return [math]::Max([double]$LeastSeconds, $rate * $d.WinBytes / 1GB) }

# How long a step takes, as the screen says it.
function Time-Text([double]$seconds) {
	if ($seconds -lt 60) { return 'less than a minute' }
	$m = [int][math]::Ceiling($seconds / 60)
	if ($m -eq 1) { return 'about a minute' }
	return "about $m minutes"
}

# The name of the service of step <i> (from 0) of <count>, which the screen shows while Windows waits for it: that it's
# Heiward, not to turn off the PC, which drive, and about how long the step takes (<seconds>; none: it only finishes up).
# Windows allows a service's name 256 characters: a long drive name is cut.
function Step-Line([string]$name, [int]$i, [int]$count, $seconds) {
	$tail = if ($count -gt 1) { " ($($i + 1) of $count), " } else { ', ' }
	$tail += if ($null -eq $seconds) { 'finishing up.' } else { "$(Time-Text $seconds)." }
	$room = 255 - $Showing.Length - 1 - $tail.Length
	if ($name.Length -gt $room) { $name = $name.Substring(0, [math]::Max(1, $room - 3)) + '...' }
	return "$Showing $name$tail"
}

# A disk as the screen names it: its drive letters and label ("D: Dev Projects"), else its file's name.
function Disk-Name($d) {
	$desc = Describe-Disk $d
	$name = (@(@($desc.letters | ForEach-Object { $_.TrimEnd('\') }) -join ', ') + @($desc.label) | Where-Object { $_ }) -join ' '
	if (-not $name) { $name = [IO.Path]::GetFileNameWithoutExtension($d.File) }
	return $name
}

# The run's steps, a disk each, in Get-Worth's order (the most to win back first): its file, its name, and about how long
# it takes at the speed measured so far.
function Plan-Steps($s, $worth) {
	$rate = Get-Rate $s
	$s.steps = @($worth | ForEach-Object { [pscustomobject]@{ file = $_.File; name = (Disk-Name $_); seconds = [math]::Round((Estimate-Seconds $_ $rate), 0) } })
}

# About how long step <i> (from 0) of <steps> takes, seen as the job arms: never past when the run stops compacting, and a
# minute to put the drive back; none when the steps before it take all that time (it only finishes up then).
function Step-Seconds($steps, [int]$i) {
	$before = 0.0
	for ($j = 0; $j -lt $i; $j++) { $before += [double]$steps[$j].seconds }
	$left = $ShutdownMinutes * 60 - $before
	if ($left -le 0) { return $null }
	return [math]::Min([double]$steps[$i].seconds, $left + 60)
}

# As a step ends, Windows' next service gets its line, for the screen as Windows asks it: at the speed this run measured
# too, never past when the run stops compacting; "finishing up" when it won't compact (the run stopped, out of time, or
# its disk not worth it now).
function Name-Next($s, [int]$next) {
	$steps = @($s.steps | Where-Object { $_ })
	if ($next -ge $steps.Count) { return }
	$st = $steps[$next]
	$seconds = $null
	if ($s.run.outcome -ne 'stopped' -and @($s.run.files | Where-Object { Same $_ $st.file }).Count -and -not (Test-OutOfTime)) {
		$d = @(Measure-Blocks $s @(Get-Attached | Where-Object { Same $_.File $st.file })) | Select-Object -First 1
		if ($d) { $seconds = [math]::Min((Estimate-Seconds $d (Get-Rate $s)), ($script:Until - (Get-Date)).TotalSeconds + 60) }
	}
	Set-StepName $next (Step-Line $st.name $next $steps.Count $seconds)
}

# The person's Heiward is gone (uninstalled): nothing is left to show the job's results, so the job goes too.
function Test-HeiwardGone($plan) {
	if (-not $plan.heiward) { return $false }
	foreach ($exe in @($plan.heiward)) { if (Test-Path -LiteralPath $exe) { return $false } }
	return $true
}

# ---------------------------------------------------------------- the disks

function Get-Attached { return @([HeiVhd.Disks]::Attached()) }

function Is-Approved($plan, [string]$file) {
	foreach ($f in @($plan.disks)) { if (Same $f $file) { return $true } }
	return $false
}

# Measures which blocks of each of <disks> hold data (Blocks: what a compaction can really give back, WinBytes), and
# notes it in state.json's blocks for Heiward's page, which can't read a volume's map itself. Returns <disks>. A disk
# whose map can't be read has nothing to give back (WinBytes 0), so it isn't compacted: nothing is promised for it.
function Measure-Blocks($s, $disks) {
	$kept = @(@($s.blocks) | Where-Object { $_ })
	foreach ($d in @($disks)) {
		if (-not $d) { continue }
		$e = 0
		$ok = $false
		try { $ok = [HeiVhd.Disks]::MeasureBlocks($d, [ref]$e) } catch { $e = -1; Log "measuring $($d.File) went wrong: $($_.Exception.Message)" }
		$kept = @($kept | Where-Object { -not (Same $_.file $d.File) })
		if ($ok) {
			$b = $d.Blocks
			$kept += [pscustomobject]@{ file = $d.File; fileBytes = [long]$d.FileBytes; usedBytes = [long]$d.UsedBytes; dataBytes = [long]$b.DataBytes; freeBytes = [long]$d.WinBytes; blockBytes = [long]$b.BlockBytes; heldBlocks = [long]$b.HeldBlocks; mapped = [bool]$b.Mapped; measuredUtc = (Iso (Now)); error = 0 }
			if ($b.HeldBlocks -lt 0) { Log "the disk of $($d.File) didn't say which blocks its file holds: going by the file's size" }
			elseif (-not $b.Mapped) { Log "$($b.DataUnheld) blocks of $($d.File) hold data its file doesn't hold: its volume's map isn't laid out as its disk, so its blocks aren't trimmed through the disk" }
		}
		else {
			Log "couldn't read which blocks of $($d.File) hold data: $(if ($e -eq -1) { 'an answer that didn''t add up' } else { [HeiVhd.VirtualDiskFile]::Message($e) })"
			$kept += [pscustomobject]@{ file = $d.File; fileBytes = [long]$d.FileBytes; usedBytes = [long]$d.UsedBytes; dataBytes = 0L; freeBytes = 0L; blockBytes = 0L; measuredUtc = (Iso (Now)); error = $e }
		}
	}
	$s.blocks = @($kept)
	return @($disks)
}

# The disks attached now, the approved ones measured block by block (Measure-Blocks).
function Measure-Attached($plan, $s) {
	$attached = @(Get-Attached)
	[void](Measure-Blocks $s @($attached | Where-Object { $_.Expandable -and -not $_.System -and (Is-Approved $plan $_.File) }))
	return $attached
}

# The approved disks attached now that are worth compacting: expandable, not Windows' own, with enough to give back
# (WinBytes: whole blocks holding no data, as Measure-Blocks found them); and only those on a host drive where together
# they reach the bar (lower when the host drive is low on space).
function Get-Worth($plan, $attached) {
	$fit = @($attached | Where-Object { $_.Expandable -and -not $_.System -and (Is-Approved $plan $_.File) -and $_.WinBytes -ge [long]$plan.minDiskBytes })
	$chosen = @()
	foreach ($group in ($fit | Group-Object HostVolume)) {
		$d0 = $group.Group[0]
		$low = $d0.HostTotalBytes -gt 0 -and (100.0 * $d0.HostFreeBytes / $d0.HostTotalBytes) -lt [double]$plan.lowHostPercent
		$bar = if ($low) { [long]$plan.lowHostWorthBytes } else { [long]$plan.worthBytes }
		$sum = ($group.Group | Measure-Object WinBytes -Sum).Sum
		if ($sum -ge $bar) { $chosen += $group.Group }
	}
	return @($chosen | Sort-Object WinBytes -Descending)
}

function Describe-Disk($d) {
	$letters = @()
	foreach ($v in $d.Volumes) { foreach ($p in $v.Paths) { if ($p.Length -eq 3) { $letters += $p } } }
	$label = ($d.Volumes | ForEach-Object { $_.Label } | Where-Object { $_ } | Select-Object -First 1)
	return [pscustomobject]@{ file = $d.File; letters = @($letters); label = [string]$label }
}

function Volumes-Of($d) {
	return @($d.Volumes | ForEach-Object { [pscustomobject]@{ guid = $_.Guid; paths = @($_.Paths) } })
}

# ---------------------------------------------------------------- AutoAttachVirtualDisks

function Read-AutoAttach {
	$entries = @()
	if (-not (Test-Path $AutoAttach)) { return $entries }
	foreach ($key in Get-ChildItem $AutoAttach) {
		$values = @()
		foreach ($name in $key.GetValueNames()) {
			$values += [pscustomobject]@{ name = $name; kind = $key.GetValueKind($name).ToString(); data = $key.GetValue($name, $null, 'DoNotExpandEnvironmentNames') }
		}
		$entries += [pscustomobject]@{ key = $key.PSChildName; values = @($values) }
	}
	return $entries
}

function Path-Of($entry) {
	foreach ($v in @($entry.values)) { if ($v.name -eq 'Path') { return [string]$v.data } }
	return ''
}

# Keeps every entry Windows has now, and those of the approved disks it had before (an entry a detach removed stays
# here to be put back).
function Backup-AutoAttach($plan) {
	$now = @(Read-AutoAttach)
	$old = Read-Json $BackupFile
	$kept = @($now)
	if ($old) {
		foreach ($e in @($old.entries)) {
			if (-not ($now | Where-Object { $_.key -eq $e.key }) -and (Is-Approved $plan (Path-Of $e))) { $kept += $e }
		}
	}
	Write-Json $BackupFile ([pscustomobject]@{ savedUtc = (Iso (Now)); entries = @($kept) })
	return $kept
}

# Puts back the entry of each of <files> (disks a run of this job detached) that's gone or changed: never one the
# person removed themselves. Returns the files whose entry was put back.
function Restore-AutoAttach($plan, $files) {
	$backup = Read-Json $BackupFile
	$restored = @()
	if (-not $backup) { return $restored }
	$now = @(Read-AutoAttach)
	foreach ($e in @($backup.entries)) {
		$file = Path-Of $e
		if (-not (Is-Approved $plan $file)) { continue }
		if (-not (@($files) | Where-Object { Same $_ $file })) { continue }
		$have = $now | Where-Object { $_.key -eq $e.key } | Select-Object -First 1
		if ($have -and (Same (Path-Of $have) $file)) { continue }
		try {
			if (-not (Test-Path $AutoAttach)) { New-Item -Path $AutoAttach -Force | Out-Null }
			$path = Join-Path $AutoAttach $e.key
			if (-not (Test-Path $path)) { New-Item -Path $path -Force | Out-Null }
			foreach ($v in @($e.values)) {
				New-ItemProperty -Path $path -Name $v.name -Value $v.data -PropertyType $v.kind -Force | Out-Null
			}
			Log "put back AutoAttachVirtualDisks\$($e.key) for $file"
			$restored += $file
		} catch { Log "couldn't put back AutoAttachVirtualDisks\$($e.key) for ${file}: $($_.Exception.Message)" }
	}
	return $restored
}

# ---------------------------------------------------------------- attaching

# Attaches a disk read-write for good (as Windows had it at boot), unless it's attached already, and waits for its
# volumes to come back; mounts a drive letter again where Windows didn't. Returns what came back and what didn't.
function Attach-Again([string]$file, $volumes) {
	$err = 0
	$attachedNow = @(Get-Attached | Where-Object { Same $_.File $file })
	if (-not $attachedNow) {
		for ($try = 1; $try -le 3; $try++) {
			$f = [HeiVhd.VirtualDiskFile]::Open($file, [ref]$err)
			if ($f) {
				try { $err = $f.Attach([HeiVhd.VirtualDiskFile]::AttachPermanent) } finally { $f.Dispose() }
				if ($err -eq 0) { break }
			}
			Log "attaching $file again failed (try $try): $([HeiVhd.VirtualDiskFile]::Message($err))"
			Start-Sleep -Seconds (2 * $try)
		}
	}
	$missing = @()
	$deadline = (Get-Date).AddSeconds(90)
	foreach ($v in @($volumes)) {
		while ((-not [HeiVhd.Native]::PathsOf($v.guid).Count -and -not (Test-VolumeAnswers $v.guid)) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
		foreach ($p in @($v.paths)) {
			$deadlineP = (Get-Date).AddSeconds(15)
			while (-not (Has-Path $v.guid $p) -and (Get-Date) -lt $deadlineP) { Start-Sleep -Milliseconds 500 }
			if (-not (Has-Path $v.guid $p) -and $p.Length -eq 3) {
				$rc = [HeiVhd.Native]::MountAt($p, $v.guid)
				Log "mounted $($v.guid) at $p again: $(if ($rc -eq 0) { 'done' } else { [HeiVhd.VirtualDiskFile]::Message($rc) })"
			}
			if (-not (Has-Path $v.guid $p)) { $missing += $p }
		}
		if (-not (Test-VolumeAnswers $v.guid)) { $missing += $v.guid }
	}
	$ok = (@(Get-Attached | Where-Object { Same $_.File $file }).Count -gt 0) -and $missing.Count -eq 0
	return [pscustomobject]@{ ok = $ok; missing = @($missing); error = $err }
}

function Has-Path([string]$guid, [string]$path) {
	foreach ($p in [HeiVhd.Native]::PathsOf($guid)) { if (Same $p $path) { return $true } }
	return $false
}

function Test-VolumeAnswers([string]$guid) {
	$t = 0L; $f = 0L
	return [HeiVhd.Native]::Space($guid, [ref]$t, [ref]$f)
}

function Has-AutoAttach([string]$file) {
	foreach ($e in @(Read-AutoAttach)) { if (Same (Path-Of $e) $file) { return $true } }
	return $false
}

# Approved disks that aren't attached although they should be: the one a run of this job was working on when it
# stopped (running.json), and those Windows attaches at boot (an AutoAttachVirtualDisks entry). One the person
# detached themselves, with its entry gone, stays as they left it.
function Attach-Missing($plan, $ours) {
	$attached = Get-Attached
	$running = Read-Json $RunningFile
	$done = @()
	foreach ($file in @($plan.disks)) {
		if ($attached | Where-Object { Same $_.File $file }) { continue }
		$mine = [bool](@($ours) | Where-Object { Same $_ $file })
		if (-not $mine -and -not (Has-AutoAttach $file)) { continue }
		if (-not (Test-Path -LiteralPath $file)) { Log "$file isn't there to attach"; continue }
		$volumes = @()
		if ($running -and (Same $running.file $file)) { $volumes = @($running.volumes) }
		$back = Attach-Again $file $volumes
		Log "attached $file again: $(if ($back.ok) { 'done' } else { 'missing ' + ($back.missing -join ', ') })"
		$done += $file
	}
	return $done
}

# Puts back what a run of this job left undone: its disk's AutoAttachVirtualDisks entry, and the disk attached.
function Repair($plan) {
	$running = Read-Json $RunningFile
	$ours = @()
	if ($running -and $running.file) { $ours += [string]$running.file }
	$restored = @(Restore-AutoAttach $plan $ours)
	$attached = @(Attach-Missing $plan $ours)
	if ($running) {
		$still = @(Get-Attached | Where-Object { Same $_.File $running.file })
		if ($still.Count) { Remove-Item -LiteralPath $RunningFile -Force -ErrorAction SilentlyContinue }
	}
	return [pscustomobject]@{ restored = $restored; attached = $attached }
}

# ---------------------------------------------------------------- one disk

# Has the disk let go of its blocks that hold nothing. A file takes the volume's free space for an instant, never
# written, so nothing else can have it; the blocks it covers whole are trimmed through the volume, block by block.
# ReFS's own trims, of that file (FSCTL_FILE_LEVEL_TRIM) or Windows' retrim, come in pieces a virtual disk can't let
# go of whole blocks for: on this PC's first run they freed 8 of 26 GB, on a scratch Dev Drive 2 of 29 blocks and
# none. They're the fallback, for a disk whose blocks can't be measured (or whose volume's map isn't laid out as it).
# A disk that comes here unmeasured is measured now (its volumes aren't locked: ReFS won't give a locked one's map), and
# a fallback always says why: on 1.12.6's first run, its disks came unmeasured, and won 0.53 of 28 GB without a word.
function Trim-Free($d) {
	if (-not $d.Blocks) {
		$e = 0
		$ok = $false
		try { $ok = [HeiVhd.Disks]::MeasureBlocks($d, [ref]$e) } catch { $e = -1 }
		Log "$($d.File) came to its trim unmeasured: $(if ($ok) { "measured now, $([math]::Round($d.WinBytes / 1GB, 2)) GB in blocks holding no data" } else { "couldn't measure it ($(if ($e -eq -1) { 'an answer that didn''t add up' } else { [HeiVhd.VirtualDiskFile]::Message($e) }))" })"
	}
	$block = if ($d.Blocks -and $d.Blocks.Mapped) { [long]$d.Blocks.BlockBytes } else { 0L }
	if ($block -le 0) { Log "$($d.File): $(if (-not $d.Blocks) { 'its blocks weren''t measured' } elseif ($d.Blocks.HeldBlocks -lt 0) { 'its disk didn''t say which blocks its file holds' } else { 'its volume''s map isn''t laid out as its disk' }), so the file system trims it, not whole blocks" }
	foreach ($v in $d.Volumes) {
		$f = [HeiVhd.Native]::Flush($v.Guid)
		if ($f -ne 0) { Log "flushing $($v.Guid): $([HeiVhd.VirtualDiskFile]::Message($f))" }
		$e = 0
		$blocks = -1L
		$t = [Diagnostics.Stopwatch]::StartNew()
		$trimmed = 0L
		try { $trimmed = [HeiVhd.Native]::TrimFreeSpace($v.Guid, $KeepFreeBytes, $block, [ref]$blocks, [ref]$e) } catch { Log "trimming $($v.Guid) went wrong: $($_.Exception.Message)" }
		$took = [math]::Round($t.Elapsed.TotalSeconds, 1)
		if ($trimmed -gt 0 -and $blocks -ge 0) { Log "trimmed $blocks whole blocks ($([math]::Round($blocks * $block / 1GB, 2)) GB) of free space on $($v.Guid) in $took s"; continue }
		if ($block -gt 0) { Log "couldn't trim whole blocks on $($v.Guid)$(if ($e) { ': ' + [HeiVhd.VirtualDiskFile]::Message($e) }): the file system's trim instead" }
		if ($trimmed -gt 0) { Log "the file system trimmed $([math]::Round($trimmed / 1GB, 2)) GB of free space on $($v.Guid) in $took s"; continue }
		Log "the file system didn't trim $($v.Guid)$(if ($e) { ': ' + [HeiVhd.VirtualDiskFile]::Message($e) }): retrimming instead"
		$target = if ($v.Paths.Count) { $v.Paths[0] } else { $v.Guid }
		try {
			$p = Start-Process -FilePath (Join-Path $env:windir 'System32\defrag.exe') -ArgumentList "`"$($target.TrimEnd('\'))`"", '/L' -WindowStyle Hidden -PassThru
			if (-not $p.WaitForExit(15 * 60 * 1000)) { $p.Kill(); Log "retrim of $target took over 15 minutes: stopped" }
			else { Log "retrimmed ${target}: exit $($p.ExitCode)" }
		} catch { Log "retrim of $target failed: $($_.Exception.Message)" }
	}
}

function Result($d, [string]$outcome, [string]$why, [long]$after, [datetime]$t0) {
	$desc = Describe-Disk $d
	return [pscustomobject]@{
		file = $d.File; letters = $desc.letters; label = $desc.label
		beforeBytes = [long]$d.FileBytes; afterBytes = $after; wonBytes = [math]::Max(0L, [long]$d.FileBytes - $after)
		seconds = [math]::Round(((Get-Date) - $t0).TotalSeconds, 1); outcome = $outcome; why = $why
	}
}

function Compact-Disk($plan, $d) {
	$t0 = Get-Date
	$volumes = Volumes-Of $d
	Log "compacting $($d.File): $([math]::Round($d.FileBytes / 1GB, 2)) GB, $([math]::Round($d.SlackBytes / 1GB, 2)) GB more than its volumes use, $([math]::Round($d.WinBytes / 1GB, 2)) GB of it in blocks holding no data"

	# Only a volume nothing has a file open on is worked on: else the disk is left as it is. Dismounted here, it's
	# mounted afresh at once, and ReFS gives up what it deleted lazily (a big file's space) for the trim.
	foreach ($v in $volumes) {
		$h = $null
		for ($try = 0; $try -lt 10 -and -not $h; $try++) {
			$h = [HeiVhd.Native]::LockAndDismount($v.guid)
			if (-not $h) { Start-Sleep -Seconds 3 }
		}
		if (-not $h) {
			Log "$($v.guid) is in use: $($d.File) left as it is"
			return Result $d 'skipped' 'Something was using the drive, so it was left as it was.' $d.FileBytes $t0
		}
		$h.Dispose()
	}

	Trim-Free $d
	if (Test-SignedIn) { return Result $d 'stopped' 'Someone signed in before it began.' $d.FileBytes $t0 }

	# Detached only while it's locked, so nothing opens a file on it in between.
	$locks = @()
	foreach ($v in $volumes) {
		$h = $null
		for ($try = 0; $try -lt 10 -and -not $h; $try++) {
			$h = [HeiVhd.Native]::LockAndDismount($v.guid)
			if (-not $h) { Start-Sleep -Seconds 3 }
		}
		if (-not $h) {
			foreach ($l in $locks) { $l.Dispose() }
			Log "$($v.guid) is in use: $($d.File) left as it is"
			return Result $d 'skipped' 'Something was using the drive, so it was left as it was.' $d.FileBytes $t0
		}
		$locks += $h
	}

	$err = 0
	$f = [HeiVhd.VirtualDiskFile]::Open($d.File, [ref]$err)
	if (-not $f) {
		foreach ($l in $locks) { $l.Dispose() }
		Log "can't open $($d.File): $([HeiVhd.VirtualDiskFile]::Message($err))"
		return Result $d 'failed' "Windows wouldn't open the drive's file, so it was left as it was." $d.FileBytes $t0
	}

	$detached = $false
	$outcome = 'done'; $why = ''
	try {
		Write-Json $RunningFile ([pscustomobject]@{ file = $d.File; volumes = $volumes; startedUtc = (Iso (Now)) })
		$err = $f.Detach()
		foreach ($l in $locks) { $l.Dispose() }
		$locks = @()
		if ($err -ne 0) {
			Log "detaching $($d.File) failed: $([HeiVhd.VirtualDiskFile]::Message($err))"
			return Result $d 'failed' "Windows wouldn't let the drive go, so it was left as it was." $d.FileBytes $t0
		}
		$detached = $true
		Log "detached $($d.File)"

		if (Test-SignedIn) { $outcome = 'stopped'; $why = 'Someone signed in, so the drive was put back first.' }
		else {
			$err = $f.Attach([HeiVhd.VirtualDiskFile]::AttachReadOnly -bor [HeiVhd.VirtualDiskFile]::AttachNoDriveLetter)
			if ($err -ne 0) {
				Log "attaching $($d.File) read-only failed: $([HeiVhd.VirtualDiskFile]::Message($err))"
				$outcome = 'failed'; $why = "Windows wouldn't open the drive to compact it."
			}
			else {
				Log "attached $($d.File) read-only"
				$stop = [Func[bool]] { (Test-SignedIn) -or (Test-OutOfTime) }
				$err = $f.Compact($stop, $null)
				if ([HeiVhd.VirtualDiskFile]::Stopped($err) -and (Test-OutOfTime)) { $outcome = 'stopped'; $why = 'It ran out of time as Windows shut down, so it stopped and put the drive back first.'; Log "compaction of $($d.File) stopped: out of time" }
				elseif ([HeiVhd.VirtualDiskFile]::Stopped($err)) { $outcome = 'stopped'; $why = 'Someone signed in, so it stopped and put the drive back first.'; Log "compaction of $($d.File) stopped: someone signed in" }
				elseif ($err -ne 0) { $outcome = 'failed'; $why = "Windows couldn't compact the drive's file."; Log "compacting $($d.File) failed: $([HeiVhd.VirtualDiskFile]::Message($err))" }
				else { Log "compacted $($d.File)" }
				$e2 = $f.Detach()
				if ($e2 -ne 0) { Log "detaching $($d.File) after compacting: $([HeiVhd.VirtualDiskFile]::Message($e2))" }
			}
		}
	}
	catch {
		Log "compacting $($d.File) went wrong: $($_.Exception.Message)"
		$outcome = 'failed'; $why = 'Something went wrong, so the drive was put back as it was.'
	}
	finally {
		foreach ($l in $locks) { $l.Dispose() }
		$f.Dispose()
		if ($detached) {
			$back = Attach-Again $d.File $volumes
			if (-not $back.ok) {
				Log "after compacting, $($d.File) is back without $($back.missing -join ', ')"
				$outcome = 'failed'
				$why = if (@(Get-Attached | Where-Object { Same $_.File $d.File }).Count) { "The drive is back, but not everywhere it was mounted before." } else { "Windows didn't attach the drive again. It attaches it at the next restart." }
			}
			else { Log "attached $($d.File) again, its volumes where they were" }
			$restored = @(Restore-AutoAttach $plan @($d.File))
			if ($restored.Count) { Log "AutoAttachVirtualDisks put back for $($d.File)" }
			# Kept while the disk isn't back: the next Get ready, or restart, attaches it again.
			if (@(Get-Attached | Where-Object { Same $_.File $d.File }).Count) { Remove-Item -LiteralPath $RunningFile -Force -ErrorAction SilentlyContinue }
		}
		else { Remove-Item -LiteralPath $RunningFile -Force -ErrorAction SilentlyContinue }
	}
	$after = [HeiVhd.Native]::SizeOnDisk($d.File)
	if ($after -le 0) { $after = $d.FileBytes }
	$r = Result $d $outcome $why $after $t0
	Log "$($d.File): $outcome, $([math]::Round($r.wonBytes / 1GB, 2)) GB won back in $($r.seconds) s"
	return $r
}

# ---------------------------------------------------------------- the tasks

function Task-Xml([string]$description, [string]$trigger, [string]$mode, [string]$sddl, [string]$limit, [bool]$whenAvailable = $false) {
	$ps = Join-Path $env:windir 'System32\WindowsPowerShell\v1.0\powershell.exe'
	$script = Join-Path $Folder 'compact.ps1'
	$e = { param($s) [Security.SecurityElement]::Escape($s) }
	return @"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo><Author>Heiward</Author><Description>$(& $e $description)</Description><SecurityDescriptor>$sddl</SecurityDescriptor></RegistrationInfo>
  <Triggers>$trigger</Triggers>
  <Principals><Principal id="System"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <StartWhenAvailable>$(if ($whenAvailable) { 'true' } else { 'false' })</StartWhenAvailable>
    <ExecutionTimeLimit>$limit</ExecutionTimeLimit>
    <Priority>4</Priority>
  </Settings>
  <Actions Context="System">
    <Exec>
      <Command>$(& $e $ps)</Command>
      <Arguments>$(& $e "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$script`" -Mode $mode")</Arguments>
    </Exec>
  </Actions>
</Task>
"@
}

# SYSTEM and administrators may do anything with the tasks; the person's account may read them, and start "Get ready".
function Sddl($plan, [string]$userRights) {
	$users = ''
	foreach ($sid in @($plan.users)) { if ($sid -match '^S-1-5-21-[\d-]+$') { $users += "(A;;$userRights;;;$sid)" } }
	return "D:P(A;;FA;;;SY)(A;;FA;;;BA)$users"
}

# schtasks.exe, its output as text and its exit code (what it writes to stderr isn't an error of this script's).
function Schtasks {
	$ErrorActionPreference = 'Continue'
	$out = (& (Join-Path $env:windir 'System32\schtasks.exe') @args 2>&1 | ForEach-Object { "$_" }) -join ' '
	return [pscustomobject]@{ code = $LASTEXITCODE; text = $out }
}

function Register-Task([string]$name, [string]$xml) {
	$file = Join-Path $Folder ("task-" + [guid]::NewGuid().ToString('N') + '.xml')
	[IO.File]::WriteAllText($file, $xml, [Text.Encoding]::Unicode)
	try {
		$r = Schtasks /Create /TN $name /XML $file /F
		if ($r.code -ne 0) { throw "Task Scheduler refused ${name}: $($r.text)" }
	} finally { Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue }
}

function Task-Exists([string]$name) {
	return (Schtasks /Query /TN $name).code -eq 0
}

function Remove-Task([string]$name) {
	if (Task-Exists $name) { Schtasks /Delete /TN $name /F | Out-Null; Log "removed task $name" }
}

# ---------------------------------------------------------------- the service, and the helpers built at setup

# Compiles <source> into <out> (a Library or a ConsoleApplication) with Windows PowerShell's own compiler, in a process of
# its own (this one may have the native code loaded already). Written beside it first (its name ending as it does, or the
# compiler makes a library of it), then put in its place.
function Build([string]$source, [string]$out, [string]$kind) {
	$new = Join-Path (Split-Path $out -Parent) ('new-' + (Split-Path $out -Leaf))
	Remove-Item -LiteralPath $new -Force -ErrorAction SilentlyContinue
	$ps = Join-Path $env:windir 'System32\WindowsPowerShell\v1.0\powershell.exe'
	$ErrorActionPreference = 'Continue'
	$said = (& $ps -NoProfile -NonInteractive -Command { param($s, $o, $k) $ErrorActionPreference = 'Stop'; $ProgressPreference = 'SilentlyContinue'; Add-Type -Path $s -OutputAssembly $o -OutputType $k -IgnoreWarnings } -args $source, $new, $kind 2>&1 | ForEach-Object { "$_" }) -join ' '
	if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $new)) { throw "couldn't build $(Split-Path $out -Leaf): $said" }
	Move-Item -LiteralPath $new -Destination $out -Force
}

# The native code built ahead (Load-Native), and the services' program, which is replaced only while none runs
# (Sync-JobService starts them again while armed).
function Build-Helpers {
	$dll = Native-Dll
	if (-not (Test-Path -LiteralPath $dll)) { Build (Join-Path $Folder 'VhdNative.cs') $dll 'Library'; Log "built $(Split-Path $dll -Leaf)" }
	foreach ($old in @(Get-ChildItem -LiteralPath $Folder -Filter 'VhdNative-*.dll')) {
		if (-not (Same $old.FullName $dll)) { Remove-Item -LiteralPath $old.FullName -Force -ErrorAction SilentlyContinue }
	}
	Stop-JobService
	Build (Join-Path $Folder 'service.cs') $ServiceExe 'ConsoleApplication'
	Log "built $(Split-Path $ServiceExe -Leaf)"
}

# sc.exe, its output as text and its exit code (as Schtasks). Not "Sc": that's Set-Content's alias.
function ScExe {
	$ErrorActionPreference = 'Continue'
	$out = (& (Join-Path $env:windir 'System32\sc.exe') @args 2>&1 | ForEach-Object { "$_" }) -join ' '
	return [pscustomobject]@{ code = $LASTEXITCODE; text = $out }
}

# The service of step <i> (from 0): HeiwardDevDrives1, 2, ...
function Step-Service([int]$i) { return "$ServiceName$($i + 1)" }

# Whether <name> is one of the job's services, by its name.
function Is-JobService([string]$name) { return $name -match "^$ServiceName\d*$" }

# The job's services there are now: its steps', and any left from an earlier plan.
function Get-JobServices { return @(Get-Service -Name "$ServiceName*" -ErrorAction SilentlyContinue | Where-Object { Is-JobService $_.Name }) }

# Names step <i>'s service <line>, which the screen shows while Windows waits for it.
function Set-StepName([int]$i, [string]$line) {
	$n = Step-Service $i
	try { Set-Service -Name $n -DisplayName $line -ErrorAction Stop; Log "named ${n}: $line" } catch { Log "couldn't name ${n}: $($_.Exception.Message)" }
}

# Registers step <i>'s service, named <line>, as one Windows starts only when asked (Sync-JobService has it start with
# Windows while armed): this folder's program, told its step.
function Register-StepService([int]$i, [string]$line) {
	$n = Step-Service $i
	$bin = '"' + $ServiceExe + '" ' + ($i + 1)
	if (Get-Service -Name $n -ErrorAction SilentlyContinue) {
		$path = (Get-ItemProperty -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Services\$n" -Name ImagePath -ErrorAction SilentlyContinue).ImagePath
		if (Same $path $bin) { return }
		Remove-StepService $n
	}
	New-Service -Name $n -BinaryPathName $bin -DisplayName $line -StartupType Manual `
		-Description 'Wins back the space one of your Dev Drives'' files holds beyond what it uses, as Windows shuts down or restarts once everyone has signed out: Windows waits for it, and its name says what it''s doing. It''s there only while that''s due, and goes with Heiward''s Dev Drives job.' | Out-Null
	Log "registered the service $n"
}

function Stop-StepService([string]$n) {
	$svc = Get-Service -Name $n -ErrorAction SilentlyContinue
	if (-not $svc -or $svc.Status -eq 'Stopped') { return }
	if ($svc.Status -eq 'Running') { ScExe stop $n | Out-Null }
	$deadline = (Get-Date).AddSeconds(30)
	while ((Get-Date) -lt $deadline) {
		$svc.Refresh()
		if ($svc.Status -eq 'Stopped') { return }
		Start-Sleep -Milliseconds 300
	}
	Log "the service $n didn't stop"
}

# Every one of the job's services stopped, so that their program can be replaced (Build-Helpers).
function Stop-JobService { foreach ($svc in Get-JobServices) { Stop-StepService $svc.Name } }

# Stops the service and removes it. One stopping already is a step of a run as Windows shuts down: never stopped from
# within, it goes once it ends.
function Remove-StepService([string]$n) {
	$svc = Get-Service -Name $n -ErrorAction SilentlyContinue
	if (-not $svc) { return }
	if ($svc.Status -eq 'Running') { Stop-StepService $n }
	$r = ScExe delete $n
	if ($r.code -eq 0) { Log "removed the service $n" } else { Log "couldn't remove the service ${n}: $($r.text)" }
}

# Windows' PreshutdownOrder: the services it waits for one after another as it shuts down, before the others.
function Get-Order { return @((Get-ItemProperty -LiteralPath $OrderKey -Name PreshutdownOrder -ErrorAction SilentlyContinue).PreshutdownOrder | Where-Object { $_ }) }

# The job's services listed at the end of PreshutdownOrder in their steps' order: exactly <names>, none when nothing is
# armed. Only the job's own names are ever added or taken off; every other stays as it is, in its place. Checked at
# every arm and repair, in case an update of Windows wrote the list afresh.
function Sync-Order([string[]]$names) {
	$order = @(Get-Order)
	$want = @(@($order | Where-Object { -not (Is-JobService $_) }) + @($names | Where-Object { $_ }))
	if (($order -join "`n") -ceq ($want -join "`n")) { return }
	try {
		if ($want.Count) { Set-ItemProperty -LiteralPath $OrderKey -Name PreshutdownOrder -Value ([string[]]$want) -Type MultiString -ErrorAction Stop }
		else { Remove-ItemProperty -LiteralPath $OrderKey -Name PreshutdownOrder -ErrorAction Stop }
		Log "PreshutdownOrder is $(if ($want.Count) { $want -join ', ' } else { 'gone: it held only the job''s services' })"
	} catch { Log "couldn't change PreshutdownOrder: $($_.Exception.Message)" }
}

# Exactly while armed: a service for each planned step, named for the screen, started now and with Windows so that it
# hears Windows shutting down, and listed at the end of PreshutdownOrder in order; else none, and none listed.
function Sync-JobService([bool]$armed) {
	$steps = @()
	if ($armed) {
		$steps = @((Load-State).steps | Where-Object { $_ })
		if (-not $steps.Count) { Log 'nothing planned for the run: no service until the job arms again' }
	}
	$names = @()
	for ($i = 0; $i -lt $steps.Count; $i++) {
		$n = Step-Service $i
		$line = Step-Line $steps[$i].name $i $steps.Count (Step-Seconds $steps $i)
		try {
			Register-StepService $i $line
			$svc = Get-Service -Name $n -ErrorAction Stop
			if ($svc.Status -ne 'StopPending' -and $svc.DisplayName -cne $line) { Set-StepName $i $line }
			if ($svc.StartType -ne 'Automatic') { Set-Service -Name $n -StartupType Automatic }
			if ($svc.Status -eq 'Stopped') { Start-Service -Name $n; Log "started $n, which runs step $($i + 1) as Windows shuts down or restarts" }
			$names += $n
		} catch { Log "couldn't set up the service ${n}: $($_.Exception.Message)" }
	}
	Sync-Order $names
	foreach ($svc in Get-JobServices) {
		if (-not ($names -contains $svc.Name)) { try { Remove-StepService $svc.Name } catch { Log "couldn't remove the service $($svc.Name): $($_.Exception.Message)" } }
	}
}

# Every service of the job's gone, and its names off PreshutdownOrder.
function Remove-JobService { Sync-JobService $false }

# ---------------------------------------------------------------- arming

function Arm-Restart($plan, $s, $worth) {
	$xml = Task-Xml 'Heiward: as Windows next starts, puts your Dev Drives back if a run as Windows shut down was cut short; and if Windows shut down without it, wins back the space their files hold beyond what they use, before anyone signs in. Removes itself.' `
		'<BootTrigger><Enabled>true</Enabled></BootTrigger>' 'Boot' (Sddl $plan 'FR') 'PT3H'
	Register-Task $plan.tasks.restart $xml
	$s.armedUtc = Iso (Now)
	$s.armedBytes = [long](($worth | Measure-Object WinBytes -Sum).Sum)
	$s.armedFiles = @($worth | ForEach-Object { $_.File })
	$s.tries = 0
	$s.ranAtShutdownUtc = $null
	$s.run = $null
	Plan-Steps $s $worth
	Save-State $s
	Log "armed for the next shutdown or restart: $([math]::Round($s.armedBytes / 1GB, 2)) GB could come back from $($s.armedFiles -join ', ')"
	Pause-FastStartup $s
	Show-Details $s
	Sync-JobService $true
}

function Disarm($plan, $s) {
	Remove-Task $plan.tasks.restart
	$s.armedUtc = $null; $s.armedBytes = $null; $s.armedFiles = $null; $s.tries = 0; $s.ranAtShutdownUtc = $null; $s.steps = $null; $s.run = $null
	Save-State $s
	Resume-FastStartup $s
	Hide-Details $s
	Sync-JobService $false
}

function Remove-All($plan) {
	Repair $plan | Out-Null
	Remove-Task $plan.tasks.restart
	# Its note goes with this folder: Fast Startup and the detailed status messages are put back first.
	try { Resume-FastStartup (Load-State) } catch { Log "couldn't put Fast Startup back: $($_.Exception.Message)" }
	try { Hide-Details (Load-State) } catch { Log "couldn't put detailed status messages back: $($_.Exception.Message)" }
	# Its program is in this folder: stopped and gone first.
	try { Remove-JobService } catch { Log "couldn't remove the service: $($_.Exception.Message)" }
	Remove-Task $plan.tasks.ready
	try {
		$svc = New-Object -ComObject Schedule.Service
		$svc.Connect()
		$folderName = Split-Path $plan.tasks.ready -Parent
		$parent = $svc.GetFolder((Split-Path $folderName -Parent))
		if ($svc.GetFolder($folderName).GetTasks(1).Count -eq 0) { $parent.DeleteFolder((Split-Path $folderName -Leaf), 0) }
	} catch { }
	Log 'removed'
	Remove-Item -LiteralPath $Folder -Recurse -Force -ErrorAction SilentlyContinue
	$parent = Split-Path $Folder -Parent
	if ((Test-Path -LiteralPath $parent) -and -not (Get-ChildItem -LiteralPath $parent -Force)) { Remove-Item -LiteralPath $parent -Force -ErrorAction SilentlyContinue }
}

# ---------------------------------------------------------------- the modes

function Do-Arm($plan) {
	$s = Load-State
	$repair = Repair $plan
	if ($repair.restored.Count -or $repair.attached.Count) { Log "put back: $(@($repair.restored + $repair.attached) -join ', ')" }
	# Turned off on Heiward's page: nothing measured or armed, and disarmed if it was (Fast Startup, the detailed status
	# messages and the services put back). Set up still: choosing how often there turns it back on.
	if (Plan-Off $plan) {
		if (Task-Exists $plan.tasks.restart) { Log 'turned off on Heiward''s page: no longer armed'; Disarm $plan $s }
		else { Log 'turned off on Heiward''s page: nothing to arm'; Sync-FastStartup $s $false; Sync-Details $s $false; Sync-JobService $false }
		return
	}
	$worth = @(Get-Worth $plan (Measure-Attached $plan $s))
	Save-State $s
	$armed = Task-Exists $plan.tasks.restart
	if (-not $worth.Count) {
		if ($armed) { Log 'not enough could come back any more: no longer armed'; Disarm $plan $s }
		else { Log 'not enough could come back: nothing to arm'; Sync-FastStartup $s $false; Sync-Details $s $false; Sync-JobService $false }
		return
	}
	# Armed already (by an older job, too): Fast Startup paused, detailed status messages on, and the steps planned afresh
	# (the disks change) with a service each, named and listed. Not armed (the task gone, a run that never came): put back.
	Sync-FastStartup $s $armed
	Sync-Details $s $armed
	if ($armed) { Plan-Steps $s $worth; Save-State $s }
	Sync-JobService $armed
	if ($armed) { Log 'armed already'; return }
	$wait = Arm-Wait $plan $s
	if ($wait) { Log "$($wait): waiting"; return }
	Arm-Restart $plan $s $worth
}

# Whether <iso> (a time the job wrote) is under an hour ago: a run as Windows shuts down is over well within that.
function Fresh($iso) {
	if (-not $iso) { return $false }
	try { return ((Now) - [datetime]::Parse([string]$iso).ToUniversalTime()).TotalMinutes -lt 60 } catch { return $false }
}

# Step <step> of a run as Windows shuts down or restarts (its disk's service; Windows waits for it, everyone signed out,
# and asks the steps one after another). The first step to run starts the run, each compacts its own disk, and the last
# finishes it. Kept in state.json between them ($s.run).
function Do-Run($plan, [int]$step) {
	$s = Load-State
	$steps = @($s.steps | Where-Object { $_ })
	$last = $step -ge $steps.Count
	# Started only while armed: armed no longer (not enough to win back since, say), nothing to do.
	if (-not (Task-Exists $plan.tasks.restart)) { Log "Windows is shutting down (step $step), and nothing is armed"; if ($last) { Sync-JobService $false }; return }
	if ($step -lt 1 -or $step -gt $steps.Count) { Log "Windows is shutting down: there's no step $step in the plan"; return }
	# Turned off on Heiward's page since it armed (choosing that disarms at once; this is in case it didn't): no run. What
	# a run cut short left is put back, and the last step disarms.
	if (Plan-Off $plan) {
		Log "Windows is shutting down (step $step), and it's turned off on Heiward's page: no run"
		if (Test-Path -LiteralPath $RunningFile) { Repair $plan | Out-Null }
		if ($last) { Disarm $plan $s }
		return
	}
	$script:ShuttingDown = $true
	if ($s.run -and -not (Fresh $s.run.startedUtc)) { Log "a run that started as Windows shut down at $($s.run.startedUtc) never finished: this is a new one"; $s.run = $null }
	if (-not $s.run) { Start-Run $plan $s }
	$script:Until = [datetime]::Parse([string]$s.run.untilUtc).ToLocalTime()

	$st = $steps[$step - 1]
	if ($s.run.outcome -ne 'done') { Log "step ${step}: the run won't compact $($st.name) ($($s.run.outcome))" }
	elseif (-not @($s.run.files | Where-Object { Same $_ $st.file }).Count) { Log "step ${step}: $($st.name) isn't worth compacting now" }
	elseif (Test-OutOfTime) {
		Log "step ${step}: out of time before $($st.name)"
		$s.run.outcome = 'stopped'; $s.run.why = 'It ran out of time as Windows shut down, so it left the next drive for next time.'
		Save-State $s
	}
	else {
		# Measured afresh (Measure-Blocks): its trim takes the blocks it found, and only those come back.
		$d = @(Measure-Blocks $s @(Get-Attached | Where-Object { Same $_.File $st.file })) | Select-Object -First 1
		if (-not $d) { Log "step ${step}: $($st.file) isn't attached" }
		else {
			Log "step ${step}: $($st.name)"
			$r = Compact-Disk $plan $d
			$s.run.disks = @(@($s.run.disks) + @($r) | Where-Object { $_ })
			# What it can give back now, for the page: next to nothing, after a whole compaction.
			[void](Measure-Blocks $s @(Get-Attached | Where-Object { Same $_.File $d.File }))
			if ($r.outcome -eq 'stopped') { $s.run.outcome = 'stopped'; $s.run.why = $r.why }
			Save-State $s
		}
	}
	if ($last) { Finish-Shutdown $plan $s }
	else { Name-Next $s $step }
}

# The first step to run as Windows shuts down starts the run: puts back what a run cut short left, and notes which disks
# are worth compacting now and when it stops compacting. When that's all (nothing worth it; or the last run was cut short,
# and putting it back is this run), the steps after it only finish up, and the last disarms.
function Start-Run($plan, $s) {
	$names = @([HeiVhd.Native]::SignedIn() | ForEach-Object { "$($_.User) (session $($_.Id))" })
	Log "Windows is shutting down: the run starts$(if ($names.Count) { ', with ' + ($names -join ', ') + ' still listed' })"
	$s.run = [pscustomobject]@{ startedUtc = (Iso (Now)); untilUtc = (Iso ((Now).AddMinutes($ShutdownMinutes))); outcome = 'done'; why = ''; disks = @(); files = @(); disarm = $false }
	# The PC restarted or shut down while a run worked, and nothing put it back since: put everything back, and that's this run.
	if (Test-Path -LiteralPath $RunningFile) {
		Log 'the last run didn''t finish: putting everything back'
		Repair $plan | Out-Null
		$s.run.outcome = 'stopped'; $s.run.why = 'The PC restarted or shut down while it worked last time. The drives were put back as they were.'; $s.run.disarm = $true
	}
	else {
		Backup-AutoAttach $plan | Out-Null
		Repair $plan | Out-Null
		$s.run.files = @(Get-Worth $plan (Measure-Attached $plan $s) | ForEach-Object { $_.File })
		if (-not $s.run.files.Count) { $s.run.outcome = 'skipped'; $s.run.why = 'Not enough could come back any more.'; $s.run.disarm = $true }
	}
	Save-State $s
}

# The last step finishes the run (or the next start of Windows does, when the last step didn't come): every entry of a
# disk it worked on put back, its result noted, and disarmed, unless it tries again at the next restart or shutdown.
function Finish-Shutdown($plan, $s) {
	$r = $s.run
	$run = [pscustomobject]@{ startedUtc = $r.startedUtc; endedUtc = $null; seconds = 0; at = 'shutdown'; outcome = [string]$r.outcome; why = [string]$r.why; wonBytes = 0L; disks = @($r.disks | Where-Object { $_ }) }
	# Every entry of a disk this run worked on is there again, or put back now.
	$restored = @(Restore-AutoAttach $plan @($run.disks | ForEach-Object { $_.file }))
	if ($restored.Count) { Log "AutoAttachVirtualDisks put back after the run for $($restored -join ', ')" }

	$run.wonBytes = [long](($run.disks | Measure-Object wonBytes -Sum).Sum)
	$failed = @($run.disks | Where-Object { $_.outcome -eq 'failed' })
	$skipped = @($run.disks | Where-Object { $_.outcome -eq 'skipped' })
	if ($run.outcome -eq 'done' -and $failed.Count) { $run.outcome = 'failed'; $run.why = $failed[0].why }
	elseif ($run.outcome -eq 'done' -and -not $run.disks.Count) { $run.outcome = 'skipped'; $run.why = 'None of the drives it was getting ready for needed it any more.' }
	elseif ($run.outcome -eq 'done' -and $skipped.Count -eq $run.disks.Count) { $run.outcome = 'skipped'; $run.why = $skipped[0].why }
	# Stopped (out of time) before anything was won: it tries again at the next restart or shutdown (up to maxTries), armed
	# (Fast Startup paused, the services there) until then.
	$again = -not $r.disarm -and $run.outcome -eq 'stopped' -and $run.wonBytes -eq 0
	if ($again) { $s.tries = [int]$s.tries + 1 }
	$disarm = -not $again -or $s.tries -ge [int]$plan.maxTries
	$s.run = $null
	# Armed still: the task as Windows starts next finds this, and doesn't count a run that didn't come.
	if (-not $disarm) { $s.ranAtShutdownUtc = Iso (Now) }
	Finish-Run $plan $s $run $disarm
}

# As Windows starts (the task, while armed, before anyone signs in): puts back what a run cut short left undone (the
# power went mid-run, say). It never compacts now: someone may sign in any moment, and their drives must be there. A
# run that didn't come as Windows shut down (the power went, or Windows didn't wait for the service) waits for the next
# shutdown or restart, up to maxTries times.
function Do-Boot($plan) {
	$s = Load-State
	$run = [pscustomobject]@{ startedUtc = (Iso (Now)); endedUtc = $null; seconds = 0; at = 'start'; outcome = 'stopped'; why = ''; wonBytes = 0L; disks = @() }
	if (Test-Path -LiteralPath $RunningFile) {
		Log 'the last run didn''t finish: putting everything back'
		Repair $plan | Out-Null
		$why = 'The PC restarted or shut down while it worked last time. The drives were put back as they were.'
		# The drives that run finished before it was cut short are noted with it.
		if ($s.run) { $s.run.outcome = 'stopped'; $s.run.why = $why; $s.run.disarm = $true; Finish-Shutdown $plan $s; return }
		$run.why = $why
		Finish-Run $plan $s $run $true
		return
	}
	# A run as Windows shut down whose last step didn't come (Windows went on without it): finished now.
	if ($s.run) {
		Log 'Windows started before the run as it shut down was finished: finishing it'
		Finish-Shutdown $plan $s
		if ($s.ranAtShutdownUtc) { $s.ranAtShutdownUtc = $null; Save-State $s }
		return
	}
	# Turned off on Heiward's page while armed: no longer, and no try counted.
	if (Plan-Off $plan) { Log 'turned off on Heiward''s page: no longer armed'; Disarm $plan $s; return }
	if ($s.ranAtShutdownUtc) {
		$s.ranAtShutdownUtc = $null
		Save-State $s
		Log 'Windows started after a run as it shut down: armed still, for the next one'
		return
	}
	$s.tries = [int]$s.tries + 1
	Log "Windows started without a run as it shut down (try $($s.tries))"
	$run.outcome = 'waited'; $run.why = 'Windows started without having run it as it shut down, so it waits for the next restart or shutdown.'
	$give = $s.tries -ge [int]$plan.maxTries
	if ($give) { $run.why = "It didn't run as Windows shut down the last $($s.tries) times, so it stopped trying for now." }
	Finish-Run $plan $s $run $give
}

# Notes the run (how long it took, from when it started), and disarms if <disarm>.
function Finish-Run($plan, $s, $run, [bool]$disarm) {
	$run.endedUtc = Iso (Now)
	try { $run.seconds = [math]::Round(((Now) - [datetime]::Parse([string]$run.startedUtc).ToUniversalTime()).TotalSeconds, 1) } catch { $run.seconds = 0 }
	if ($run.outcome -ne 'waited') { $s.lastRunUtc = $run.endedUtc }
	Note-Miss $s $run $disarm
	Add-Run $s $run
	Log "run $($run.outcome): $([math]::Round($run.wonBytes / 1GB, 2)) GB won back in $($run.seconds) s$(if ($run.why) { ' (' + $run.why + ')' })"
	if ($disarm) { Disarm $plan $s }
}

try {
	Load-Native
	if ($Mode -eq 'Measure') {
		# Block by block too, as administrator (else each disk's Blocks stays empty).
		$all = @(Get-Attached)
		foreach ($d in $all) { $e = 0; try { [void][HeiVhd.Disks]::MeasureBlocks($d, [ref]$e) } catch { } }
		ConvertTo-Json -InputObject $all -Depth 5
		exit 0
	}
	$plan = Load-Plan
	# Not as Windows shuts down: the service runs it from this folder, which goes with it. Get ready does, within a day.
	if ($Mode -ne 'Remove' -and $Mode -ne 'Shutdown' -and (Test-HeiwardGone $plan)) {
		Log 'Heiward is gone from this PC: removing the job'
		Remove-All $plan
		exit 0
	}
	switch ($Mode) {
		'SetUp' {
			Backup-AutoAttach $plan | Out-Null
			Build-Helpers
			# Once a day by itself too, so the job goes on (and goes, once Heiward is uninstalled) without Heiward's page.
			$daily = '<CalendarTrigger><StartBoundary>2026-01-01T13:00:00</StartBoundary><Enabled>true</Enabled><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay></CalendarTrigger>'
			Register-Task $plan.tasks.ready (Task-Xml 'Heiward: gets your Dev Drives ready to win back space at the next restart or shutdown, when enough can come back. Your Heiward may start it; it changes nothing else.' $daily 'Arm' (Sddl $plan 'FRFX') 'PT30M' $true)
			Log "set up for $(@($plan.disks) -join ', ')"
			Do-Arm $plan
		}
		'Arm' { Backup-AutoAttach $plan | Out-Null; Do-Arm $plan }
		'Shutdown' { Do-Run $plan $Step }
		'Boot' { Do-Boot $plan }
		'Repair' { Repair $plan | Out-Null; Sync-FastStartup (Load-State) (Task-Exists $plan.tasks.restart); Sync-Details (Load-State) (Task-Exists $plan.tasks.restart); Sync-JobService (Task-Exists $plan.tasks.restart) }
		'Remove' { Remove-All $plan }
	}
	exit 0
}
catch {
	Log "failed: $($_.Exception.Message)"
	# Whatever went wrong, no approved disk is left detached.
	try { if ($plan) { Repair $plan | Out-Null } } catch { Log "repair failed: $($_.Exception.Message)" }
	exit 1
}

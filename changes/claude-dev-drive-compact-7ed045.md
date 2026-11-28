minor: true

**Heiward wins back the space your Dev Drives' files hold beyond what the drives use, at a restart, once you turn it on.**

### What's new

- A Dev Drive kept in a virtual disk file grows as it fills, and Windows never shrinks the file when you delete things inside: the file can hold tens of gigabytes more than the drive uses. The Drives tab now shows each such drive under At a glance: what it uses, how big its file is, and how much could come back. It also warns when a drive can still grow more than the drive its file is on has free.
- When 10 GB or more could come back (4 GB when the drive the files are on is low on space), a card offers to win it back at the next restart. Nothing happens until you press Turn on, and Windows asks once for permission.
- Turned on, Heiward does it at a restart, before you sign in: each Dev Drive is trimmed, compacted and put back where it was, with the same letter and folders, in a minute or two. It runs again only when enough could come back, at most every 3 days. Use Restart, not Shut down.
- Your drives are never missing when you sign in. Signing in stops the job and puts the drive back first, and if anything goes wrong the drive is put back as it was. A drive that something has a file open on is left alone.
- The card shows when the next run is, what the last one won back and how long it took. On its own, Heiward tells you with a notification; at a manor, the staff tell you if a run fails. Turn off removes it all.
- `hei devdrives` shows the same in a terminal.

### Before you update

- Nothing: it updates itself as usual. The job stays off until you turn it on from the card.

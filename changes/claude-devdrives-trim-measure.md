**Dev Drives: the shutdown run now wins back what the card says.**

### What changed

- In the last version, the run measured what could come back but didn't use that measurement for the trim. Each drive was then trimmed the old way, and won back far less than promised: under 1 GB where the card said 28 GB.
- Each drive is now measured just before it's worked on, so the run trims exactly the free blocks it counted.
- If a drive can't be measured, the job's log now says why it used the old trim, so this can't happen silently again.

### Before you update

- An installed job is offered **Update it** on the Drives tab's card, and Windows asks for permission once. Until you update, the run keeps winning back only a little.
- If a run happened in the last 3 days, the next one waits until those 3 days are up.

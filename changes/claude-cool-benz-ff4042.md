**The Dev Drives job no longer waits 3 days between runs: it wins back space whenever enough can come back. The card lets you choose to wait up to a week between runs, or turn it off.**

### What's new

- The Dev Drives card has a **Wins back space** setting once the job is on: *whenever enough can come back* (the default), *at most once a day*, *at most every 2* to *7 days*, or *never (off)*. Changing it asks Windows once for permission, as turning the job on does, and the job follows it straight away.
- *Never (off)* keeps the job set up but stops it: anything waiting for your next shutdown or restart is called off at once, Fast Startup and the detailed status messages go back as they were, and the card says it's off. Choose how often again to turn it back on, with nothing to set up.
- `hei devdrives --every` does the same in a terminal: `0` to `7`, or `off`.

### What changed

- There's no fixed wait between runs any more. Whenever enough can come back (10 GB on a drive, or 4 GB when that drive is under 15% free), the job gets ready for your next shutdown or restart after you've signed out.
- After a run that didn't work, the job waits before trying again, so a drive that can't be compacted isn't tried at every shutdown: a day after the first, then 2, 4, and at most 7 days if it keeps not working. A run that works clears that.
- **Turn off** on the card is now **Remove it**, so it isn't mixed up with the new *never (off)*. It still takes the job off your PC: its services, tasks and folder.

### Before you update

- If you've turned the Dev Drives job on, its card says **A newer job comes with this Heiward** after this update. Press **Update it**, or choose how often, which updates it in the same step (Windows asks once for permission). Until then, the job keeps waiting 3 days between runs, and the card says so. Once it's updated, it wins back space whenever enough can come back, unless you choose otherwise.

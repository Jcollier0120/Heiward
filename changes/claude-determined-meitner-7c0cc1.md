**The Dev Drives job now runs as Windows shuts down or restarts, after you've signed out. The screen shows how it's going, and the card says beforehand how much longer it will take.**

### What's new

- The Dev Drives card says ahead of time how much longer your next shutdown or restart will take, for example "about 5 minutes longer". The estimate comes from how fast earlier runs on your PC went.
- While the job works, the screen says so, much like Windows' own updates: *Heiward is giving back Dev Drive space. Don't turn off your PC.*, followed by which drive it's on, how far along it is and about how long is left. To show this, Heiward turns on Windows' **Display highly detailed status messages** while a run is due, and turns it back off afterwards. If you had already turned it on yourself, it stays on.

### What changed

- The job used to run as Windows started, before you signed in. Signing in within half a minute, which a PIN, a face or a fingerprint makes easy, stopped it every time. Now it runs as Windows shuts down or restarts, after you've signed out, and Windows waits for it. No one can sign in meanwhile, so how quickly you sign in no longer matters, and you never have to wait at the sign-in screen.
- It never compacts as Windows starts. If Windows shut down without letting it run (the power went, say), it puts your drives back as Windows starts and tries again at your next shutdown or restart.
- It does this with a small service of its own, **Heiward Dev Drives**, which runs only while a run is due and does nothing until then. It works on Windows Home and Pro.
- Runs start faster: the job builds what it needs once, when it's set up, instead of at every run.

### Before you update

- If you've turned the Dev Drives job on, its card says **A newer job comes with this Heiward** after this update. Press **Update it** (Windows asks once for permission) to have it run as Windows shuts down. Until you do, it keeps running as Windows starts, as before, and signing in stops it.

**The Dev Drives job now runs as Windows shuts down or restarts, once you've signed out, so signing in quickly can't stop it.**

### What changed

- The Dev Drives job used to win back your Dev Drives' space as Windows started, before anyone signed in. Signing in within half a minute, which a PIN, a face or a fingerprint makes easy, stopped it every time. It now runs as Windows shuts down or restarts, after you've signed out, and Windows waits for it: shutting down takes a minute or two longer the time it's due. No one can sign in meanwhile, so how quickly you sign in no longer matters.
- It does this with a small service of its own, **Heiward Dev Drives**, which runs only while a run is due and does nothing until then. Windows Home and Pro both wait for it.
- If Windows shuts down without giving it the chance (the power goes, say), it still puts your drives back as Windows starts, and tries then, as before.
- Its runs start faster: the job builds what it needs once, when it's set up, instead of at every run.
- While the job set up by an older Heiward is still in place, the card asks you to wait a minute at the sign-in screen after a restart, and offers **Update it**.

### Before you update

- If you've turned the Dev Drives job on, its card says **A newer job comes with this Heiward** after this update. Press **Update it** (Windows asks once for permission) to have it run as Windows shuts down. Until you do, it runs as Windows starts, as before.

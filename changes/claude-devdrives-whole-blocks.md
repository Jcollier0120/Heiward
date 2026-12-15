**Dev Drives: Heiward now measures what can really come back, and wins back nearly all of it.**

### What changed

- On the first PC, a run promised 50 GB and won back under 10. Two things cost the rest.
  - Some of the space a Dev Drive's file doesn't use sits in 32 MB blocks that also hold data, and those can't come back.
  - Most of it sat in free blocks that Windows' own trim never released whole.
- The job now trims those free blocks itself, before it compacts. On a test drive, every free block came back, and every file on it read back unchanged.
- Once it's on, the job measures exactly which blocks can come back. The card, the tile and the "worth it" test go by that, and so does how long the shutdown screen says each drive takes. Heiward no longer promises space that can't come back.
- With the job off, the card says how much the files hold beyond what the drives use, and that some of it could come back, without a figure. The tile and notification say the same.
- The time estimate now goes by what each drive gives back, not by its file's size.

### Before you update

- An installed job is offered **Update it** on the Drives tab's card. Windows asks for permission once. Until you update, the job keeps going by the files' unused space.
- The next restart or shutdown after a run is armed may take a few minutes longer than the last one did, since it wins back more. The card says about how long.

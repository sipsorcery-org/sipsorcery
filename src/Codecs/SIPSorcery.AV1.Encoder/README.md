# SIPSorcery.AV1.Encoder

The encoder behind [`SIPSorcery.AV1`](../SIPSorcery.AV1): [av1rt](https://github.com/BorgGames/av1rt)'s
source, copied in at `6ea6799` (its 0.1.1 plus the fix below). av1rt is a safe, line by line C# port of
libaom's realtime encoder (`d03d2c63a1`, 8-bit 4:2:0), by Victor Nova.

- It is not a package of its own; its assembly ships in the `SIPSorcery.AV1` package.
- The namespace is still `Av1rt`. Don't reference the `Av1rt` package as well: every type would exist twice.
- **The fix:** libaom's nonrd skip test takes a zero mean over a block for a zero DC in every transform
  block, which leaves parts of the last frame on screen ([av1rt PR 1](https://github.com/BorgGames/av1rt/pull/1)).
- `Aom/` keeps libaom's file and function names. Changes from the C are marked `[port]`.
- Licensed as libaom is: BSD 2-Clause ([LIBAOM_LICENSE](LIBAOM_LICENSE)), with the Alliance for Open Media's patent
  licence ([LIBAOM_PATENTS](LIBAOM_PATENTS)).

Tests are in `test/SIPSorcery.AV1.UnitTest/Encoder`. The ones that compare single functions with libaom's
need native builds of it, and stay in av1rt's own repository.

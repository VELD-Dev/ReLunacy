# TODO

## Important

- [ ] **RPCS3 memory hook.** Attach to a running RPCS3 and read the game's live memory, the way
      LunaSDK's `tools/ps3mem/ps3mem.py` does (`/proc/<pid>/mem`, PS3 base found by matching the symbol file's
      `first_insn`, Linux only, read-only). In the editor:
  - Show each instance's live position and animation state in the 3D View, following the game as it plays.
  - Read any instance's live field values during gameplay, decoded with the class's `.fields` (parents
    first), in the Property Inspector beside the level file's values.
  - Match the level's instances to the live Mobys (Moby table, update object, class number at +4).
  - Never write game memory from ReLunacy; runtime writes belong to the LunaSDK loader.

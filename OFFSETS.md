# ExileRitual2: offsets to fix after a game patch

Every memory offset the plugin uses lives in `RitualOffsets.cs`. This file records what each one does, how it was verified and how to find it again. Update it every time an offset changes.

Last verified: 2026-12-15 (PoE2 0.5-era client, ExileCore2 in `D:\nigus\1.0`).

## Symptoms of a stale offset
| Symptom | Probable offset |
|---|---|
| Panel is empty, tribute is 0 or "outside 0-100000" in the log | `ContextToRitual`, `ServerDataToContext` |
| "row build failed - Value cannot be null" | `ContextToRitual` (offers vector) |
| Automation stops with "defer mode did not turn off/on" | `InventoryToDeferMode`, `WindowToDeferToggle` |
| Clicks land on the wrong button | `WindowToDeferToggle`, `WindowToPrimaryAction`, `WindowToReroll` |
| Offered counter does not match the game bar | `DeferBarToFill` |
| Item clicks or "selected" state are wrong | `ItemElementToOfferKey` |

## Table
| Constant | Value | Meaning | Status |
|---|---|---|---|
| `ServerDataToContext` | `0x60` | ServerData to the league context object | OK (verified in log 2026-12-15) |
| `ContextToRitual` | `0x88C8` | context to RitualStateOffsets (was `0x8550` before the patch, moved +0x378) | OK |
| `ItemElementToOfferKey` | `0x748` | InventoryItemView to the offer key | OK |
| `WindowToDeferToggle` | `0x318` | RitualWindow to the defer mode button | OK (element found) |
| `WindowToStatusText` | `0x340` | RitualWindow to the status line text | OK |
| `WindowToReroll` | `0x358` | RitualWindow to the reroll button | OK |
| `WindowToPrimaryAction` | `0x390` | RitualWindow to confirm defer / offer to the king | OK |
| `WindowToDeferBar` | `0x380` | RitualWindow to the audience bar | OK |
| `DeferBarToFill` | `0x308` | audience bar to a 0..1 float; times 30000 gives offered | OK (14 385 matched the game) |
| `InventoryToDeferMode` | `0x738` | VendorInventory to a byte, nonzero while defer mode is on (was `0x7C8`, moved -0x90; old offset read always true) | **NEW, to confirm in game**: probe diff showed `INV 0x738: 0 -> 1` on toggling defer mode on |
| `ContextToOfferedPool` | `0x1B0` | context to the offered tribute pool | **STALE**: returns garbage (854128288). Not relied on, only a bounded fallback |
| `OfferedPoolToTribute` | `0x3A50` | pool to offered tribute | **STALE**, same as above |

Struct layouts (`RitualStateOffsets`: `Offers` at 0x00, `Tribute` at 0x18; `RitualOfferRecord` is 0xC bytes) were not changed by the patch.

## How to find an offset again
1. **Context/ritual shift.** Open a ritual and read the log (`D:\nigus\1.0\Logs\Verbose<date>.log`). The "[ExileRitual] ... Offsets may be stale" lines say which read failed. Look for the new value of `ContextToRitual` near the old one (shifts were small, 0x300 to 0x400).
2. **Window element offsets.** Child element offsets in `RitualWindow` move together. Dump the window's children addresses and match them by text or tooltip (status line, reroll badge, bar).
3. **Flags and floats (defer mode, bar fill).** Use a snapshot diff. Take bytes of the object in state A, change one thing in the game, take state B, list differing bytes. For the defer flag, snapshot the inventory element (`RitualWindow.InventoryElement`, 0xA00 bytes) with defer mode off, toggle it by hand, snapshot again, and look for a single byte going 0 to 1. For fill floats, look for float changes in the audience bar element.
4. Put the new value in `RitualOffsets.cs` and update the table above.

## Temporary probe
`Probe.cs` (not committed to the fork, delete it when done):
- **F10**: snapshot A (defer mode off).
- **F11**: snapshot B (defer mode on) and write the diff to `D:\nigus\1.0\Plugins\Temp\ExileRitual2\probe_diff.txt`.
- `probe_log.txt` in the same folder records every change of status text, defer flag and tribute with a timestamp.

The HUD locks `ExileRitual.dll` while running, so restart the HUD to load changes.

## History
- 2026-12-15: `ContextToRitual` `0x8550` to `0x88C8`; added `DeferBarToFill`; offered counter now reads the bar fill; pool offsets marked stale; `InventoryToDeferMode` `0x7C8` to `0x738` (from probe diff, not yet confirmed by the automation).

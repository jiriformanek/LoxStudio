# Working with a house project

Open [floor.json](../examples/floor.json). **Floor** takes an array of two rooms. Each room has motion and daylight inputs. Both call **OccupiedRoom** with independent timer state. Double-click either call, change the timeout and watch the test count update. Ctrl+Z restores the original.

![Two calls share room logic and have separate inputs and outputs](floor.png)

## Edit a shared function

Open a call and select the **Inputs** or **Outputs** card. In **Details**, add a port or select one to edit its name, type and optional tooltip. Apply the edit or return to the page. Hover over the pin or its label to see its help and connections. Clearing the tooltip restores automatic help.

Every call shows the declared ports, including ports you have yet to wire. You can connect a new port on a page first. Complete its internal wiring before export. Instances with hardware bindings still need their channels assigned.

Use **Auto layout** beside **Add node** or press **Ctrl+L**. Wires route around blocks when you release a drag. **Ctrl+Z** undoes a layout change.

## Reconstruct existing logic

1. Load a native project in format 285. Open a Blueprint containing your reusable functions, or use the bundled defaults.
2. Select **Studio → Reconstruct project**. Studio searches the supplied functions and bundled lighting, shading and switch templates, then tries to draft functions for repeated patterns. It uses native port connections and settings to verify candidates. The largest matching library templates take priority.
3. Review the instances, parameters and variants. A difference can be deliberate. Studio preserves overrides instead of normalizing them. Conflicting claims on a page or reference, incomplete patterns and ambiguous matches go to the review list. That list includes failed template attempts and may mention a page matched by a different template.
4. Choose groups and open a **new document**. Save the private JSON locally. It contains device IDs and page names. Keep the original Config file as the compilation source. Existing titles are retained for these calls through `keepTitles`.
5. **Review compilation** before export. The reconstruction check requires the selected calls to compile together into a byte-identical file. This proves the initial round trip for that snapshot. It does not establish how edited logic will behave on a controller. Unmatched logic stays in the source file.

## Block library and hardware

**Studio → Block library** combines supported interfaces with the native types and connector keys discovered on the loaded pages. Search for a type or pin. **Create** emits new blocks, **Existing** uses a Config object, **Studio** expands to native logic and **Inventory** provides inspection only. Observed pins may include settings or channels outside a supported interface.

Existing controller interfaces cover room control, HVAC, energy management, meters, solar power, lighting, shade position, presence, timers, push buttons and analog helpers. The new imported controller profiles only take over explicitly wired inputs. Unmodelled calibration and device data remain in Config. The simulator exposes the new controller outputs as mocks. Studio does not infer a complete controller or protocol implementation from connector names.

**Studio → Sync hardware** compares the loaded snapshot with a newer Config file. It reports added, removed and changed devices, follows page renames by ID, and makes implicit endpoint choices explicit where they are unambiguous. It dry-runs compilation before allowing acceptance. A missing, incompatible, shared or retargeted binding requires review. Matching a title alone never switches a device. Accepting updates the editor's source snapshot and its bindings. Undo restores the JSON edits only. Use **Load project** to switch source files.

## Function code and structures

**Studio → Data types** defines reusable records in JSON. For example, enter `{"Room":{"motion":"Boolean","daylight":"Number"}}`. Records can contain other records and fixed arrays. Array lengths range from 1 to 1024. Recursive types are rejected.

**Ctrl+E** shows an editable text representation of the current function. In the example, this is equivalent to the Floor graph.

```text
input rooms Room[2]
output lights Boolean[2]
call first OccupiedRoom
call second OccupiedRoom
wire in.rooms[0].* -> first.in.room.*
wire in.rooms[1].* -> second.in.room.*
wire first.out.light -> out.lights[0]
wire second.out.light -> out.lights[1]
```

The room function can be expressed as follows.

```text
input room Room
output light Boolean
param limit Number = 40
block dark Less
  arg Input2 = $limit
block active And
block hold Monoflop
  arg Time = 30
wire in.room.daylight -> dark.in.Input1
wire in.room.motion -> active.in.I1
wire dark.out.Q -> active.in.I2
wire active.out.Q -> hold.in.InputTrigger
wire hold.out.Q -> out.light
```

Each line declares a port, parameter, block, call or wire. `arg`, `label`, `variable`, `scope`, `adopt` and `preservePaths` apply to the preceding node. Use quoted names for whitespace. A parameter without a default is required. Wildcard wires expand to individual wires, and whole-line // comments are discarded. The editor regenerates code from the graph and keeps existing positions by node ID. Use the visual sidebar for renames that should update callers automatically.

Structured fields become individual binding keys and simulation inputs. For example, `rooms[0].motion` is stored as `rooms__0__motion`. The top-level `types` map and each function's `inputGroups` and `outputGroups` store the declarations. Each leaf binds independently to hardware. Keep double underscores reserved for this representation.

## Regression tests

**Ctrl+T** opens the scenarios saved with the document. Each scenario selects a function, optional parameter overrides and optional page instance display name. Each step can restart the simulation, apply inputs together, advance by seconds and check outputs in that order. A positive `tolerance` allows numeric variation. Omitted inputs retain their previous value. Use 0 and 1 for Boolean pins.

```json
{
  "Motion in low light": {
    "function": "OccupiedRoom",
    "steps": [
      { "set": { "room__motion": 1, "room__daylight": 10 }, "expect": { "light": 1 } },
      { "set": { "room__motion": 0 }, "advance": 30, "expect": { "light": 0 } }
    ]
  }
}
```

Saved tests run after edits. Hover over the count for a summary. Use **Run tests** for the step and time of a failure. Tests can address a native pin by its expanded name, such as `root.hold.out.Q`. Tests on public outputs are more portable because optimization can remove internal pins. Simulated values are independent of live devices.

## Optimization and editing

**Studio → Optimization** compares block, wire, connector, state and import counts. These are structural estimates. Actual memory and CPU consumption depend on firmware. Optimization is opt-in. It folds constant arithmetic, simplifies Boolean expressions, shares equivalent expressions and removes unreachable pure calculations. Adopted, stateful and explicitly labelled blocks remain separate. Use the original Config project when changing optimization. Previously emitted objects are never automatically deleted.

| Shortcut | Action |
| --- | --- |
| Space | Search the node and function palette. Enter inserts the first match. |
| Shift+click or Ctrl+click | Toggle a block in the selection. Drag a selected block to move the group. |
| Left-drag on the background | Select blocks in a rectangle. Hold Shift to extend the selection. |
| Middle-drag or Alt+left-drag | Pan the canvas. |
| Ctrl+C, Ctrl+V | Copy and paste selected blocks with their internal wiring in the editor. |
| Ctrl+G | Add a comment around selected blocks. Click its heading to select the group. |
| Ctrl+R | Insert a typed reroute on a selected wire. Reroutes disappear during compilation. |
| Ctrl+L | Arrange the active graph. |
| Ctrl+F | Find and navigate to references, native blocks or instances. |
| Ctrl+B | Save the current view center or jump to a bookmark. |
| F | Fit the graph. The clickable minimap appears when content extends outside the viewport. |

## Command line

```powershell
loxstudio test floor.json
loxstudio cost floor.json
loxstudio code floor.json Floor
loxstudio read-code floor.json Floor floor.txt changed.json
loxstudio library original.Loxone
loxstudio migrate original.Loxone library.json reconstructed.json
loxstudio sync original.Loxone updated.Loxone reconstructed.json synced.json
loxstudio compile original.Loxone reconstructed.json review.Loxone
```

The CLI migration uses the supplied library and automatic discovery. The editor also includes its bundled templates. Commands that write files require a new destination. The test command returns a nonzero exit code for a failed or empty test suite. An unresolved sync conflict leaves the destination uncreated.

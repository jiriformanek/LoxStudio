# Writing a subgraph

Start with [lighting.json](examples/lighting.json). The `functions` dictionary holds reusable logic. The `instances` array maps calls to native pages. The file is read at run time, so you can keep a private copy outside the source tree.

## Change one room

In the second instance, replace `args` with the following to turn room 202 off after seven minutes and disable timeout remanence.

```json
"args": { "timeout": 420, "startDelay": 0.5, "remember": false }
```

Run `loxstudio preview lighting.json`. Find `root.timeout` on each page. The resolved `Delay` values should be 600 and 420 seconds. Preview needs only the JSON. It checks the calls, argument values and wiring. The native project is needed to check the actual devices and page contents.

## Change every instance

Edit the function's `parameters.motionPulse.default` to change the pulse width wherever the caller omits `motionPulse`. Edit the function's `wires` to change its logic. For example, to insert a reusable filter on the motion signal, add a node to `RoomLight.nodes` and replace the wire from `in.motion` with two wires through the filter. A node can invoke any function in the same file. Each call gets independent native blocks and timer state.

Here is a complete function from [activity.json](examples/activity.json). Add it as an entry inside `functions`.

```json
"Pulse": {
  "inputs": { "trigger": "Boolean" },
  "outputs": { "active": "Boolean" },
  "parameters": { "seconds": { "type": "Duration", "default": 1 } },
  "nodes": {
    "timer": { "native": "Monoflop", "args": { "Time": "$seconds" } }
  },
  "wires": [
    { "from": "in.trigger", "to": "timer.in.InputTrigger" },
    { "from": "timer.out.Q", "to": "out.active" }
  ]
}
```

A parent declares a node such as `"filter": { "call": "Pulse", "args": { "seconds": "$motionPulse" } }`. Its caller wires to `filter.in.trigger` and reads from `filter.out.active`. Use a numeric literal such as `0.75` for a fixed duration. Omit `args` to use the default. Parameters without defaults are required.

## Repeat a function on the same page

Open [stored-switch.json](examples/stored-switch.json) and load the original project. **Instances → Find matches** checks every existing PushButton2. Each match has two independent input references, one for on and one for off. Its Q output feeds a digital Memory block. Existing consumers of that memory keep their connections. The function has no separate hardware output.

![StoredSwitch with a switch and digital memory](docs/stored-switch.png)

In the block inspector, choose **Repeat** for the one native block that identifies each occurrence in the expanded function. Choose **Wired** for the connected blocks. The switch example uses `"adopt": { "wired": true, "repeat": true }` on PushButton2 and `"adopt": { "wired": true }` on Memory. Both must already exist in Config. Extra branches on a repeated block's output, ambiguous paths and incompatible memory types require review.

Choose **Select ready → Import selected**. The private blueprint records each switch's native ID in its instance anchor. The displayed number and name help distinguish rows. Identity comes from the ID, so two switches with identical titles remain independent. Regular whole-page mappings and repeated calls cannot share a page. A block or reference cannot belong to two instances on the same page.

![Multiple instances on the same Config page using fictional names](docs/stored-switch-table.png)

Search the instance table by page, switch or channel name. Filtering deselects hidden rows. The header checkbox selects visible rows. Set `remember` to `true` for remanence, `false` to disable it, or clear the override to inherit the function default. **Check all** still validates the entire program. **Apply changes** groups the edits into one undo step.

The CLI can discover and import matching instances into a new private JSON file. It reports skipped candidates and checks the combined result before writing the file.

```powershell
loxstudio import-repeated house.Loxone examples/stored-switch.json my-switches.json StoredSwitch
loxstudio compile house.Loxone my-switches.json review.Loxone
```

## Reuse the shade controls

Open [shading.json](examples/shading.json) for four editable functions. The template contains no hardware IDs or page calls. Load your original project, select **RoomShade** and choose **Instances → Find matches**. Check compatible rooms and choose **Import selected**, then **Check all** and **Apply changes**. Repeat for **GroupShade**. Save the mapped blueprint privately.

![The two ShadeButton calls, reset latch and delayed pulse in the Blueprint editor](docs/shade-buttons.png)

| Function | What it controls |
| --- | --- |
| `ShadeButton` | One button feeds a LongClick detector. Its first output drives a MultiClick detector, exposing single and double presses. |
| `ShadeButtons` | Two calls share the hold threshold and click window. A double press on down sets the latch and starts a delayed pulse. The reset input clears the latch. |
| `RoomShade` | Routes the two single presses to an existing AutoJalousie controller and binds its up and down outputs to the room's existing references. |
| `GroupShade` | Routes those same presses to an existing CentralShade controller. Config retains the group membership and output routing. |

In the original project rooms 205 and 207 use GroupShade. Rooms 206 and 208 use RoomShade. The shared hold threshold is 0.25 seconds, with a 0.35-second override on 207. Both directions use a 0.5-second click window. The delayed pulse starts after one second and lasts ten seconds. Changing `ShadeButton.pulse` affects both detectors in both directions. Check the existing long-press and double-press consumers in Config before changing a threshold, since they share these detector outputs.

The CLI can also import the four calls together. The destination must be a new file.

```powershell
loxstudio import house.Loxone examples/shading.json my-shades.json 205 GroupShade 206 RoomShade 207 GroupShade 208 RoomShade
loxstudio compile house.Loxone my-shades.json review.Loxone
```

In the block inspector choose **Wired** to match existing blocks by their connections. In JSON this is `"adopt": { "wired": true }`. Mark both ends of each distinguishing connection. The compiler traces the direction pins through the expanded function calls, so it can distinguish two identical detectors on one page. It rejects missing or ambiguous matches. Use **New** on helper nodes to generate fresh detectors, latches or timers. Shade controllers must already exist in Config.

The wrappers manage the direction triggers. Calibration, group targets, other trigger inputs, automation and downstream consumers of the latch and delayed pulse stay in the native project. Those other connections are outside the visible function.

## Ports, arguments and wires

- Identifiers are case-sensitive. Avoid dots and brackets in names. The node names `in` and `out` are reserved.
- Runtime ports carry Boolean, Number or Execution signals. See [Blueprint tools](docs/studio-tools.md) for analog blocks, variables, pulse execution, extraction and simulation. A source is `in.name` or `node.out.pin`. A destination is `out.name` or `node.in.pin`. One source can feed several destinations. Each destination has at most one driver.
- Parameters are compile-time values. Use signed decimals for `Number`, positive seconds for `Duration` and JSON `true` or `false` for `Boolean`. A string such as `"$timeout"` reads a parameter of the enclosing function.
- Each node has either `native` or `call`. Recursive calls and feedback consisting entirely of logic gates are rejected. Feedback through timers and the lighting controller is supported.

| Native block | Required inputs | Optional inputs | Output | Arguments |
| --- | --- | --- | --- | --- |
| And, Or | I1, I2 | | Q | |
| Not | I | | Q | |
| Monoflop | InputTrigger | Reset | Q | Time, optional Remanence |
| OnPulseDelay | InputTrigger[0] | InputTrigger[1], Reset | Q | Delay, Time, optional Remanence |
| LongClick, MultiClick | InputTrigger | Reset | Q1, Q2, Q3, Q4 | Max, Time, optional Remanence |
| RSFlipFlop | | InputS, InputTrigger, InputR | Q | Optional Remanence |
| PushButton2 | InputTriggerOn, InputTriggerOff | Reset, InputDisable | Q | Existing block, optional Remanence |
| Memory | Input | | Q | Existing digital memory (Tp=0) |
| AutoJalousie | InputTriggerUp, InputTriggerDown | | OutputUp, OutputDown | Existing controller |
| CentralShade | InputTriggerUp, InputTriggerDown | | OutOpen, OutClose | Existing controller |
| LightController2 | I1 | Reset | AQ1 | Uses an existing controller profile |

The two trigger slots become separate connections on a single native input. Omitted timer remanence preserves the existing setting. New timers default to non-remanent.

## Bind to Config

The visual workflow is described in [Bind hardware visually](README.md#bind-hardware-visually). The following steps also work when editing JSON directly.

1. Set up hardware and references in Config. Run `loxstudio bindings house.Loxone 103` to list references on the page. Keep the output private.
2. Add one `instances` entry for the page title. Match all input and output names to the function's ports. The binding `{ "type": "Memory", "pin": "Q" }` selects an InputRef by the referenced device type and reads its Q pin. Use `Q` or `AQ` for inputs and `I` or `AI` for outputs. For Number, select analog channels with `AQ` or `AI`. Use Event and Pulse to bridge execution pins.
3. If several references have the same type, add `"id"` with the page reference ID from `bindings`. Use a distinct reference for each port. For fan-out, bind a signal once and wire it to multiple nodes inside the function.
4. Run `loxstudio compile house.Loxone lighting.json output.Loxone`, then `loxstudio validate output.Loxone`. Use a new output name each time. Inspect the result in Config before using it on a controller.

An optional `deviceId` selects the physical or virtual endpoint. The separate `id` identifies the existing page reference to reuse. The picker supplies these IDs. For example, a lamp can target a virtual command with `{ "type": "VirtualOutCmd", "pin": "AI", "id": "<page-reference-id>", "deviceId": "<command-id>" }`. When a selected device has no page reference and no reference ID was provided, the compiler can create a reference for supported format 285 devices.

The compiler can retarget references for digital and voltage inputs, Tree sensors, 1-Wire sensors, RS485 and Modbus sensors and actuators, memory, relays, analog Tree actors, virtual inputs, HTTP input commands and virtual output commands. Other families may require existing references created in Config. Text channels are unsupported. A server or transport that groups virtual commands is not a signal. Choose the individual command.

When replacing a lamp, the compiler detaches the old actuator and connects the new one in the exported file. It rejects shared input references with unrelated consumers, outputs already driven elsewhere and duplicate explicit assignments. Compile from the original project for each revision.

## Find matching pages

Open a function, load a Config project and choose **Instances → Find matches**. The scan uses the function's expanded blocks and ports, including nested calls. It runs on the loaded snapshot. Closing the window cancels the scan.

![Find matching pages with fictional channel names](docs/find-pages.png)

- **Ready** shows the bindings, timings and inherited defaults that the editor can recover without changing the existing connections.
- **Mapped** means a function already uses the page. The bundled RoomLight example already maps 103 and 202. To try the scan from scratch, remove those two calls in the draft and run **Find matches**. Cancel the instance table to discard the experiment.
- **Review** shows missing blocks, ambiguous wiring, conflicting settings or an output shared with another candidate. Select the page to read the reason.
- **No match** includes pages without the required blocks and pages without a unique title.

Search by page, device or setting. **Select ready** checks visible candidates. Selections persist across filters and the footer counts hidden selections. **Import selected** adds the checked calls to the draft. Use **Check all** and **Apply changes** to update the blueprint in one undo step.

## Import settings from existing pages

**Instances → Import from Config** uses the current function as a template. Start with empty bindings or a complete set that identifies the existing references. The importer skips partial sets. If two inputs have identical wiring, choose the channels manually and retry. The compiler tests each row against a private copy of its page. Adding a block, changing a reference or changing a connection disqualifies that row.

The importer traces `Delay`, `Time` and explicit `Remanence` arguments through nested calls back to the corresponding top-level parameters. When two timers use `$timerPulse`, their existing pulse lengths must agree. Fixed arguments and nested defaults must already match. If an explicit row override conflicts with Config, the row stays untouched. Clear that override and retry to accept the Config value.

Use **Match wiring** if you intend to set the timings yourself. Both actions read the snapshot loaded in the editor. Neither writes to the original project.

## Existing blocks and identity

Compile from your original template when changing graph structure. Unselected blocks are retained. The compiler does not remove obsolete nodes left by an earlier export.

By default, helpers are created with stable IDs based on the page and node path. The optional `label` sets the visible title followed by the page name. New helpers use a simple grid. Existing blocks keep their positions. The lighting controller must already exist and keeps its scenes and other settings.

Use `"adopt": {}` to take over an existing helper of the same type. You can narrow the match by native `id`, `title` or timer `remanent` state. The lighting example uses remanence to distinguish its two timers. After migration the assigned label takes priority over remanence so that changing a parameter preserves timer identity. If none of the requested helper types exist, the compiler can create the set. Explicit IDs and titles must match existing objects. Partial or ambiguous matches fail.

The compiler manages the listed inputs on selected blocks and the bound outputs. It can replace or remove their connections from sources within the graph. External drivers on managed pins stop the build. Always review which existing blocks you choose to adopt.

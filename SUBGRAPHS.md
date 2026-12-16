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

## Ports, arguments and wires

- Identifiers are case-sensitive. Avoid dots and brackets in names. The node names `in` and `out` are reserved.
- Runtime ports currently carry Boolean signals. A source is `in.name` or `node.out.pin`. A destination is `out.name` or `node.in.pin`. One source can feed several destinations. Each destination has at most one driver.
- Parameters are compile-time values. Use positive seconds for `Duration` and JSON `true` or `false` for `Boolean`. A string such as `"$timeout"` reads a parameter of the enclosing function.
- Each node has either `native` or `call`. Recursive calls and feedback consisting entirely of logic gates are rejected. Feedback through timers and the lighting controller is supported.

| Native block | Required inputs | Optional inputs | Output | Arguments |
| --- | --- | --- | --- | --- |
| And, Or | I1, I2 | | Q | |
| Not | I | | Q | |
| Monoflop | InputTrigger | Reset | Q | Time, optional Remanence |
| OnPulseDelay | InputTrigger[0] | InputTrigger[1], Reset | Q | Delay, Time, optional Remanence |
| LightController2 | I1 | Reset | AQ1 | Uses an existing controller profile |

The two trigger slots become separate connections on a single native input. Omitted timer remanence preserves the existing setting. New timers default to non-remanent.

## Bind to Config

The visual workflow is described in [Bind hardware visually](README.md#bind-hardware-visually). The following steps also work when editing JSON directly.

1. Set up hardware and references in Config. Run `loxstudio bindings house.Loxone 103` to list references on the page. Keep the output private.
2. Add one `instances` entry for the page title. Match all input and output names to the function's ports. The binding `{ "type": "Memory", "pin": "Q" }` selects an InputRef by the referenced device type and reads its Q pin. Use `Q` or `AQ` for inputs and `I` or `AI` for outputs. Select pins that represent Boolean signals in your project.
3. If several references have the same type, add `"id"` with the page reference ID from `bindings`. Use a distinct reference for each port. For fan-out, bind a signal once and wire it to multiple nodes inside the function.
4. Run `loxstudio compile house.Loxone lighting.json output.Loxone`, then `loxstudio validate output.Loxone`. Use a new output name each time. Inspect the result in Config before using it on a controller.

An optional `deviceId` selects the physical or virtual endpoint. The separate `id` identifies the existing page reference to reuse. The picker supplies these IDs. For example, a lamp can target a virtual command with `{ "type": "VirtualOutCmd", "pin": "AI", "id": "<page-reference-id>", "deviceId": "<command-id>" }`. When a selected device has no page reference and no reference ID was provided, the compiler can create a reference for supported format 285 devices.

The compiler can retarget references for digital and voltage inputs, Tree sensors, 1-Wire sensors, RS485 and Modbus sensors and actuators, memory, relays, analog Tree actors, virtual inputs, HTTP input commands and virtual output commands. Other families may require existing references created in Config. Text channels are outside the Boolean signal model. A server or transport that groups virtual commands is not a signal. Choose the individual command.

When replacing a lamp, the compiler detaches the old actuator and connects the new one in the exported file. It rejects shared input references with unrelated consumers, outputs already driven elsewhere and duplicate explicit assignments. Compile from the original project for each revision.

## Import settings from existing pages

**Instances → Import from Config** uses the current function as a template. Start with empty bindings or a complete set that identifies the existing references. The importer skips partial sets. If two inputs have identical wiring, choose the channels manually and retry. The compiler tests each row against a private copy of its page. Adding a block, changing a reference or changing a connection disqualifies that row.

The importer traces `Delay`, `Time` and explicit `Remanence` arguments through nested calls back to the corresponding top-level parameters. When two timers use `$timerPulse`, their existing pulse lengths must agree. Fixed arguments and nested defaults must already match. If an explicit row override conflicts with Config, the row stays untouched. Clear that override and retry to accept the Config value.

Use **Match wiring** if you intend to set the timings yourself. Both actions read the snapshot loaded in the editor. Neither writes to the original project.

## Existing blocks and identity

Compile from your original template when changing graph structure. Unselected blocks are retained. The compiler does not remove obsolete nodes left by an earlier export.

By default, helpers are created with stable IDs based on the page and node path. The optional `label` sets the visible title followed by the page name. New helpers use a simple grid. Existing blocks keep their positions. The lighting controller must already exist and keeps its scenes and other settings.

Use `"adopt": {}` to take over an existing helper of the same type. You can narrow the match by native `id`, `title` or timer `remanent` state. The lighting example uses remanence to distinguish its two timers. After migration the assigned label takes priority over remanence so that changing a parameter preserves timer identity. If none of the requested helper types exist, the compiler can create the set. Explicit IDs and titles must match existing objects. Partial or ambiguous matches fail.

The compiler manages the listed inputs on selected blocks and the bound outputs. It can replace or remove their connections from sources within the graph. External drivers on managed pins stop the build. Always review which existing blocks you choose to adopt.

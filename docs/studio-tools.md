# Blueprint tools

See the [workspace guide](workspace.md) for whole-house reconstruction, hardware synchronization, data types, test scenarios and the text editor.

Open the **Studio** menu beside **Instances** in the Windows editor. All four commands work on the current document. Only native pattern discovery and the compilation review need a Config project.

## Run the temperature example

1. Open [comfort.json](../examples/comfort.json) and select **ComfortAlert**. The editor package also includes this file beside the executable.
2. Choose **Studio → Simulate offline → Run function**. Enter 25 for temperature, 1 for enabled and 0 for reset. Press **Apply inputs**. The correction of −0.5 gives 24.5, which exceeds the default limit of 24. The alert latches.
3. Enter 2 seconds and press **Step**. The reminder turns on for half a second. Step another 0.5 seconds to see it turn off.
4. **Restart with remanence** retains the alert. **Clear state** clears it. Apply 25 again with enabled set to 0 to see the muted pulse.
5. Double-click **notify** in the Blueprint to inspect the shared **NotifyTwice** function. It accepts a white execution wire and returns two Boolean pulses.

The example has no page bindings. To compile it, use **Instances** to assign actual Config pages and channels. Temperature requires an analog channel. Keep the demo offline until you have reviewed the output assignments.

## Extract a function

Ctrl-click blocks, then choose **Studio → Extract function**. The dialog also lets you select blocks by name. One undo restores the entire edit. For example, open [lighting.json](../examples/lighting.json) and extract **pulse**, **active**, **start** and **timeout** into **AutoOff**. Both rooms keep their independent settings.

- Each distinct source crossing the boundary gets one pin, even when it feeds several destinations. Existing arguments such as `$timeout` pass through the call. Literal settings become editable defaults.
- The replacement call uses `preservePaths` to retain the original native IDs. New calls from **Add node** have their own IDs. A conflicting ID is a validation error.
- Keep the writer and readers of a local variable together. Expand repeated array wires before extracting across them.

## Discover copies

**Studio → Find patterns** groups connected blocks by type, direction, pin and immediate neighbour. It shows wiring variants and groups occurrences by settings. These are suggestions. Different variants can have different downstream behaviour.

- In the active Blueprint, choose **Extract** to review that occurrence and its neighbours.
- With a Config project loaded, use **Draft function from first match** on a supported native group. Studio tries to infer the ports, settings and a repeat anchor. It accepts the draft only if the existing matcher recovers the wiring on a private page copy. No instances are added automatically.
- Use **Instances → Find matches** to review other occurrences and their overrides. Unsupported controllers, ambiguous wiring, extra connections and incomplete groups may require manual authoring. Match native patterns before adding Studio flow or variable instructions.

## Signal types and blocks

Select an input or output in the sidebar and choose its signal type. Use the same type at both ends of a wire.

| Wire | Use | Blocks |
| --- | --- | --- |
| Mint | Boolean conditions and digital I/O | And, Or, Not, timers, latches |
| Amber | Number, including negative values and fractions | Add, Sub, Mult, AnalogScaler, AMemory |
| White | Execution pulses inside functions | Event, Branch, Sequence, Delay, Pulse |

A **Number** parameter accepts signed decimal values. **Duration** requires positive seconds. **Boolean** accepts true or false. The editor accepts a decimal comma. JSON uses a decimal point.

**Input2** on arithmetic and comparison blocks can be a wire or a constant. A connected wire takes precedence. **Greater**, **GreaterEqual**, **Less**, **LessEqual** and **Equal** return Boolean values. **AnalogScaler** maps two input points to two output points. **AnalogThresholdTrigger** provides separate on and off thresholds and edge pulses. **ToNumber** converts a Boolean to 0 or 1.

## State and execution

Use one **Variable** writer with Set and Reset, or **NumberVariable** with Value, Write and Reset. Add any number of **ReadVariable** or **ReadNumber** nodes with the same name and scope. NumberVariable samples on the rising edge of Write. A missing writer, multiple writers or a type mismatch fails compilation.

| Scope | Sharing |
| --- | --- |
| Local | One expanded function call |
| Instance | All nested calls within a page instance |
| Global | All compiled instances, including other pages |

The compiler emits RSFlipFlop or AMemory and connects readers to the writer. Explicit **Remanence** on the writer requests retention across restarts. Global readers need their writer in the same build. Choose **All instances** in the simulator for this case.

**Event** turns a rising edge into a timed pulse. **Branch** gates the pulse using Condition and its inverse. Keep the condition stable for the whole pulse, since a change can activate both routes in succession. **Sequence** passes the first pulse through immediately and produces the second after Delay. **Delay** schedules a single pulse. **Pulse** produces a Boolean pulse for ordinary inputs. Event and Pulse bridge the hardware boundary. Execution follows native timing, with no synchronous call stack or guarantee of scan order.

## Offline simulation and review

**Run function** uses temporary parameter fields. Selecting an instance fills those fields from its overrides. **All instances** uses the saved graph values in the current document and simulates each instance together. Inputs start at zero. Apply changes together, return a trigger to zero before the next rising edge and advance time explicitly. Timed transitions between steps are processed even when their pulses finish before the displayed time.

The simulator models the expanded logic. It does not emulate firmware, actual sensor data or network traffic. LightController2, CentralShade and AutoJalousie outputs are manual mocks. Click recognition and timer behaviour are approximations. Simulated restart retains explicitly remanent stored values and clears timers and inputs.

**Studio → Review compilation** compares the generated project with the loaded snapshot. Search for a room, block, pin or value. The review lists block additions, labels, hardware bindings, defaults, inversions and wire changes. It omits raw device commands and XML formatting. The same review appears before file export and before the existing upload confirmation. Closing the review cancels the operation.

Use Config to verify newly generated blocks, timing and cross-page behaviour before use on a controller. Structural validation alone cannot verify the Miniserver runtime.

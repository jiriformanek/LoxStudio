# LoxoneStudio editor guide

## Blueprint editor

On Windows x64, run `./publish.ps1` from PowerShell to produce **Build/LoxoneStudio.exe**. It uses the .NET 10 Desktop Runtime and includes the example templates. Publishing updates only the executable. If **Home.loxstudio** sits beside it, Studio opens that workspace on startup. The workspace names the Blueprint JSON, source Config file and initial page. Keep those files together. When an **Exports** folder exists beside the source, the first export dialog opens there.

A function can wire an input straight to an output. Studio keeps both sides of the call visible. The compiler connects the source directly to the destination in Config. If a page preview fails, open the affected function in Details, correct the wiring and retry the preview. Viewing the original Config is a separate action.

### House

Open **House → Overview** in the Explorer to see levels side by side. The sample floor plans group numbered rooms by the hundreds digit. Walls, furniture, doors and window positions are illustrative. Room names and equipment come from the workspace. Click a room or garden zone to see its equipment or double-click to open its Blueprint. Use **Add or map rooms** to change the Config pages behind a room. Studio suggests garden zones from garden and irrigation page names. Under **Other pages**, use **Show in garden** to add or hide a zone.

Toggle **Hardware** to see wired input and output counts on the plan. Each local physical or virtual reference counts once, even when it feeds several pins. The selected area's panel includes unused references. Filter by name, device ID or pin, then click a row to reveal the binding in the Blueprint. The overview reads the current preview. Edit bindings in the room logic.

Add a window, light, heating controller or other item. The arrow reveals the original controller or its Blueprint. Hardware assignments and wiring belong to the room logic. **Other pages** lists shared systems and lets you link each page to several rooms. **Accessories** groups related pages and rooms, for example a car, its charging page and the garage. These shortcuts share the same logic. **Apply** keeps edits in the workspace, then **Save** writes the JSON.

### Published signals

Use **House → Published signals** to search by namespace, room, name, source or PG number. **Source →** opens the originating block. **Edit** changes the published name, namespace, room, description or connected function output. Renaming or changing to another output of the same signal type retains existing room bindings. Unlink room items and remove placed references before unpublishing.

To publish a new signal from a function, define an output inside its Blueprint and wire the source to that output. For example, connect the Memory's Q pin to a Boolean output named **state**. Select the function call on the page and use **Publish state** under **Published outputs**, or right-click the output pin. Each call chooses its own publication. Use **Individual pins** for grouped outputs. A standalone native Memory can be published using **Publish memory**. The room label helps sort choices. Every room can use the signal.

Published signals can be found directly by typing their names or descriptions in a page's Add node menu. App visibility, status-only display, room, category and other presentation properties are edited in **Native settings & app**, for every supported native block. A window can associate an existing app status under **App presentation** in Room layout independently of its Open contact logic binding.

In a function's Blueprint, right-click and choose **Published signals**, or search for the signal by name. This adds a reference to the **Published signals** card. Wire it to the function logic as an ordinary Boolean or Number source. Each function call inherits the publication by default. In the call's Details, **Published signals** offers another publication or **Individual input** to expose a pin for local wiring. An explicit connection takes priority over the default. Nested calls can use their own defaults and overrides. The compiler shares existing native references and emits the same ordinary Config connections. Function code supports `input name Boolean published publication-id` and a call's `publishedOverride name publication-id` (use an empty quoted ID for an individual input).

In **Room layout**, select a motion sensor and choose **Motion**, or select a window and choose **Open contact**. The ↗ options are published signals, with matching room numbers first. Choose the stored state for the relevant ON/OFF pair. Use **Invert signal** only if the active state is reversed. Temperature sensors accept numeric publications. Click **Apply**, then **Save**.

Use the **Motion** or **Open** Boolean output on the room Blueprint. The gold **◇ Window** pin continues to carry compile-time shading settings. To place a reference without a room symbol, right-click the page and choose **Published signals**. A binding by itself adds no logic. When wired, local connections use the source directly and cross-page connections reuse the Memory and compatible local input reference where possible. The compiler creates missing references, shares generated Memories and leaves the original source's remanence unchanged.

### Global I/O

Open **House → Global I/O**, search for a device or Config page, choose **+ Global**, give the signal a unique name and click **Apply**. You can also select an InputRef or OutputRef on a page and choose **Make global** in Details. Studio identifies the device by its Config ID, so renaming it keeps existing wires intact.

Right-click a room Blueprint and select the name under **Global I/O**. Studio reveals an existing reference on the target Config page or places an input reference linked to the same hardware or memory. A free output can move to another page and has one writer. Disconnect it and choose **Release from this page** to return it to its original page. Removing a global name leaves existing placements and wires in place.

### Native settings and app presentation

Select **Room Heating** on a room Blueprint, then open **Details → Native settings & app** and choose the room controller. Change **Heating comfort** for that room, or search for a setting by name or Config key. Hover over the label to see its meaning and units. A wired setting or one supplied by the function is read-only here. Change the wire or function argument that supplies it. To offer a setting on every call, open the function and expose that setting as a parameter.

On blocks that support **App presentation**, choose **Show in app**, set the description, room and category, and select an icon from the project. You can also set favourite status and rating. Signals with a display can have a value format and **Status only**. Selecting **App presentation** on an input or output edits the underlying signal everywhere it is used. User permissions stay in Config. See Loxone's [app configuration guide](https://www.loxone.com/enen/kb/user-interface-configuration/) for the app view.

**Apply** updates the Blueprint preview. **Reset to Config** restores the original values in the dialog. Click **Apply** to accept the reset. **Save** persists your overrides in Studio, and **Compile** includes them in the exported Config project.

### Weekly schedules

On the room Blueprint, select **Room Heating** or its native controller. In **Details → Native settings & app**, choose **Weekly schedule**. Gen 1 has separate Heating and Cooling weeks. Gen 2 has one combined week. The coloured bars mark comfort periods. Set the target temperature and check the operating mode in the controller settings. See [Loxone’s Intelligent Room Controller guide](https://www.loxone.com/enen/kb/intelligent-room-controller/) for how the controller uses comfort and eco temperatures.

Select a day, edit start and end times in 24-hour format and use **+ Add period** for a second period. To span midnight, end the first period at 24:00 and start the next day at 00:00. Use **×** to remove a period. **Mon–Fri**, **Sat–Sun** and **All days** replace those days with the selected day's periods. **Reset week** restores the selected timer from Config. **Apply** updates the Blueprint. You can undo the whole edit or save and compile it.

The same editor supports **DayTimer** on/off periods and analogue values. Edits are per native controller and weekday. Studio preserves special modes, holidays and the default outside periods. Use Config for those settings and for custom timer formats.

### App preview

Click **App preview** beside **Compile**. Studio builds an offline preview from the current Blueprint, including applied changes you haven't exported. Review **Favourites** in rating order, browse **Central**, **Rooms**, **Categories** or **All**, or search across visible controls. Select a tile to see the configured presentation and any weekly schedule. **Open Blueprint** takes you to the page block or its function call. **Edit schedule** opens its weekly editor.

Tile states and icons are illustrative. The preview uses project visibility and does not simulate individual app accounts, permissions, personalised favourites or live device values. It sends no device commands.

### Wall heating

Use **Wall Heating** for a wall heater or towel radiator. Its weekly schedule can operate independently or require the floor heating demand. Manual heating and the optional timed boost operate independently. The boost accepts a momentary request and can use a fixed duration or an external analog duration in hours. Press the request again to cancel the boost. The function can expose its start notification and its combined heater output. Select the function call in a room to edit its schedule and overrides.
### Room lighting and audio

Select **Room Lighting** on a page and set **Button contacts** (1–8) and **Lighting circuits** (1–20) for the existing lighting controller. Use the diamond ports for two-contact buttons and light outputs, or choose **Individual pins** for custom wiring. Each lighting output can drive more than one light. Set **Auto turn off** to **On**, enter **Turn off after** in seconds and click **Apply**. Connect a room motion sensor directly to the **motion** input. The timer starts when any light is on and motion clears. Renewed motion cancels the pending timeout. If the motion input is unconnected, the first light starts a fixed timer for all configured circuits. Turning additional lights on shares the existing deadline, and turning all lights off cancels the timer. The **Use motion sensor** parameter automatically detects the connection unless explicitly overridden. The default duration is 1,800 seconds. Auto-off starts disabled and the compiler omits the timer when disabled. In a new workspace, **Functions → Templates → Room Lighting** adds the editable function and **Light Timeout** helper.

In a room Blueprint, add **Room mapping** from the room reference menu to choose a mapping type, individual button contacts and light or group targets. Connect its gold pin to **Room Lighting**. Inside the function, the typed mapping input can connect directly to a compatible Lighting Controller. Right-click that connection to see its **Expand Mapping** routes. Arrays can be expanded into individual pins with a right-click, and **Any True** reduces the configured light-state array to a single Boolean for the timeout. New Expand Mapping blocks generate their typed pin arrays from the function's mapping input. Native channel slots remain stable when targets are renamed or group membership changes. Types can also declare shared actions and support other room assets. Individual hardware and function ports remain available for other wiring.

Set **Turn on with motion** to **On** on an individual Room Lighting call to connect the room's motion input to the native Lighting Controller's motion input. This uses the controller's configured motion mood, brightness threshold and motion settings. The inactivity timeout can use the same motion signal. Motion activation defaults to Off.

Select a native **Radio** block to adjust its selectable output count, all-off behavior and labels. Select **Pulse At** to set the pulse duration in seconds and enter a daily time as **HH:mm** or **HH:mm:ss**. Edit date and event triggers in Loxone Config. Studio preserves those triggers.

### Room layout

Open a Studio page and click **Room layout** in its toolbar, or choose **House → Room layout**. The first visit suggests positions for existing room items. North is always up. Drag a corner to resize the room, or select **Draw room** and drag a new rectangle. Symbols keep their relative positions. The plan is schematic and has no physical scale.

- Use **+ Window**, **+ Light** or **+ Button**, then click the plan. Drag a symbol to move it. Windows snap to the nearest wall. Set **Plan up bearing** in degrees clockwise from geographic north to rotate the north arrow and account for the building's orientation. Under **Shading overrides**, enable **Follow wall** to derive the window's outward bearing from its wall and the plan bearing. This updates when you move a window or change the bearing. Disable it to restore manual control.
- Choose **+ Temperature sensor** for a numeric reading or **+ Motion sensor** for a digital signal. Click the plan and select a compatible input, or choose the input first under **Add from hardware**. Studio recognizes names such as *Teplota* and *Pohyb*. A PIR's brightness and movement channels are separate. Use **Apply**, then right-click the room Blueprint and select the sensor under **Room references**. Its output follows the input assignment in Room layout. Placing a symbol alone leaves the program unchanged.
- Select a button and choose **1**, **2** or **4** contacts. Assign a physical or virtual input to each numbered contact. Switch between **Top / bottom** and **Left / right** for a pair. This keeps both input assignments. Four contacts are numbered left to right, top row first. Clear extra assignments before reducing the count. Wire actions in the Blueprint.
- Choose an existing **Heating source** or **Speaker** on the left and click the plan to place it. Use **+ Heating source** or **+ Speaker** for a new symbol. Select its output in the inspector. Heating and audio links document existing hardware and leave control logic in the Blueprint.
- A light can link to an output and a window to two motor outputs. The inspector shows existing motor links when it can identify them. Click the background for a searchable list of room I/O. Pick an input or output there to place a linked button or light.
- Choose **+ New group** under a window or light, name the group, then click symbols or tick names to include them. Select a group on the left to highlight and edit it. Membership can overlap. Use **Apply** to make windows, lights and groups available to the Blueprint.
- **Unplace** keeps an item in the inventory. Click its name and then the plan to place it again. **Apply** updates the workspace. Use **Save** in the editor to write it to disk.

**Shading overrides** are the only fields on a symbol that directly change native settings. An explicit value takes precedence over function and table settings at compile time. Clear it to inherit. The target is the blind assigned in a room call or, if no call includes this window, its original Automatic Shading controller. Settings on unbound planned windows stay in the workspace until assigned. The compiler rejects ambiguous assignments, missing settings and wired parameters. Review overrides before deployment.

Hover over a property name or field for its purpose and native key. The dropdowns follow the [Loxone Automatic Shading settings](https://www.loxone.com/enen/kb/automatic-blinds/). **Inherit** removes an override. Choosing **Off** or another zero-valued option stores that explicit choice.

### Property rule for new blocks

Define each setting once with `BlockProperty` and use `PropertyInput` in the UI. Supply a readable label, help text, native unit and valid range. Declare the native code and label for each finite choice, including off/on options. The editor uses a dropdown for these values. Keep continuous quantities numeric and show the unit after the value, for example **36 s** or **240°**. Preserve inheritance, parameter references and unrecognized imported values when editing other fields. Test the choice codes against the exported project.

### Referencing room items in the Blueprint

In a function, click **+** next to **Inputs** or **Outputs**, name the port and choose its type in **Details**. **Button** carries `up` and `down`, **Button4** carries contacts 1–4, and **Shade** carries `motorUp` and `motorDown`. **Window** is an input for compile-time settings. The same port appears on the function interface, nested calls and room calls. The editor recognizes the existing shading pairs when opening older projects and preserves their wire addresses.

Inside a function, drag between matching diamond pins to connect all fields at once. Right-click or double-click the diamond pin to reveal its individual signals. You can also select the port in **Details** and use **Split into raw pins** or **Recombine pins**. A partial connection, a branch, a reversed pair or an individual connector keeps the affected fields visible.

After assigning inputs and outputs in **Room layout**, right-click the room Blueprint and select **Room references → Add bound devices**. This places the mapped lights, speakers, heating sources, sensors and buttons on their corresponding Config pages. It reuses existing local wiring where the connections are unambiguous. **Ctrl+Z** undoes the whole addition. To add just one device, choose its name from the same menu.

| Room layout item | Function port | Raw signal | Typical source |
|---|---|---|---|
| Light | Light | `on` (Boolean) | LightController2 · AQ1–AQ4 |
| Heating source | Heating | `enable` (Boolean) | IRoomcontrol · Q |
| Speaker | Audio | `audio` (Number) | MusicPlayer · OutAudio |

Use **Individual pins** for custom wiring. Speakers accept audio outputs from an existing MusicPlayer, including its left, right and subwoofer channels. Keep volume and playback commands on the player inputs. The compact **Volume − / +** wire maps contact 1 to VolDown and contact 2 to VolUp. For an output that already has a different driver, disconnect that wire before assigning a new one.

On the room page in **Compact view**, drag **◇ Button** to the matching function pin to connect contact 1 to `up` and contact 2 to `down`. Drag **◇ Shade** from the function to the shade to connect both motor directions. Each connection is one undoable edit. Select the line to inspect its signals. Deleting the line disconnects them together.

Right-click the page and choose **Hardware ports → InputRef…** or **OutputRef…**. Search by name, Config page, pin or ID. **＋** places a hidden reference at the cursor. **→** locates one already visible. These choices reuse references on the mapped Config pages. Add new hardware in Loxone Config. **Delete** hides an unused reference in Studio only. Click the page background and choose **Show hidden I/O** to recover hidden references.

To wire the individual signals manually, choose **Individual pins** after adding the room references.

1. In **Room layout**, assign the button contacts and set the window properties. Click **Apply**.
2. Right-click inside the **Shades** frame of the room Blueprint. Under **◇ Room references**, add the window and button. Adding an item again locates its existing node on that Config page.
3. Drag the gold **◇ Window** output to **Room Shade → ◇ Window**. Double-click **Room Shade** to follow the gold wire from **Inputs** to **Automatic Shading** or **Central Shading**. The separate **Window** signal is a physical contact. The reference wire carries settings at compile time. Existing shading functions start with the internal route connected.
4. Wire the button contacts individually to **up** and **down**. These signal wires follow their contact assignments when you change the layout. Use local inputs on the same Config page as the call. Check the two motor wires before export.
5. Add **◇ Shade** for the same window and connect **motorUp → Motor up** and **motorDown → Motor down**. This uses the window's motor outputs from Room layout or the existing blind's unambiguous original connections. Either direction can use a direct hardware port instead. Drag the same signal back to its direct destination to switch views. Each direction emits one native wire.

The window wire and the selector below edit the same assignment. Removing the wire clears that assignment. Removing a reference node leaves the item in Room layout. A window's explicit overrides can still apply to its original blind as described above.

Select **Room Shade → Details → For each window** and choose a window, shading group or entire room. Check the controller assignments shown underneath and click **Apply**. Selecting one window retains the original motor pin names. Its settings supply the corresponding exposed parameters before compilation. A group shares commands and applies each window's settings to its own blind. Empty fields inherit the call's settings or the original Config values.

Select **RoomLight** or a **LightController2** block and expand **Light or group**. Choose a light or group and the signal to send, such as **lamp** or **AQ1**. The selector adds connections to the linked output references on that Config page. It preserves existing wires, skips identical connections and rejects a different driver. Choose **Existing wiring only** to remove the extra connections. Changes to group membership are reflected at compile time. Review the preview before exporting.

### Compile-time logic

Inside a function, add a Boolean parameter and select a block, a function call or a group of blocks with Shift-click or a selection rectangle. In **Details → Compile when**, choose **If** for true or **Else** for false and apply. **Always** clears the rule. Changing the parameter on a page call includes or omits that section. Include all consumers that depend on the optional signal, or provide an alternative path.

To pick between two signals, right-click in the function and choose **Compile time → If / Else** for Boolean, Number or Execution. Wire **Then** and **Else**, bind **Condition** to a Boolean parameter and use **Value** downstream. Only the selected signal and its required logic survive compilation. Shared blocks stay available. Use **Branch** for a decision based on a live input.

### Room Shade and window data

1. Open **Room Shade → Properties**. **Add central shading option** shares the button commands and adds a Boolean `UseCentral` parameter. Direct mode remains the default. **Add optional morning signal** makes the triple-click Up output available on calls with `EnableMorning` enabled.
2. Select the call on the page. Choose a controller for the active mode and set the overrides. Direct mode drives the blind's motor outputs. Central mode sends commands to one group whose members keep their own motor wires. Reusing an explicitly removed group keeps its identity and clears its old input wiring. Disconnect explicitly wired outputs before disabling them.
3. In **House**, name each window. Under **Windows → + Group**, give the group a name and tick its members. Repeat for overlapping groups. For example, a corner window can belong to both **South** and **West**. Click **Apply**, then open the room Blueprint. In the call's **For each window** selector choose the room or a group. Map each window to an existing blind or skip it. The assignments stay local to this call. Custom buttons, safety inputs and motor wires remain editable on the graph.
4. To supply different settings per blind, save a named **Window table** instead. Give the rows unique names and scroll right for all 23 settings. Blank cells inherit the direct function's settings or the original Config values. Choose the table in **For each window** and map its rows in the room Blueprint. The same table can use different hardware for each call. In direct mode one set of commands feeds the mapped blinds with separately named motor pins. In central mode the mapped rows define group membership and override the individual blinds' settings.

For independent commands, place a separate call in central mode for each group. Choose a distinct existing **Central Shading** controller or **+ New Central Shading** and map at least one window. For a shared window, pick the same blind in both calls. Central groups can span Config pages mapped to the same room. Direct control uses blinds on the call's Config page and allows only one driver per blind. Newly added members need a binding in each affected call.

The compiler leaves the source file untouched. Review generated controllers, membership and output connections in Loxone Config before deployment.

### Pages and Blueprints

Select **Pages** or press **Ctrl+P**. **Studio** groups Config page titles with a common three-digit room number into one workspace. The remaining pages start separately. **Config** lists every native page individually. Search by room, section, source title or function.

To rename a Studio page, open it and press **F2**, or click empty canvas space and edit **Studio page name** in Details. Press **Enter** or choose **Rename**, then **Save**. **Esc** cancels the edit. The original Config page names and connections stay unchanged.

Numbered rooms automatically group the existing blocks into **Lights**, **Shades**, **Heat**, **Audio** and **Others**. Empty sections stay hidden. The editor uses the controllers, function categories, names and nearby wiring to sort blocks. Select a block and choose a section in **Details** to correct its placement, or drag it to another frame. Choose **Auto** to restore automatic assignment. Room layouts and section choices are saved in the Blueprint JSON.

Open **Page mapping** to add Studio pages and choose their Config sources. Enable **Group blocks into Lights, Shades, Heat, Audio and Others** for a custom room. Disable it for one named section per Config page. You can show the same Config page in multiple workspaces. They share the underlying logic. Moving a block between room sections keeps it on its original Config page. Choose **Apply mapping**, then **Save**.

**All sections** fits the room. Click a section to focus its frame. **Add node** targets the active section. When several Config pages contribute to a section, select the destination in **Add node**. **Original** shows the active Config page. **Auto layout** or **Ctrl+L** arranges each section or the current function. Page wires route around cards with rounded bends, and parallel connections use separate paths where space allows. Undo with **Ctrl+Z**. Drag either side divider to resize a panel.

In **Functions**, the library and the active function have separate scroll areas. Drag the horizontal divider to change their heights. Click the function's **Properties** button and enter an optional category. The library and both add-node menus group functions by category. Both menus support search by name or category.

Drag a panel header to the left, right, top or bottom of the workspace. Release when the preview appears. Panels on the same edge share space with a resizable divider. The **⋯** menu also offers docking, **Float** and **Reset panel layout**. Closing a floating panel returns it to its dock. Studio remembers dock positions and sizes on this PC. Floating windows reopen docked.

- Click a native block to edit its title, numeric defaults and available inversion or remanence settings. Follow the links in **Details** to inspect connected nodes or other pages. Device definitions, specialized controller settings and cross-page wiring stay in Config.
- Click a purple call to override parameters for this use. **Edit hardware bindings** opens the hardware picker for a mapped instance. Double-click the node to edit the shared function. **Back to page** returns to the page.
- Right-click the canvas to open the searchable block menu at the pointer. **Add node** and **Space** open the same menu for the current section. Choose a destination Config page when multiple sources share a section. Functions with defaults and a single matching controller are placed immediately. Details prompts for missing values or a choice between controllers. Wire the call to local signals, including existing physical and virtual I/O references. New calls need native endpoints for their ports.
- **Shift-click** toggles a block. **Left-drag** from the background to select blocks in a rectangle. **Shift-drag** adds to the selection. Drag any selected block to move them together. In a room, use **Details** to assign the selection to a section. **Esc** clears the selection. Pan with the middle button or **Alt + left-drag**.
- Select a block and press **Delete** or use **Delete block** near the top of Details. Shift-click or box-select a group to delete it together. **Ctrl+Z** restores the whole edit. Deleting a call removes that use and its local logic. The shared function, hardware references and existing controllers wrapped by the call remain available. Edit hardware references and cross-page wiring in Config.
- Drag between pins to replace a driver. Hover over a wire to highlight its route and both endpoints. Click a wire and press **Delete** or use **Delete wire** in Details. Right-click a single-driver input to disconnect it. Use **×** in **Connections** to remove individual wires. Use **Ctrl+Z** and **Ctrl+Y** to undo and redo. **Original** shows a read-only comparison with the source.
- Select a wire on a page or in a function and choose **Use connector** in Details. Matching colored tags replace the long line. Hover over either tag to highlight both. Drag a tag to open space, double-click to jump to the other end, or click to select the connection. In Details, choose **Reset positions** for automatic placement or **Show full wire** to restore the line. The Blueprint JSON stores each position relative to its pin. Compiling still emits the same connection.
- Disconnecting a button branch keeps it visible in Studio. Compilation omits disconnected logic and its outgoing wires while preserving other drivers, hardware, and controllers. **F5** shows the number of skipped blocks. Reconnect the input to restore the branch.
- **Save** records changes and layout in the JSON file. Keep the matching original Config file. **Validate** checks the combined project. **Compile** reviews differences and exports a native file. Choose an existing output and confirm to replace it. The loaded source project stays separate. If Config already has the project open, close its tab before reopening the export to reload the wiring. Moving a node only affects Studio layout.

Use **Functions** to create a reusable function or to open **Studio → Reconstruct project** and discover matching patterns.

**One block per blind.** Right-click in **Shades**, search for **Room Shade** and choose the template. It wraps an existing **Automatic Shading** controller on the selected Config page. Choose the window in Details if there are several. Connect the two buttons to `up` and `down`. Existing motor connections stay in place. Otherwise wire `motorUp` and `motorDown` to the corresponding output references. Review any existing button or group logic before replacing it. The template does not remove other controllers or their wiring.

Double-click **Room Shade** to edit the shared [function](../examples/shade-control.json). Select an individual call to change button timings or override any of its 23 controller settings. Leave a controller override blank to keep that blind's Config value. For a group of blinds, use **Central Shading** and select its members in Details. Its outputs count blinds and cannot drive the two motor wires.

To open a saved Blueprint and its offline source together, open a local `.loxstudio` file. Paths are relative to that file. A file named `Home.loxstudio` next to the executable loads at startup when no command-line arguments are supplied. Keep this file and the referenced home files private.

```json
{ "Blueprint": "my-home.json", "Project": "my-home.Loxone", "Page": "103" }
```

Try [the two-room example](../examples/floor.json) to see arrays of room data, shared functions and automatic tests. The [workspace guide](workspace.md) covers project reconstruction, offline hardware sync, the function language, editing shortcuts and compiler optimization.

Open **Studio** to extract functions, find repeated native wiring, simulate logic offline or review compilation changes. Try [ComfortAlert](../examples/comfort.json) with **Studio → Simulate offline → Run function**. The [Blueprint tools guide](studio-tools.md) covers numeric signals, variables, execution pulses and the simulator.

On Windows with the .NET 10 SDK, run the editor from the repository root.

```powershell
dotnet run --project ./src/LoxoneStudio.Editor
```

The editor opens an untitled copy of [RoomLight](../examples/lighting.json). Use **Save** to give your program a private JSON file. **Open** loads another program, such as [the nested call example](../examples/activity.json). **New** starts a blank program.

1. Select **202** under **Page instances**, change the timeout to 420 seconds and press Enter. Selecting **103** shows its independent 600-second timeout. Select a parameter in the sidebar to change the shared default.
2. Select a block to set its label, matching mode and arguments. Click a parameter chip to use the enclosing function's value. Use **Apply** or Enter to commit fields. Switching selections also applies edits. Escape cancels the pending edits.
3. Use **+** beside each sidebar section to add functions, typed ports, parameters and page instances. Right-click the canvas or use **Add node** to insert a native block or call another function. Double-click a call to open its definition.
4. Drag from an output pin to an input pin to connect them. A new connection replaces that input's driver. Right-click an input to disconnect it. Select a wire or block and press Delete to remove it. Undo and redo use Ctrl+Z and Ctrl+Y.
5. Drag blocks to arrange them. Pan by dragging the background, zoom with the wheel and press F to fit. The JSON stores the canvas layout separately from Config drawing coordinates.
6. **Validate** (F5) checks expansion for the configured page instances. With a Config project loaded it also checks the hardware bindings by compiling in memory. **Compile** writes the selected output. Close any open project tab in Config before loading that file. Studio functions expand into editable native blocks on the mapped pages.

For a new function, choose a name in **Details**. Add inputs, outputs and parameters, connect the blocks, then add a page instance or call it from an existing function. See [the subgraph guide](../SUBGRAPHS.md) for native matching rules and the supported blocks.

## Remember a connection

Click the **Miniserver** name in the upper-right panel to set up a shared host, user and password. **Ready** means a login succeeded. **Connected** means the Live stream is open. The bell shows the latest connection message and the information icon shows the host and ports. The lower row offers download, upload review, local validation (F5) and **LIVE**.

Studio uses the FTP port for transfers. For Live it selects the HTTP port for [Gen 1 serial numbers](https://www.loxone.com/enen/kb/initial-setup-miniserver/) and the HTTPS port otherwise. **New** clears the current connection. Changing the host, user, a port or an existing trusted fingerprint clears the password. Closing Studio also clears the in-memory connection.

- With a project loaded, enter your login and choose **Save password** to save the shared FTP and Live profile in [Windows Credential Manager](https://learn.microsoft.com/en-us/windows/win32/api/wincred/ns-wincred-credentialw) without contacting the Miniserver. The profile includes the ports, project serial and any verified fingerprint. When the box shows **Saved password**, connect directly. Typing overrides the stored password and clearing the box restores it. **Forget** deletes the selected credential after confirmation.
- **Remember connection** updates the saved profile after a program download or once Live verifies the project serial, even if the state stream fails to start. For an existing shared profile, Studio also saves the first Gen 1 fingerprint as soon as you confirm it. After a manual save, **Connect on open** takes effect once Studio verifies the project.
- Older FTP and Live profiles are labeled separately. Select one to reuse its settings, enter the password and choose **Save password** to create a shared profile. Select the new profile by its plain name next time. The older password stays in its original credential until you forget that profile.
- **Connect on open** uses the most recent matching shared profile when you first open **Miniserver** or **Live**. The former reads a program over FTP, the latter starts Live monitoring. Opening Studio alone sends no credentials. Upload always requires confirmation.
- Use FTP only on a trusted LAN or VPN. It sends credentials and project data in clear text. Studio does not save email codes or Live session tokens.

## Connect to a Miniserver and upload a program

The Windows editor can stage a program for the **next Miniserver restart**. This feature is experimental. It uses passive FTP and the [community-documented backup and upload format](https://github.com/discostu105/loxli/blob/main/COMMANDS.md#loxone-config). Studio does not restart the controller. Test on a spare Miniserver first.

1. Use a trusted LAN or VPN. FTP sends credentials and project data in clear text. In **Miniserver**, enter the host or IPv4 address, FTP port (normally 21), user and password. **Read program** reads the newest dated `.zip` or `.LoxCC` file in `/prog`. Check the address and project serial. Unless you opt in to saving a profile, Studio keeps the address, port and user in memory only.
2. **Save server copy** saves a private `.Loxone` while keeping the open Blueprint and its original Config source. If no source is loaded, **Load server copy** initializes it. Use the original source for further Studio edits because a running program may already contain generated Studio blocks. Upload requires a current ZIP to preserve the companion files.
3. Finish edits in Config and the app first. Choose **Upload** on the Miniserver toolbar and compare the latest running program. Studio compiles the current Blueprint from its original source, applies its changed pages and explicitly edited device settings to the server copy, and presents the actual differences. Choose a new private backup ZIP path. Check the target and pages before confirming. The entire running project is staged for the next restart, so review any Config edits on Studio-modified pages before uploading.
4. Choose **Restart Miniserver** in the connection dialog when ready to activate a staged program. Confirm the host and serial. Studio uses the authenticated system reboot web service after verifying the project serial. A Gen 1 connection uses the verified public key and encrypted commands. If the reboot reply is lost, wait for the Miniserver to return before reconnecting.
4. Studio saves and verifies the original ZIP, replaces only the program inside a copy, uploads a temporary file and compares the downloaded bytes. It checks for changes again before renaming the file to `/prog/sps_new.zip` and reading it back. A verified upload confirms the staged file only. Schedule a safe restart separately, then check the running project in Config.

Studio supports a single configured Miniserver with format 285 and a dated backup containing `sps0.LoxCC`. It preserves companion files such as the app catalogue and permissions without regenerating them. Use Config for changes requiring an updated catalogue or access rights. Studio blocks upload on a changed backup, a pending program or detected edits in `/sys/custom`. FTP cannot lock out concurrent writers. If a transfer is interrupted, check the pending file before restarting or retrying. Keep the original ZIP and downloaded project private for recovery.

The tests exercise compilation with a local sample and upload to a loopback FTP simulator. Hardware activation remains unverified.

## Monitor a running Miniserver

**Live** displays read-only values directly on the current project page. It checks the Miniserver serial. Your local wiring may still differ from the deployed program.

![Live values on the Studio canvas with fictional signals](live-monitor.png)

1. Load a project and choose **Live**. If prompted, use the shared Miniserver settings and choose **Start Live**. Live works independently of FTP. Enter an email code only if requested.
2. Studio chooses the connection from the loaded project's serial. A changed fingerprint always requires verification and a fresh password.
   - **Gen 1** uses the HTTP port (normally 80) with [encrypted sign-in](https://www.loxone.com/enen/wp-content/uploads/sites/3/2026/04/1700_Communicating-with-the-Miniserver.pdf#page=9). Use a trusted LAN or VPN because the structure and live readings are unencrypted. On first use, compare the displayed SHA-256 fingerprint of the RSA public key (DER SubjectPublicKeyInfo) with one obtained independently, for example over a direct cable to the Miniserver. If they match, choose **I verified this**, then **Start Live** again. Select **Remember connection** before connecting to keep the verified key for future sessions.
   - **Newer Miniservers** use secure WebSockets on the HTTPS port (normally 443). For IPv4, Studio connects directly to the entered IP using [Loxone’s TLS hostname format](https://github.com/Loxone/lxcommunicator#establish-a-tls-connection-https-and-wss) with the project serial. For a custom certificate, enter its host name. Studio uses Windows trust by default. If validation fails, independently compare the displayed SHA-256 fingerprint with the server certificate before choosing **I verified this**. Re-enter the password and retry.
3. Browse **Pages**, switch to original wiring or double-click a function. Green means a nonzero number, blue means zero and a dash indicates no reading. The block header can show labeled states for its control. Pins and wires follow matched connector IDs and unambiguous links.
4. Search the sidebar by room, state or UUID. Use **+ Watch** to keep a state visible across pages. To link a signal manually, select a pin and a published state, then choose **Link pin**. **Reset link** restores automatic matching.
5. Click a pin to inspect it or drag between pins to edit the local Blueprint. You can edit, undo, save, validate and compile with Live running. Displayed values follow local wiring, so they can differ from the deployed logic. **Esc** cancels an edit or closes the menu. Choose **STOP** before downloading or uploading. Disconnecting clears the readings, watch list and manual links. No control commands are sent. The display refreshes every 100 ms and can miss short pulses.

The [Miniserver API](https://www.loxone.com/enen/kb/api/) publishes visualization states. Internal timers and logic pins may be unavailable. Live mode displays numeric and text states and cannot force values. The test suite uses local Gen 1 and TLS WebSocket simulators and an offscreen editor with fictional data. Set `LOXONESTUDIO_LIVE_PREVIEW` to an absolute PNG path to regenerate the preview.

## Manage multiple rooms

For a pattern repeated many times on a single page, open [stored-switch.json](../examples/stored-switch.json). **Instances → Find matches** lists each compatible switch separately. See [repeated switches](../SUBGRAPHS.md#repeat-a-function-on-the-same-page) for the selection rules.

Open [shade-control.json](../examples/shade-control.json) and select **Functions → Shading → ShadeControl**. Place one **ShadeControl** on the room page for each button pair. Connect the two inputs to the physical or virtual up and down buttons. The same function works with individual and group controllers.

| Gesture | Up | Down |
|---|---|---|
| Single click | `stepUp` → InputTriggerUp | `stepDown` → InputTriggerDown |
| Double click | `horizontalShade` → Shade | `automaticMode` → ShadeAuto.enable |
| Hold | `fullyUp` → EndUp | `fullyDown` → EndDown |
| Triple click | `morning` → optional morning signal | Unused |

Connect **morning** only for selected button pairs. Leave the pin unwired elsewhere. Each call can override the hold threshold, click window and pulse duration. **ShadeAuto** remembers the request until reset and starts a delayed reactivation pulse. **ShadeWake** handles the separate scheduled wake request and permission check. Weather, safety and room-specific commands stay on the page. See the [earlier example](../examples/shading.json) for hardware-bound controller wrappers.

**Room Shade** also accepts a morning `wake` request from a published signal or local alarm. Its **Morning wake-up** parameter defaults to enabling the logic when the wake input is connected. Wire `wakeReset` to the daily reset and `wakePermitted` to the house release permission. An optional `wakeEnabled` app switch can enable wake-up in a particular room. The `wind protection` input connects to the native controller's safety and delays the morning command until the wind signal clears. **Morning position** selects horizontal slats (default), fully open, or weather-controlled for each instance. Weather-controlled mode exposes `wakeWeatherOpen`, a Boolean decision from the room or a published signal. The decision is sampled when the morning command is released, so changing weather during its pulse cannot select a second position. The fixed modes omit the weather-selection blocks. Disabling morning wake-up removes the entire optional section during compilation and preserves the manual and scheduled shading commands.

![Page instances for RoomLight with fictional device names](page-instances.png)

1. Click **Load project**, choose your original `.Loxone` file and open a function. Click **Instances** next to **Add node**. The table uses the ports and parameters of the current function.
2. Click **Add pages** to search and select several unused Config pages. Each new row starts with empty bindings and inherits the function defaults. Without a project you can enter one page title per line and bind hardware later.
3. If the rooms already implement your function, select the rows and click **Import from Config**. It recovers wiring and timer settings from the loaded project. Only required values and differences from the function defaults become new overrides. Existing overrides are preserved. Hover over **Skipped** for the reason a room could not be imported.
4. To recover just the connections, click **Match wiring** on rows with empty bindings. For manual selection, click any input or output cell to pick a physical or virtual channel.
5. To change several rows together, select them, click a parameter header, enter a value and choose **Set value**. **Clear override** restores the shared default or marks a required value as missing.
6. **Check all** validates the whole program in memory, including hardware when a project is loaded. **Apply changes** updates the blueprint in one undo step. You can save incomplete drafts. **Cancel** discards the table edits. **Remove selected** removes calls from the blueprint and leaves the original Config pages intact.

To try the import with the original project and the RoomLight example, remove both calls in the table, add 103 and 202 again, then click **Import from Config**. You should see timeouts of 600 and 300 seconds, with a 0.5-second start delay on 202. Run **Check all** before applying.

## Bind hardware visually

![RoomLight virtual output picker using fictional device names](hardware-picker.png)

1. Click **Load project** and select the original `.Loxone` file. The editor reads a local snapshot. Click the project name to reload or switch projects.
2. Select **103** or **202** under **Page instances**. For a new instance, click **Choose Config page**. Changing the page clears its port bindings and keeps its parameter values.
3. Click **button**, **motion** or **lamp** under **Hardware bindings**. Search by name, type or ID. **On page** shows existing references. **Virtual** includes virtual inputs, HTTP input commands and virtual output commands. **Available** hides disabled entries.
4. Choose a channel and click **Use binding**. Hover over the row to distinguish devices with duplicate names. An occupied output cannot be taken from another page. RoomLight expects Boolean signals. For analog channels use only a suitable 0/1 value.
5. Press **F5**, then **Save** for a private blueprint or **Compile** to create a new Config file. If Config changes the source on disk, reload it before exporting. Loading and validation send no commands to devices.

You can also start the editor with both files, for example `dotnet run --project ./src/LoxoneStudio.Editor -- ./examples/lighting.json ./Sample/house.Loxone`. Opening a named JSON file makes **Save** update that file. Use **Save as** for a private copy. The JSON stores device and reference IDs. The source path, protocol commands and credentials stay outside the blueprint.

The Windows test suite renders both dialogs offscreen with fictional channel names. Set `LOXONESTUDIO_PICKER_PREVIEW` or `LOXONESTUDIO_INSTANCES_PREVIEW` to an absolute PNG path before running `./test.ps1` to refresh a preview. The optional private project tests exercise selection, matching, bulk edits, undo, save, reopen and compilation without rendering any private device names.

## Try it

Open `LoxoneStudio.slnx` or run these commands from the workspace in PowerShell. The test script prefers the workspace SDK in `.tools/dotnet` when present. A fresh checkout needs a .NET 10 SDK.

```powershell
./test.ps1
if (Test-Path ./.tools/dotnet) { $env:DOTNET_ROOT = (Resolve-Path ./.tools/dotnet).Path }
$cli = './src/LoxoneStudio.Cli/bin/Release/net10.0/loxstudio.exe'
& $cli preview ./examples/lighting.json
& $cli preview ./examples/activity.json
& $cli expand ./examples/rooms.json
```

Both previews run without a house project. [Lighting](../examples/lighting.json) defines one function for two pages. [Activity](../examples/activity.json) shows how a function can call another function twice with different arguments. The separate `expand` command demonstrates the lower-level [structured array example](../examples/rooms.json).

The private integration test expects the original Config 17.3.11.23 fixture. On a machine with just that file under `Sample/`, run the following. After the first restore, add `-NoRestore` to run offline.

```powershell
$source = (Get-ChildItem ./Sample -File -Filter *.Loxone).FullName
./test.ps1 -Sample $source
& $cli inspect $source
& $cli validate $source
$pages = & $cli pages $source | ConvertFrom-Json
$pages | Format-Table
```

To produce an untouched copy or test a native page rename, use new paths for every export. The commands refuse to overwrite existing files.

```powershell
New-Item -ItemType Directory -Force ./Build | Out-Null
& $cli export $source ./Build/Copy.Loxone
$page = $pages | Where-Object Title -eq '103'
& $cli rename-page $source $page.Id '103 Studio' ./Build/Renamed.Loxone
```

## Compile room lighting

Copy [lighting.json](../examples/lighting.json) to a private location and follow the [subgraph guide](../SUBGRAPHS.md). Edit `functions.RoomLight` to change both rooms. In `instances`, set one room's `args.timeout` to change just that room. The CLI reads the JSON on every invocation.

```powershell
& $cli bindings $source 103
& $cli bindings $source 202
& $cli compile $source ./examples/lighting.json ./Build/Lighting.Loxone
& $cli validate ./Build/Lighting.Loxone
```

Use a project in native format 285. This example expects two matching input references, one lamp output reference to an Actor and one LightController2 with its room-specific scenes on each selected page. The compiler creates the four helper blocks if absent or reuses the existing set. It rejects ambiguous bindings and unexpected external drivers on managed pins. Open the separate output in Config to review and edit the native blocks.

The original `compile-lighting` command still accepts [room-light.json](../examples/room-light.json) through a compatibility adapter that uses the bundled RoomLight definition.

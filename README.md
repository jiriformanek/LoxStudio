# LoxoneStudio

LoxoneStudio compiles reusable functions into editable Loxone Config projects. The Windows Blueprint editor and command-line tool share one JSON format. You can edit functions, wire blocks and change per-room parameters without rebuilding the tool.

## Blueprint editor

On Windows x64, run `./publish.ps1` from PowerShell to produce **Build/LoxoneStudio.exe**. It uses the .NET 10 Desktop Runtime and includes the example templates. Publishing updates only the executable. If **Home.loxstudio** sits beside it, Studio opens that workspace on startup. The workspace names the Blueprint JSON, source Config file and initial page. Keep those files together. When an **Exports** folder exists beside the source, the first export dialog opens there.

A function can wire an input straight to an output. Studio keeps both sides of the call visible. The compiler connects the source directly to the destination in Config. If a page preview fails, open the affected function in Details, correct the wiring and retry the preview. Viewing the original Config is a separate action.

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

Double-click **Room Shade** to edit the shared [function](examples/shade-control.json). Select an individual call to change button timings or override any of its 23 controller settings. Leave a controller override blank to keep that blind's Config value. For a group of blinds, use **Central Shading** and select its members in Details. Its outputs count blinds and cannot drive the two motor wires.

To open a saved Blueprint and its offline source together, open a local `.loxstudio` file. Paths are relative to that file. A file named `Home.loxstudio` next to the executable loads at startup when no command-line arguments are supplied. Keep this file and the referenced home files private.

```json
{ "Blueprint": "my-home.json", "Project": "my-home.Loxone", "Page": "103" }
```

Try [the two-room example](examples/floor.json) to see arrays of room data, shared functions and automatic tests. The [workspace guide](docs/workspace.md) covers project reconstruction, offline hardware sync, the function language, editing shortcuts and compiler optimization.

Open **Studio** to extract functions, find repeated native wiring, simulate logic offline or review compilation changes. Try [ComfortAlert](examples/comfort.json) with **Studio → Simulate offline → Run function**. The [Blueprint tools guide](docs/studio-tools.md) covers numeric signals, variables, execution pulses and the simulator.

On Windows with the .NET 10 SDK, run the editor from the repository root.

```powershell
dotnet run --project ./src/LoxoneStudio.Editor
```

The editor opens an untitled copy of [RoomLight](examples/lighting.json). Use **Save** to give your program a private JSON file. **Open** loads another program, such as [the nested call example](examples/activity.json). **New** starts a blank program.

1. Select **202** under **Page instances**, change the timeout to 420 seconds and press Enter. Selecting **103** shows its independent 600-second timeout. Select a parameter in the sidebar to change the shared default.
2. Select a block to set its label, matching mode and arguments. Click a parameter chip to use the enclosing function's value. Use **Apply** or Enter to commit fields. Switching selections also applies edits. Escape cancels the pending edits.
3. Use **+** beside each sidebar section to add functions, typed ports, parameters and page instances. Right-click the canvas or use **Add node** to insert a native block or call another function. Double-click a call to open its definition.
4. Drag from an output pin to an input pin to connect them. A new connection replaces that input's driver. Right-click an input to disconnect it. Select a wire or block and press Delete to remove it. Undo and redo use Ctrl+Z and Ctrl+Y.
5. Drag blocks to arrange them. Pan by dragging the background, zoom with the wheel and press F to fit. The JSON stores the canvas layout separately from Config drawing coordinates.
6. **Validate** (F5) checks expansion for the configured page instances. With a Config project loaded it also checks the hardware bindings by compiling in memory. **Compile** writes the selected output. Close any open project tab in Config before loading that file. Studio functions expand into editable native blocks on the mapped pages.

For a new function, choose a name in **Details**. Add inputs, outputs and parameters, connect the blocks, then add a page instance or call it from an existing function. See [the subgraph guide](SUBGRAPHS.md) for native matching rules and the supported blocks.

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
2. Choose **Load server copy** to save a new private `.Loxone` file and use it for hardware bindings. This keeps your current blueprint. Review the instances and run **Validate**. Skip downloading a second local copy if your loaded project already matches exactly. A standalone `.LoxCC` is read-only in Studio. Upload requires the latest program to be a ZIP so Studio can preserve the companion files.
3. Finish edits in Config and the app first. Open **Miniserver**, choose **Read program**, then **Upload program**. Studio compiles the current blueprint including unsaved edits. Choose a new private backup ZIP path. Check the target and pages before confirming. The entire running project will be replaced at the next restart. App and user edits outside the backup can be lost.
4. Studio saves and verifies the original ZIP, replaces only the program inside a copy, uploads a temporary file and compares the downloaded bytes. It checks for changes again before renaming the file to `/prog/sps_new.zip` and reading it back. A verified upload confirms the staged file only. Schedule a safe restart separately, then check the running project in Config.

Studio supports a single configured Miniserver with format 285 and a dated backup containing `sps0.LoxCC`. It preserves companion files such as the app catalogue and permissions without regenerating them. Use Config for changes requiring an updated catalogue or access rights. Studio blocks upload on a changed backup, a pending program or detected edits in `/sys/custom`. FTP cannot lock out concurrent writers. If a transfer is interrupted, check the pending file before restarting or retrying. Keep the original ZIP and downloaded project private for recovery.

The tests exercise compilation with a local sample and upload to a loopback FTP simulator. Hardware activation remains unverified.

## Monitor a running Miniserver

**Live** displays read-only values directly on the current project page. It checks the Miniserver serial. Your local wiring may still differ from the deployed program.

![Live values on the Studio canvas with fictional signals](docs/live-monitor.png)

1. Load a project and choose **Live**. If prompted, use the shared Miniserver settings and choose **Start Live**. Live works independently of FTP. Enter an email code only if requested.
2. Studio chooses the connection from the loaded project's serial. A changed fingerprint always requires verification and a fresh password.
   - **Gen 1** uses the HTTP port (normally 80) with [encrypted sign-in](https://www.loxone.com/enen/wp-content/uploads/sites/3/2026/04/1700_Communicating-with-the-Miniserver.pdf#page=9). Use a trusted LAN or VPN because the structure and live readings are unencrypted. On first use, compare the displayed SHA-256 fingerprint of the RSA public key (DER SubjectPublicKeyInfo) with one obtained independently, for example over a direct cable to the Miniserver. If they match, choose **I verified this**, then **Start Live** again. Select **Remember connection** before connecting to keep the verified key for future sessions.
   - **Newer Miniservers** use secure WebSockets on the HTTPS port (normally 443). For IPv4, Studio connects directly to the entered IP using [Loxone’s TLS hostname format](https://github.com/Loxone/lxcommunicator#establish-a-tls-connection-https-and-wss) with the project serial. For a custom certificate, enter its host name. Studio uses Windows trust by default. If validation fails, independently compare the displayed SHA-256 fingerprint with the server certificate before choosing **I verified this**. Re-enter the password and retry.
3. Browse **Pages**, switch to original wiring or double-click a function. Green means a nonzero number, blue means zero and a dash indicates no reading. The block header can show labeled states for its control. Pins and wires follow matched connector IDs and unambiguous links.
4. Search the sidebar by room, state or UUID. Use **+ Watch** to keep a state visible across pages. To link a signal manually, select a pin and a published state, then choose **Link pin**. **Reset link** restores automatic matching.
5. Click a pin to inspect it or drag between pins to edit the local Blueprint. You can edit, undo, save, validate and compile with Live running. Displayed values follow local wiring, so they can differ from the deployed logic. **Esc** cancels an edit or closes the menu. Choose **STOP** before downloading or uploading. Disconnecting clears the readings, watch list and manual links. No control commands are sent. The display refreshes every 100 ms and can miss short pulses.

The [Miniserver API](https://www.loxone.com/enen/kb/api/) publishes visualization states. Internal timers and logic pins may be unavailable. Live mode displays numeric and text states and cannot force values. The test suite uses local Gen 1 and TLS WebSocket simulators and an offscreen editor with fictional data. Set `LOXONESTUDIO_LIVE_PREVIEW` to an absolute PNG path to regenerate the preview.

## Manage multiple rooms

For a pattern repeated many times on a single page, open [stored-switch.json](examples/stored-switch.json). **Instances → Find matches** lists each compatible switch separately. See [repeated switches](SUBGRAPHS.md#repeat-a-function-on-the-same-page) for the selection rules.

Open [shade-control.json](examples/shade-control.json) and select **Functions → Shading → ShadeControl**. Place one **ShadeControl** on the room page for each button pair. Connect the two inputs to the physical or virtual up and down buttons. The same function works with individual and group controllers.

| Gesture | Up | Down |
|---|---|---|
| Single click | `stepUp` → InputTriggerUp | `stepDown` → InputTriggerDown |
| Double click | `horizontalShade` → Shade | `automaticMode` → ShadeAuto.enable |
| Hold | `fullyUp` → EndUp | `fullyDown` → EndDown |
| Triple click | `morning` → optional morning signal | Unused |

Connect **morning** only for selected button pairs. Leave the pin unwired elsewhere. Each call can override the hold threshold, click window and pulse duration. **ShadeAuto** remembers the request until reset and starts a delayed reactivation pulse. **ShadeWake** handles the separate scheduled wake request and permission check. Weather, safety and room-specific commands stay on the page. See the [earlier example](examples/shading.json) for hardware-bound controller wrappers.

![Page instances for RoomLight with fictional device names](docs/page-instances.png)

1. Click **Load project**, choose your original `.Loxone` file and open a function. Click **Instances** next to **Add node**. The table uses the ports and parameters of the current function.
2. Click **Add pages** to search and select several unused Config pages. Each new row starts with empty bindings and inherits the function defaults. Without a project you can enter one page title per line and bind hardware later.
3. If the rooms already implement your function, select the rows and click **Import from Config**. It recovers wiring and timer settings from the loaded project. Only required values and differences from the function defaults become new overrides. Existing overrides are preserved. Hover over **Skipped** for the reason a room could not be imported.
4. To recover just the connections, click **Match wiring** on rows with empty bindings. For manual selection, click any input or output cell to pick a physical or virtual channel.
5. To change several rows together, select them, click a parameter header, enter a value and choose **Set value**. **Clear override** restores the shared default or marks a required value as missing.
6. **Check all** validates the whole program in memory, including hardware when a project is loaded. **Apply changes** updates the blueprint in one undo step. You can save incomplete drafts. **Cancel** discards the table edits. **Remove selected** removes calls from the blueprint and leaves the original Config pages intact.

To try the import with the original project and the RoomLight example, remove both calls in the table, add 103 and 202 again, then click **Import from Config**. You should see timeouts of 600 and 300 seconds, with a 0.5-second start delay on 202. Run **Check all** before applying.

## Bind hardware visually

![RoomLight virtual output picker using fictional device names](docs/hardware-picker.png)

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

Both previews run without a house project. [Lighting](examples/lighting.json) defines one function for two pages. [Activity](examples/activity.json) shows how a function can call another function twice with different arguments. The separate `expand` command demonstrates the lower-level [structured array example](examples/rooms.json).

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

Copy [lighting.json](examples/lighting.json) to a private location and follow the [subgraph guide](SUBGRAPHS.md). Edit `functions.RoomLight` to change both rooms. In `instances`, set one room's `args.timeout` to change just that room. The CLI reads the JSON on every invocation.

```powershell
& $cli bindings $source 103
& $cli bindings $source 202
& $cli compile $source ./examples/lighting.json ./Build/Lighting.Loxone
& $cli validate ./Build/Lighting.Loxone
```

Use a project in native format 285. This example expects two matching input references, one lamp output reference to an Actor and one LightController2 with its room-specific scenes on each selected page. The compiler creates the four helper blocks if absent or reuses the existing set. It rejects ambiguous bindings and unexpected external drivers on managed pins. Open the separate output in Config to review and edit the native blocks.

The original `compile-lighting` command still accepts [room-light.json](examples/room-light.json) through a compatibility adapter that uses the bundled RoomLight definition.

## What is verified

- The XML index counts 49 pages, 2,508 objects and 11,721 connectors in the sample. All 2,379 input links and 634 object references resolve. Of the input links, 150 cross native page boundaries.
- The lighting plan expands to 10 blocks and 20 wires across both pages. With the sample timings, the integration test checks that all connections and IDs are preserved and only eight helper titles change in the parsed XML.
- Config 17.3.11.23 displayed both compiled pages and their editable timeout settings (600 seconds on 103 and 300 on 202). Offline Project Analysis reported issues on both the original and the export, including missing room and category assignments on the page 103 relay.
- Unedited export preserves every byte. A page rename changes only the XML attribute value. Undoing the sample rename restores the exact source bytes. Config 17.3.11.23 opened a renamed test copy and displayed the updated page.
- Validation checks object and connector identifiers, references, input links and declared connection counts. It cannot certify hardware behavior, API availability, or Miniserver execution.
- Expansion handles nested calls, fixed arrays, compile-time repetitions and structured wires. It rejects incompatible pins, duplicate drivers, recursive definitions and excessive expansion. The test suite includes 1,000 repeated calls.

## Boundaries

The XML adapter retains the complete UTF-8 document, including device commands, virtual I/O, Modbus settings, opaque scripting and unknown vendor data. Preserve the source in a private location. The project and its exports may contain credentials, personal information and network configuration. The sample, native files, build folder and local SDK are ignored by Git.

Native export supports user-defined functions with Boolean signal ports, Boolean and Duration parameters, and the native blocks listed in [the guide](SUBGRAPHS.md). A native page can host a single top-level call or multiple calls matched to distinct existing blocks. Each can contain nested functions. Live variable reads and writes, variable remanence and execution sequencing are pending. Miniserver upload is available only in the Windows editor.

See [design decisions](DESIGN.md) for the intended editor and compiler behavior.

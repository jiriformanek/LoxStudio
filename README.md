# LoxoneStudio

LoxoneStudio compiles reusable functions into editable Loxone Config projects. The Windows Blueprint editor and command-line tool share one JSON format. You can edit functions, wire blocks and change per-room parameters without rebuilding the tool.

## Blueprint editor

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
6. **Validate** (F5) checks expansion for the configured page instances. With a Config project loaded it also checks the hardware bindings by compiling in memory. **Compile** writes a new native file. Open the output in Config to review it.

For a new function, choose a name in **Details**. Add inputs, outputs and parameters, connect the blocks, then add a page instance or call it from an existing function. See [the subgraph guide](SUBGRAPHS.md) for native matching rules and the supported blocks.

## Remember a connection

In **Miniserver** or **Live**, choose **New**, enter a profile name and connection details, then check **Remember connection** before connecting. The name defaults to the host. A successful connection saves the profile and password in [Windows Credential Manager](https://learn.microsoft.com/en-us/windows/win32/api/wincred/ns-wincred-credentialw) for the current Windows user on this computer. FTP and Live use separate profiles, so a saved Live password cannot be used for FTP.

- **Connect on open** optionally reconnects once when you open that dialog, including after a Studio restart. Studio selects the most recently saved profile matching the loaded project serial. Without a project, the FTP dialog selects its most recently saved profile. Opening Studio alone sends no credentials. Upload always needs confirmation.
- Select a saved profile and leave the password blank to reuse it. To change the password, enter a new one and reconnect. Changing the host, port, user or certificate fingerprint requires entering the password again. Changes to the name and reconnect setting also take effect on the next successful connection.
- Choose **New** before setting up another server. **Forget** deletes the selected profile and its password after confirmation. Unchecking **Remember connection** leaves an existing saved profile unchanged.

Connection settings include the address, port, username, project serial, reconnect preference and any Live certificate fingerprint. Studio never saves email codes or session tokens. It does not write connection profiles into project files or the repository. If Windows storage is unavailable, you can still connect manually. Only enable automatic FTP connections on a trusted network because FTP sends the password in clear text.

## Connect to a Miniserver and upload a program

The Windows editor can stage a program for the **next Miniserver restart**. This feature is experimental. It uses passive FTP and the [community-documented backup and upload format](https://github.com/discostu105/loxli/blob/main/COMMANDS.md#loxone-config). Studio does not restart the controller. Test on a spare Miniserver first.

1. Use a trusted LAN or VPN. FTP sends credentials and project data in clear text. In **Miniserver**, enter the host or IPv4 address, FTP port (normally 21), user and password. **Connect** reads the latest dated ZIP in `/prog`. Check the address and project serial. Unless you opt in to saving a profile, Studio keeps the address, port and user in memory only.
2. Choose **Load server copy** to save a new private `.Loxone` file and use it for hardware bindings. This keeps your current blueprint. Review the instances and run **Validate**. Skip downloading a second local copy if your loaded project already matches exactly.
3. Finish edits in Config and the app first. Open **Miniserver**, connect again and choose **Upload program**. Studio compiles the current blueprint including unsaved edits. Choose a new private backup ZIP path. Check the target and pages before confirming. The entire running project will be replaced at the next restart. App and user edits outside the backup can be lost.
4. Studio saves and verifies the original ZIP, replaces only the program inside a copy, uploads a temporary file and compares the downloaded bytes. It checks for changes again before renaming the file to `/prog/sps_new.zip` and reading it back. A verified upload confirms the staged file only. Schedule a safe restart separately, then check the running project in Config.

Studio supports a single configured Miniserver with format 285 and a dated backup containing `sps0.LoxCC`. It preserves companion files such as the app catalogue and permissions without regenerating them. Use Config for changes requiring an updated catalogue or access rights. Studio blocks upload on a changed backup, a pending program or detected edits in `/sys/custom`. FTP cannot lock out concurrent writers. If a transfer is interrupted, check the pending file before restarting or retrying. Keep the original ZIP and downloaded project private for recovery.

The tests exercise compilation with a local sample and upload to a loopback FTP simulator. Hardware activation remains unverified.

## Monitor a running Miniserver

**Live** opens a read-only view of your local blueprint. The Miniserver supplies the readings. Studio checks the project serial, but it cannot verify that the running program has the same wiring. Load a recent server copy and review your bindings before interpreting the overlay.

![Live monitor with fictional published states linked manually on RoomLight](docs/live-monitor.png)

1. Load a native project and a blueprint with page instances. Click **Live** and select an instance. Enter a Miniserver host name, HTTPS port (usually 443), user with web access and password. Click **Connect**. If prompted for an email code, enter the code and password and connect again.
2. The connection uses secure WebSockets (WSS) and Windows certificate validation. For a private certificate or direct IP connection, expand **Certificate** and supply the independently verified SHA-256 fingerprint of the server certificate. This pins the connection to that exact certificate instead of using Windows trust. Live mode requires WSS and does not use FTP.
3. Search **Published states** by room, control, state or UUID. Hover for the full reading and ID. **+ Watch** keeps a reading visible across instance changes. Zoom with the wheel and drag to pan.
4. Studio matches exact published connector IDs. Click a pin to inspect its link. To map an unmatched signal or override a match, select a published state and click **Link pin**. This links the source and all destinations on that blueprint signal for this instance. **Reset link** restores automatic matching. Manual links describe your interpretation of the signal.
5. Green means a nonzero number, blue means zero and a dash means there is no reading. The monitor refreshes with the latest readings every 100 ms, so short pulses can be missed. Disconnecting clears the readings, watch list and manual links. Nothing is written to the blueprint or controller.

The [Miniserver API](https://www.loxone.com/enen/kb/api/) publishes visualization states. Internal timers and logic pins may be unavailable. Live mode displays numeric and text states and cannot force values. The test suite uses a local TLS WebSocket simulator and an offscreen editor with fictional data. Set `LOXONESTUDIO_LIVE_PREVIEW` to an absolute PNG path to regenerate the preview.

## Manage multiple rooms

For a pattern repeated many times on a single page, open [stored-switch.json](examples/stored-switch.json). **Instances → Find matches** lists each compatible switch separately. See [repeated switches](SUBGRAPHS.md#repeat-a-function-on-the-same-page) for the selection rules.

For an example with two levels of nested calls, open [shading.json](examples/shading.json). Use **Instances → Find matches** to discover compatible pages for `RoomShade` or `GroupShade`. The [shading guide](SUBGRAPHS.md#reuse-the-shade-controls) explains the button logic and import steps.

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

# LoxoneStudio

LoxoneStudio compiles reusable functions into editable Loxone Config projects. The Windows command-line tool reads JSON definitions and native project XML. You can edit functions, wire blocks and change per-room parameters without rebuilding the tool.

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

Native export supports user-defined functions with Boolean signal ports, Boolean and Duration parameters, and the six primitives listed in [the guide](SUBGRAPHS.md). Each native page can host one top-level call containing multiple nested calls. Live variable reads and writes, variable remanence, execution sequencing and the dark Blueprint editor are pending. The tool has no deployment command.

See [design decisions](DESIGN.md) for the intended editor and compiler behavior.

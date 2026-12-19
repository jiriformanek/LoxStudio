# LoxoneStudio

**A Blueprint-based programming environment for Loxone smart homes.**

LoxoneStudio is a Windows editor for creating, organizing and reusing home automation logic. Define a function once, use it across rooms with different parameters and hardware bindings, and compile the result into an editable native Loxone Config project.

![LoxoneStudio room Blueprint with lighting, shading and heating sections](docs/room-blueprint.png)

*Screenshots show a fictional demo house with synthetic device bindings.*

## What you can do

| Area | Features |
| --- | --- |
| Blueprint editor | Nested functions, typed inputs and outputs, parameters, categories, tabs, resizable and dockable panels, multi-selection, undo, auto layout and wire connectors. |
| Room and house design | Independent Studio pages with many-to-many Config page mapping, room sections, schematic floor plans, garden zones and accessories. |
| Hardware bindings | Physical and virtual inputs and outputs, room assets, global I/O, published signals and direct access to native ports. |
| Reusable logic | Function calls, nested configuration exposure, compile-time conditions, typed bundles, mapping assets and array reductions. |
| Native configuration | Native block properties, port tooltips, weekly schedules, app presentation and visibility settings. |
| Users and permissions | Manage group membership and room/category access, inspect inherited permissions, and optionally fine-tune individual controls in App Preview. |
| Compiler | Native block generation, function expansion, optional branch elimination, connection validation, optimization and export review. |
| Live tools | Miniserver connection profiles, live monitoring of graph pins and supported room assets, function instance selection, program read, comparison and reviewed upload. |
| Offline tools | Function simulation, repeated-pattern discovery, extraction, hardware synchronization and app preview. |

## Work with your rooms

Create a Studio page for a room, link it to one or more Config pages, and organize its logic into **Lights**, **Shades**, **Heat**, **Audio** and **Others**. The room Blueprint can mix native blocks and shared function calls. Open a function in a separate tab to edit its implementation.

The House view brings together multiple levels, equipment, hardware bindings and linked systems. It uses schematic plans that can be refined for a particular workspace.

![House overview showing two levels and garden with hardware bindings](docs/house-overview.png)

Use **Room layout** to place schematic windows, lights, buttons, heating sources, speakers, temperature sensors and motion sensors. Bind the symbols to physical or virtual channels, configure shading and group windows or lights. Typed asset pins in a Blueprint carry room data or grouped signals when needed, and individual pins remain available for wiring.

![Room layout showing bound lights, window, buttons, heater and sensors](docs/room-layout.png)

## Reuse your automation logic

A function has an editable visual graph, typed ports and per-instance parameter overrides. It can contain native blocks or more functions. Compile-time **If / Else** choices let the same function include only the logic required by a specific room. Expose the settings of internal native blocks so each call can configure schedules and presentation, including settings exposed through nested functions.

![Wall Heating function showing timed boost and compile-time choices](docs/wall-heating.png)

The included examples demonstrate:

- [Room lighting](examples/room-lighting.json) with configurable button and light circuits, automatic shutoff and motion-aware logic.
- [Room shading](examples/shade-control.json) with click recognition, automatic shading and reusable controller settings.
- [Wall heating](examples/wall-heating.json) with independent or floor-dependent operation, weekly schedules, manual control and optional timed fast heating.
- [Shared functions across rooms](examples/floor.json) with typed data and reusable calls.

Published signals provide a named interface for sharing Boolean and numeric states across the house. Each function can use a published signal by default and override it for one call. Room mapping assets associate device contacts with lights or groups and expand them during compilation.

## Native settings and app preview

Inspect supported native controller parameters, weekly schedules and visibility. Set presentation names, rooms, categories and other supported app properties without leaving the Studio workspace. The offline preview displays the resulting app controls using illustrative states.

![Offline app preview for the demo project](docs/app-preview.png)

### Manage access

Open **Users & groups** from the main toolbar to edit memberships and permissions. Start with **Rooms** and **Categories** to apply access across controls. The permission hierarchy shows the selected user's group paths and the estimated internal and external results.

In **App Preview**, select a user or group to see their controls. Enable **Show all controls** to inspect hidden controls, and **Edit block overrides** to adjust an individual control. Open its details to choose inherited, internal, external, both or restricted access. **Reset function overrides** in the permission hierarchy clears editable direct assignments across users and groups while preserving scope settings.

Permission results are Studio estimates. Room and category restrictions take precedence in the preview, and full-access groups are protected. Save the workspace and review the compiled changes in Config to verify native permission behavior before deployment. User credentials remain managed in Config.

## Compile and deploy

1. Open a native Loxone Config project in Studio and create or load a Blueprint workspace.
2. Define functions, connect room assets and map hardware. Validate the workspace with **F5**.
3. Select **Compile**, review the native block and wiring changes, and export a `.Loxone` file.
4. Open the export in Loxone Config (close an already-open copy first). The generated native blocks and connections can be edited in Config.

Studio supports importing the original Config hardware inventory and retains its native document structure, including virtual I/O and communication settings. The current native adapter targets project format **285**. Hardware behavior and an installation's compatibility should be verified before sending a changed program to a Miniserver.

For supported Miniserver connections, use the connection panel to read and compare the server program, monitor live states or review a compiled upload. Gen 1 connections and newer Miniservers use their respective supported authentication and transport paths. Saved passwords use Windows Credential Manager. Use a trusted network for FTP transfers.

![Live Blueprint monitoring and published states](docs/live-monitor.png)

## Getting started

### Requirements

- Windows x64
- .NET 10 SDK to build and develop, or the .NET 10 Desktop Runtime to run a published executable
- An existing Loxone Config project for hardware-aware compilation and live tools

Run from the repository root in PowerShell:

```powershell
.\publish.ps1
```

Open `Build\LoxoneStudio.exe`. To develop or run directly from source:

```powershell
dotnet run --project src/LoxoneStudio.Editor
```

Open a bundled example such as [RoomLight](examples/lighting.json) to explore the function editor without hardware. The [workspace guide](docs/workspace.md) explains how to map functions to a source Config project. A local `Home.loxstudio` file beside the executable can open your own workspace automatically on startup.

### Build and test

```powershell
dotnet build LoxoneStudio.slnx -c Release
dotnet test tests/LoxoneStudio.Tests -c Release
dotnet test tests/LoxoneStudio.Editor.Tests -c Release
```

The test suite covers expansion, native XML preservation, optional functionality, signal and hardware binding, simulation, schedules, room mappings, live connection protocols and editor interactions. Private integration fixtures are optional and are kept locally.

## Documentation

- [Roadmap](docs/roadmap.md) — planned improvements to users, previews, layouts and logic authoring
- [Editor guide](docs/editor-guide.md) — rooms, Blueprint editing, native settings, app preview and Miniserver tools
- [Workspace guide](docs/workspace.md) — import, matching, synchronization, compiler and scenarios
- [Studio tools](docs/studio-tools.md) — simulation, extraction and reusable patterns
- [Writing subgraphs](SUBGRAPHS.md) — function language, native blocks and compiler rules
- [Design decisions](DESIGN.md) — data model and compiler architecture

## Project data and privacy

Keep personal Blueprint workspaces, `.loxstudio` launch files, native Config files, Miniserver backups and credentials on your own machine. The repository excludes local project files and `Build/`, `Sample/` and `.tools/`. Public examples and documentation use generic or synthetic data.

LoxoneStudio is an independently developed project for the Loxone ecosystem.

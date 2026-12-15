# LoxoneStudio design decisions

## Ownership and migration

Loxone Config owns commissioning and device configuration. Studio imports projects with existing logic intact. Users can migrate selected sections, leave other pages under native ownership or start from an empty program. The original fixture stays unchanged. Export always writes a separate editable project.

Every native integration must survive export, including virtual inputs, virtual commands, protocol settings, custom code and unrecognized extensions. Treat object IDs and connector IDs as separate opaque identities. Never infer that two endpoints are interchangeable from matching display names. Report missing or incompatible bindings before generating a replacement.

## Programming model

Users build their own functions from native primitives, wrappers and other functions. A definition controls the shared implementation. Each instance has its own bindings, parameters and state. Functions can be private to a parent or shared across the project. Changing one definition should update all instances while preserving deliberate overrides.

- Data pins carry typed signals. Execution pins describe events and actions. Execution order, cancellation and repeated triggers require explicit semantics before lowering to native blocks.
- Local variables are transient in the first model. Instance and global state can opt in to remanence. Values default to non-remanent. The expander records storage requirements without claiming that the Miniserver has allocated them.
- Structured pins group related values. The prototype matches field names, nested array indices and scalar types. An indexed wire such as `in.rooms[]` → `room[].in.sensors` expands once per supplied count. Array lengths and repetition counts are known at compile time.
- Runtime inputs, per-instance parameters, compile-time feature switches and outputs stay distinct. Eliminate disabled branches only when doing so preserves external effects, independent timers, device commands and visualization behavior.

## Editor and export

Target a dark WPF workspace with Blueprint-style interaction, a continuously pannable canvas and independent logical graphs. Keep rendering separate from compilation and measure interaction performance before committing to a canvas library. Use a mapping table from graph, group or instance to native page. Multiple graphs may share a native page. One graph can span several native pages.

## Next integration test

Use the lighting on pages 103 and 202 to test the first end-to-end translation. Bind the physical sensor on one page and the memory reference on the other to compatible logical inputs. Preserve the original hardware, lighting scenes, external connections and native IDs. Expose both timing values as parameters. Surface other discrepancies for review before changing behavior. Verify both exported pages offline in Loxone Config before considering any deployment.

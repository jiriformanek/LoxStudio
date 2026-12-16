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

The dark WPF editor draws nodes and wires on a pannable canvas. It edits the same subgraph program consumed by the CLI. The optional per-function `layout` maps node keys, including `in` and `out`, to logical canvas positions. These positions have no effect on native layout or execution. The editor keeps undo snapshots in memory and writes JSON through a temporary file.

Ordinary calls occupy a whole Config page. Repeated calls identify their anchor block by native ID and match their neighbors through wiring. The compiler expands each call separately, checks for overlapping native objects and writes each page once. Generated IDs include the anchor ID for repeated calls. Non-repeated calls keep their existing IDs.

## Subgraph compilation

The command-line frontend reads named subgraphs and page calls from JSON. Each call resolves its own parameters, including defaults and arguments passed from a parent. The compiler specializes each call into a Core function and records the native settings by instance path. The existing expander checks pin types, follows connections through function boundaries and produces flat wires. Preview stops here. The native writer then binds references and applies the page edits in memory before creating a new file.

Only the primitive catalog and XML writer need to know about native connectors. The [RoomLight example](examples/lighting.json) owns its topology. The original lighting CLI translates its older arguments into page calls for the bundled example.

## First native translation

The lighting plan maps each RoomLight instance to a native page. Page 103 binds motion to a physical sensor and page 202 binds it to a memory reference. Start delay and timeout vary by room. Each instance expands to five native blocks and ten wires. Two separate trigger slots in the graph become two input links on one native timer connector.

The compiler keeps the existing controller profile, scenes, hardware bindings and native identities. It locates the timeout by remanence during migration and preserves existing AND input order. For new blocks, IDs derive from the page ID, instance path and connector key so that reordering the plan keeps identities stable. Tests cover generation from an unwired controller and migration of both existing pages. Offline Config verification covers the migrated project.

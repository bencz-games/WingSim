# WingSim.Scripting

Compiles and hosts the C# scripts of an aircraft package (`data/aircraft/<id>/scripts/*.cs`) with Roslyn, in a
collectible `AssemblyLoadContext`, at package load. Scripts are trusted code (like X-Plane plugins or MSFS WASM): no
sandbox.

## Main types

| Type | File | Role |
|---|---|---|
| `ScriptCompiler`, `CompiledScripts`, `ScriptCompilationException` | `ScriptCompiler.cs` | Roslyn compilation against `WingSim.Sdk` + `WingSim.Core` + the runtime; finds every non-abstract `AircraftScript`; errors with file/line. |
| `ScriptHost` | `ScriptHost.cs` | Instantiates the scripts, gives each an `IAircraftContext`, calls `OnLoad`/`OnStart`/`OnSimulate`/`OnFrame` in declaration order; disposal unloads the assembly. |

Compilation dominates aircraft load time (≈ 10–15 s, backlog 08 §1); a compiled-assembly cache keyed by source hash is
proposed in doc 09 step E3.

## Dependencies

`WingSim.Core`, `WingSim.Sdk`, `Microsoft.CodeAnalysis.CSharp`. Used by `WingSim.Simulation/AircraftInstance`.

## Where to start reading

`ScriptHost.cs`, then `ScriptCompiler.cs`.

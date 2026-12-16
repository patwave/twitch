// SPDX-License-Identifier: GPL-2.0-or-later
// Construit extension/sound-guard.wasm à partir du cœur de Sound Guard (obs/sound-guard-plugin/src).
// Usage : dotnet fsi extension/wasm/build.fsx [chemin/vers/em++]
// em++ est cherché, dans l'ordre : l'argument, $EMSDK/upstream/emscripten/em++, puis le PATH.
open System
open System.Diagnostics
open System.IO

let here = __SOURCE_DIRECTORY__
let core = Path.GetFullPath(Path.Combine(here, "..", "..", "obs", "sound-guard-plugin", "src"))
let output = Path.GetFullPath(Path.Combine(here, "..", "sound-guard.wasm"))

let emxx =
    match fsi.CommandLineArgs |> Array.tail with
    | [| path |] -> path
    | _ ->
        match Environment.GetEnvironmentVariable "EMSDK" with
        | null | "" -> "em++"
        | sdk -> Path.Combine(sdk, "upstream", "emscripten", "em++")

let exports =
    [ "sg_create"; "sg_configure"; "sg_restart"; "sg_buffer"; "sg_max_frames"; "sg_process"
      "sg_reference_lufs"; "sg_momentary_lufs"; "sg_min_gain_db"; "sg_min_cut_db"; "sg_min_tone_cut_db"; "sg_tone_hz"; "sg_min_ear_cut_db"; "sg_reset_report"
      "sg_learned_seconds"; "sg_warmup_seconds"; "sg_trusted"; "sg_protects_while_learning" ]
    |> List.map (sprintf "_%s")
    |> String.concat ","

let args =
    [ "-std=c++17"; "-O3"; "-fno-exceptions"
      // WASM autonome : pas de colle JavaScript, la mémoire et les fonctions sont exportées
      "-sSTANDALONE_WASM"; "--no-entry"; "-sALLOW_MEMORY_GROWTH=1"
      sprintf "-sEXPORTED_FUNCTIONS=[%s]" exports
      "-I"; core
      Path.Combine(core, "sound-guard-core.cpp"); Path.Combine(core, "sound-guard-treatments.cpp")
      Path.Combine(here, "sound-guard-wasm.cpp")
      "-o"; output ]

let psi = ProcessStartInfo(emxx)
for a in args do psi.ArgumentList.Add a
let p = Process.Start psi
p.WaitForExit()
if p.ExitCode <> 0 then
    eprintfn "em++ failed (exit %d)" p.ExitCode
    exit p.ExitCode
printfn "wrote %s (%d bytes)" output (FileInfo(output).Length)

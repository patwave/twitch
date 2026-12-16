// SPDX-License-Identifier: GPL-2.0-or-later
// Prépare l'envoi sur addons.mozilla.org : reconstruit le WASM, puis écrit dans extension/dist/
//   gentle-stream-<version>.zip         l'extension, à téléverser
//   gentle-stream-<version>-source.zip  les sources demandées pour le code compilé (le WASM), avec BUILD.md
// Usage : dotnet fsi extension/package.fsx [chemin/vers/em++]
open System
open System.Diagnostics
open System.IO
open System.IO.Compression
open System.Text.RegularExpressions

let here = __SOURCE_DIRECTORY__
let root = Path.GetFullPath(Path.Combine(here, ".."))
let dist = Path.Combine(here, "dist")

// 1. le WASM, toujours reconstruit : l'archive ne doit pas porter un binaire en retard sur les sources
let build =
    let psi = ProcessStartInfo("dotnet")
    for a in [ "fsi"; Path.Combine(here, "wasm", "build.fsx") ] @ (fsi.CommandLineArgs |> Array.tail |> List.ofArray) do
        psi.ArgumentList.Add a
    Process.Start psi
build.WaitForExit()
if build.ExitCode <> 0 then
    eprintfn "WASM build failed"
    exit build.ExitCode

let version =
    let m = Regex.Match(File.ReadAllText(Path.Combine(here, "manifest.json")), "\"version\"\\s*:\\s*\"([^\"]+)\"")
    if not m.Success then failwith "no version in manifest.json"
    m.Groups.[1].Value

// fichiers de l'extension, relatifs à extension/
let extensionFiles =
    [ "manifest.json"; "background.js"; "content.js"; "engine.js"; "sound-guard-processor.js"; "sound-guard.wasm"
      "popup.html"; "popup.css"; "popup.js"; "LICENSE"; "icons/gentle-stream.svg" ]

// sources, relatives à la racine du dépôt : de quoi reconstruire le WASM à l'identique
let sourceFiles =
    [ for f in extensionFiles do
          if f <> "sound-guard.wasm" then yield "extension/" + f
      yield! [ "extension/BUILD.md"; "extension/README.md"; "extension/package.fsx"
               "extension/wasm/build.fsx"; "extension/wasm/sound-guard-wasm.cpp"
               "obs/sound-guard-plugin/src/sound-guard-core.hpp"; "obs/sound-guard-plugin/src/sound-guard-core.cpp"
               "obs/sound-guard-plugin/src/sound-guard-treatments.hpp"
               "obs/sound-guard-plugin/src/sound-guard-treatments.cpp" ] ]

let zip (path: string) (baseDir: string) (files: string list) =
    if File.Exists path then File.Delete path
    use archive = ZipFile.Open(path, ZipArchiveMode.Create)
    for f in files do
        let full = Path.Combine(baseDir, f)
        if not (File.Exists full) then failwithf "missing %s" full
        archive.CreateEntryFromFile(full, f, CompressionLevel.Optimal) |> ignore // f garde des « / »
    printfn "wrote %s (%d files)" path files.Length

Directory.CreateDirectory dist |> ignore
zip (Path.Combine(dist, sprintf "gentle-stream-%s.zip" version)) here extensionFiles
zip (Path.Combine(dist, sprintf "gentle-stream-%s-source.zip" version)) root sourceFiles

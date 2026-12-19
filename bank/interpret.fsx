// Interprète les mouvements d'une œuvre (usage et détails dans Interpret.fs, compilé aussi dans la CLI bank).
//   dotnet fsi bank/interpret.fsx <dossier d'œuvre | mouvement.mid> [...] [--skip tempo,dynamics,phrase,ornaments,pedal]
#r "nuget: Tomlyn, 0.19.0"
#load "Midi.fs" "Interpretation.fs" "Tempo.fs" "Dynamics.fs" "Phrase.fs" "Ornaments.fs" "Pedal.fs" "Interpret.fs"
try Interpret.run (fsi.CommandLineArgs |> Array.skip 1)
with e -> eprintfn "%s" e.Message; exit 1

// Lance l'étape tempo seule : usage et détails dans Tempo.fs (compilé aussi dans la CLI bank).
#r "nuget: Tomlyn, 0.19.0"
#load "Midi.fs" "Interpretation.fs" "Tempo.fs"
Tempo.run (fsi.CommandLineArgs |> Array.skip 1)

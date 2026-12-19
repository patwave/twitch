// Lance l'étape pedal seule : usage et détails dans Pedal.fs (compilé aussi dans la CLI bank).
#r "nuget: Tomlyn, 0.19.0"
#load "Midi.fs" "Interpretation.fs" "Pedal.fs"
Pedal.run (fsi.CommandLineArgs |> Array.skip 1)

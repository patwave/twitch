// Lance l'étape ornaments seule : usage et détails dans Ornaments.fs (compilé aussi dans la CLI bank).
#r "nuget: Tomlyn, 0.19.0"
#load "Midi.fs" "Interpretation.fs" "Ornaments.fs"
Ornaments.run (fsi.CommandLineArgs |> Array.skip 1)

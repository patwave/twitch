// Lance l'étape phrase seule : usage et détails dans Phrase.fs (compilé aussi dans la CLI bank).
#r "nuget: Tomlyn, 0.19.0"
#load "Midi.fs" "Interpretation.fs" "Phrase.fs"
Phrase.run (fsi.CommandLineArgs |> Array.skip 1)

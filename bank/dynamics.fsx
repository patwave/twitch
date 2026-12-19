// Lance l'étape dynamics seule : usage et détails dans Dynamics.fs (compilé aussi dans la CLI bank).
#r "nuget: Tomlyn, 0.19.0"
#load "Midi.fs" "Interpretation.fs" "Dynamics.fs"
Dynamics.run (fsi.CommandLineArgs |> Array.skip 1)

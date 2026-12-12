/// Encodage OSC 1.0 minimal (s, i, f) et envoi UDP vers Pure Data.
module TwitchOsc.Osc

open System
open System.Net.Sockets
open System.Text

type OscArg =
    | S of string
    | I of int
    | F of float32

/// Chaîne OSC : octets UTF-8 + au moins un 0, complétée à un multiple de 4.
let private oscString (s: string) =
    let bytes = Encoding.UTF8.GetBytes s
    let padded = (bytes.Length / 4 + 1) * 4
    Array.append bytes (Array.zeroCreate (padded - bytes.Length))

let private int32BE (v: int) =
    let b = BitConverter.GetBytes v
    if BitConverter.IsLittleEndian then Array.Reverse b
    b

let private float32BE (v: float32) =
    let b = BitConverter.GetBytes v
    if BitConverter.IsLittleEndian then Array.Reverse b
    b

/// Construit le paquet OSC complet (adresse, type tags, arguments).
let encode (address: string) (args: OscArg list) : byte[] =
    let tags =
        args
        |> List.map (function
            | S _ -> 's'
            | I _ -> 'i'
            | F _ -> 'f')
        |> Array.ofList
        |> String

    let payload =
        args
        |> List.map (function
            | S s -> oscString s
            | I i -> int32BE i
            | F f -> float32BE f)
        |> Array.concat

    Array.concat [ oscString address; oscString ("," + tags); payload ]

/// Client UDP unique, créé au premier envoi.
type Sender(host: string, port: int) =
    let client = lazy (new UdpClient())

    member _.Send(address: string, args: OscArg list) =
        try
            let packet = encode address args
            client.Force().Send(packet, packet.Length, host, port) |> ignore
        with ex ->
            eprintfn "Erreur d'envoi OSC %s : %s" address ex.Message

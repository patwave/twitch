/// Vérification de la signature Twitch EventSub (HMAC SHA256).
module TwitchOsc.Signature

open System
open System.Security.Cryptography
open System.Text

/// Twitch signe : Message-Id + Message-Timestamp + corps brut.
/// Header attendu : Twitch-Eventsub-Message-Signature: sha256=<hex>
let verify (secret: string) (messageId: string) (timestamp: string) (rawBody: byte[]) (signatureHeader: string) =
    if String.IsNullOrEmpty secret
       || String.IsNullOrEmpty signatureHeader
       || String.IsNullOrEmpty messageId
       || String.IsNullOrEmpty timestamp
       || not (signatureHeader.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase)) then
        false
    else
        let received =
            try
                Some(Convert.FromHexString(signatureHeader.Substring 7))
            with _ ->
                None

        match received with
        | None -> false
        | Some received ->
            let message = Array.append (Encoding.UTF8.GetBytes(messageId + timestamp)) rawBody
            use hmac = new HMACSHA256(Encoding.UTF8.GetBytes secret)
            let expected = hmac.ComputeHash message
            CryptographicOperations.FixedTimeEquals(ReadOnlySpan received, ReadOnlySpan expected)

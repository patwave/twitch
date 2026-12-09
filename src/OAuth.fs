/// Flux OAuth manuel pour régénérer CHAT_OAUTH_TOKEN (bouton « Renouveler le token »).
module TwitchOsc.OAuth

open System
open System.Collections.Generic
open System.Net
open System.Net.Http
open System.Text.Json
open TwitchOsc.Config

let scopes = "chat:read moderator:read:followers"

let authorizeUrl (t: TwitchConfig) =
    $"https://id.twitch.tv/oauth2/authorize?client_id={Uri.EscapeDataString t.ClientId}"
    + $"&redirect_uri={Uri.EscapeDataString t.OAuthRedirectUri}"
    + $"&response_type=code&scope={Uri.EscapeDataString scopes}&force_verify=true"

let private back =
    """<p><a href="/" style="color:#9146ff;">← Retour à la page principale</a></p>"""

let successPage (token: string) =
    $"""<!DOCTYPE html>
<html lang="fr">
<head><meta charset="utf-8"><title>Token renouvelé</title>
<style>body{{font-family:system-ui,sans-serif;margin:1rem;max-width:560px;}}
h1{{font-size:1.2rem;color:#0d8050;}} pre{{background:#f5f5f5;padding:1rem;overflow:auto;word-break:break-all;}}
button{{background:#9146ff;color:#fff;border:none;padding:0.5rem 1rem;border-radius:6px;cursor:pointer;margin-top:0.5rem;}}
button:hover{{background:#772ce8;}} .msg{{color:#555;margin:1rem 0;}}</style></head>
<body>
<h1>Token renouvelé</h1>
<p class="msg">Collez la valeur ci-dessous dans votre fichier <code>.env</code>, dans <code>CHAT_OAUTH_TOKEN=</code>, puis redémarrez l’app.</p>
<pre id="token">{WebUtility.HtmlEncode token}</pre>
<button type="button" id="copy">Copier</button>
<p class="msg" id="copy-ok" style="display:none;color:#0d8050;">Copié dans le presse-papier.</p>
{back}
<script>
document.getElementById('copy').onclick = function() {{
  navigator.clipboard.writeText(document.getElementById('token').textContent).then(function() {{
    document.getElementById('copy-ok').style.display = 'block';
  }});
}};
</script>
</body></html>"""

let errorPage (message: string) =
    let message = if String.IsNullOrEmpty message then "Erreur inconnue" else message

    $"""<!DOCTYPE html>
<html lang="fr">
<head><meta charset="utf-8"><title>Erreur</title>
<style>body{{font-family:system-ui,sans-serif;margin:1rem;max-width:560px;}} .err{{color:#c00;}} a{{color:#9146ff;}}</style></head>
<body>
<h1 class="err">Erreur</h1>
<p class="err">{WebUtility.HtmlEncode message}</p>
{back}
</body></html>"""

let private http = new HttpClient()

/// Échange le code d'autorisation contre un access token. Renvoie la page HTML à afficher.
let exchangeCode (t: TwitchConfig) (code: string) =
    task {
        if t.ClientId = "" || t.ClientSecret = "" then
            return errorPage "TWITCH_CLIENT_ID ou TWITCH_CLIENT_SECRET manquant."
        else
            try
                let form =
                    new FormUrlEncodedContent(
                        [ KeyValuePair("client_id", t.ClientId)
                          KeyValuePair("client_secret", t.ClientSecret)
                          KeyValuePair("code", code)
                          KeyValuePair("grant_type", "authorization_code")
                          KeyValuePair("redirect_uri", t.OAuthRedirectUri) ]
                    )

                use! res = http.PostAsync("https://id.twitch.tv/oauth2/token", form)
                let! body = res.Content.ReadAsStringAsync()
                use doc = JsonDocument.Parse body
                let root = doc.RootElement

                match root.TryGetProperty "access_token" with
                | true, tok -> return successPage (tok.GetString())
                | _ ->
                    let msg =
                        match root.TryGetProperty "message" with
                        | true, m -> m.GetString()
                        | _ -> $"HTTP {int res.StatusCode}"

                    return errorPage msg
            with ex ->
                return errorPage ex.Message
    }

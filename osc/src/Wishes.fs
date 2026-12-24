/// La liste de vœux (!wishes) : ce que des dons permettraient, et où donner. Tout vient d'un fichier tenu à la main,
/// STATE_DIR/wishes.json, relu à chaque demande : changer l'adresse ou le montant ne demande ni compilation ni
/// redémarrage. Aucun lien avec la plateforme de dons : ni clé, ni nom de donateur ne passe par ici.
///
///   { "url": "https://…", "goal": 400, "received": 0, "wish": "un an de serveur plus puissant", "year": 2027 }
///
/// Sans fichier, ou sans adresse en https, la commande se tait : rien n'est annoncé avant que la page de dons existe.
module TwitchOsc.Wishes

open System
open System.IO
open System.Text.Json

type Wish =
    { Url: string
      /// Ce que l'argent paierait, en quelques mots
      What: string
      /// Euros pour l'année entière
      Goal: decimal
      Received: decimal
      /// L'année que ces dons paieront (pas forcément celle en cours : on peut donner d'avance)
      Year: int }

let read (path: string) : Wish option =
    try
        if not (File.Exists path) then None
        else
            use doc = JsonDocument.Parse(File.ReadAllText path)
            let racine = doc.RootElement
            let texte (nom: string) =
                match racine.TryGetProperty nom with
                | true, v when v.ValueKind = JsonValueKind.String -> v.GetString().Trim()
                | _ -> ""
            let nombre (nom: string) =
                match racine.TryGetProperty nom with
                | true, v when v.ValueKind = JsonValueKind.Number -> max 0m (v.GetDecimal())
                | _ -> 0m
            let url = texte "url"
            if not (url.StartsWith("https://", StringComparison.Ordinal)) || texte "wish" = "" || nombre "goal" = 0m || nombre "year" = 0m then None
            else
                Some { Url = url; What = texte "wish"; Goal = nombre "goal"
                       Received = nombre "received"; Year = int (nombre "year") }
    with e ->
        eprintfn "wishes: %s: %s" path e.Message
        None

let private euros (n: decimal) = n.ToString("0.##", Globalization.CultureInfo.GetCultureInfo "fr-FR") + " €"

/// Un seul message ; l'adresse le finit, sans point derrière, pour rester cliquable.
let message (w: Wish) =
    let ou = if w.Received >= w.Goal then $"objectif atteint pour {w.Year}, merci !" else $"{euros w.Received} sur {euros w.Goal} pour {w.Year}."
    $"Liste de vœux : {w.What}, {ou} Un don est libre et ne donne aucun avantage : tout reste ouvert à tous. {w.Url}"

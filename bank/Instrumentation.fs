// Instrumentation d'un MIDI de la banque : pour chaque voix du descriptif, son canal MIDI et le rendu
// du son qu'elle a choisi. Compilé dans la commande bank (bank play).
//
// <œuvre>.toml, [[voices]] track + instrument + sound → instrumentation.toml (racine de la banque),
// son → sfont { banque, programme } ; la piste MIDI du même nom donne le canal.
module Instrumentation
open System.IO
open Tomlyn
open Tomlyn.Model

/// Rendu soundfont d'un son : banque (à partir de 0, comme dans la soundfont) et programme General MIDI
/// numéroté de 1 à 128, comme dans les tables GM (41 = Violin). Pd reçoit le programme moins 1.
/// Trille : comment ce son rend un trille marqué legato par ornaments.fsx — "notes" (tel quel), "bend"
/// (une note tenue, les autres hauteurs au pitch bend : un seul coup d'archet), "legato" (instrument qui
/// enchaîne lui-même, contrôleur 68). TrilleVelocite : ajoutée à la note tenue d'un trille au pitch bend — un
/// échantillon tenu s'épanouit, les notes rapides qui l'entourent n'en jouent que l'attaque : sans elle, le trille
/// sonne plus près et plus fort que la phrase (valeur propre à chaque soundfont). Soundfont : le fichier qui
/// rend ce son (`font` du son, sinon `soundfont` en tête du catalogue), cherché par Pd dans stream-midi/soundfonts.
/// Resonance : en noires, durée pendant laquelle une note d'un son pincé ou frappé continue de sonner après
/// son relâchement écrit (`ring` ; 0 = relâchée telle quelle) — jusqu'à la même hauteur rejouée au plus.
/// Volume : volume par défaut des voix de ce son (contrôleur 7 ; `volume` du son, sinon 100) — l'équilibre
/// entre sons d'une soundfont (un hautbois y sonne aussi fort qu'un pupitre de cordes). Le `volume` d'une
/// voix du descriptif l'emporte.
/// Sfz : instrument SFZ qui rend ce son (`sfz = { file = ... }` au lieu de `sfont`), joué par un [else/sfz~] propre à
/// la voix, à sec ; "" pour un son de soundfont (Soundfont, Banque et Programme ne servent alors qu'à lui).
/// Vst : plugin VST qui rend ce son (`vst = { plugin = "uaudio_ravel.vst3", preset? }`), joué par une
/// boîte VST du lecteur (pd/vst.pd) ; son fichier se cherche dans les dossiers de plugins de macOS (cheminPlugin).
/// Preset : réglage du plugin, chemin relatif à la banque ; par défaut presets/<nom du son>.vstpreset
/// (la touche p de bank play l'écrit). Fallback : son libre qui le remplace quand BANK_VST écarte le plugin (serveur Linux,
/// qui n'a que CA-72 : `vst = { plugin = …, fallback = "grand-piano" }`).
/// Salle : envoi de la voix vers la salle commune du lecteur (`hall`, 0-127) ; par défaut 0 pour une soundfont,
/// qui porte déjà sa salle dans ses échantillons, et 64 pour un SFZ, enregistré sec.
/// Compression : seuil (dB plein échelle), ratio et gain de rattrapage (dB) du compresseur de la voix
/// (`compress = { threshold, ratio, gain? }`), qui règle avec le volume et la salle la distance de la voix
/// (un soliste devant : dynamique resserrée, puis remonté) ; ratio 1 = aucune.
/// Articulations : un SFZ à keyswitches (VSCO) joue tout avec sa touche par défaut, l'archet tenu, qui attaque
/// lentement : une note courte n'y parle pas. `articulations = { long = "c2", short = "d2", short_below = 0.25,
/// skip_attack_below = 0.25 }` : à la lecture, les notes répétées courtes et détachées prennent la touche short
/// (spiccato ; facultative), les autres la touche long ; skip_attack_below (facultatif, secondes) fait sauter l'attaque
/// des notes plus courtes (contrôleur 102 de VSCO, offset dans l'échantillon) : (long, short ou -1, seuil, seuil du saut ou 0).
/// Liaisons : `slurs = true` dans un sfz préparé par bank/sfzbow.fsx ; à la lecture, le contrôleur 20 dit à chaque note si elle a
/// son coup d'archet (détachée, début de liaison) ou si elle est prise dans une liaison (Player.fs).
/// Ensemble : `ensemble = { repeat_gap_ms = 60, drift_ms = 6, note_ms = 5 }` dans un sfz ; à la lecture, une note rejouée sur la même
/// hauteur est précédée d'un silence, et la voix s'écarte de la mesure : une dérive lente et un écart par note (écarts types).
/// trill_start_drop : vélocité retirée à la première note d'une trille, qui a seule le coup d'archet.
/// rebow_s : une note plus longue change d'archet en route (les prises de VSCO s'arrêtent après 10 à 12 s). 0 : jamais.
/// Tremolo : `tremolo_below_ms = 90` dans un sfz : une série de notes répétées plus rapprochées que cela devient une note tenue,
/// jouée avec le trémolo enregistré (contrôleur 21, SFZ de bank/sfzstroke.fsx --tremolo). 0 : jamais. Une voix du descriptif peut le
/// remplacer : un tempo plus retenu écarte les doubles croches au-delà du seuil du catalogue.
/// Battement : `written_trill = { rubato = 0.2, swell = 12 }` dans un sfz : un battement écrit en toutes notes (deux hauteurs voisines
/// alternées, à moins de 90 ms) part et finit plus lent que son milieu (rubato, part de l'écart), et enfle puis retombe (swell, en vélocité).
/// Archet : `bow = { gap_ms = 110, slur_ms = 120 }` dans un sfz qui suit les liaisons : silence après une liaison, avant le coup
/// d'archet suivant ; entrée fondue des notes liées, sous la précédente qui se prolonge (contrôleur 23 des SFZ de bank/sfzbow.fsx et
/// sfzstroke.fsx). Une voix du descriptif peut le remplacer, et ajouter pour un mouvement lent every_stroke = true (silence avant tous
/// les coups d'archet) et held_trills = true (trilles sur une seule note tenue dont la hauteur alterne, archet posé), à trill_db près du niveau des autres notes.
/// Ces réglages ne touchent que les notes d'au moins slur_from_ms (300 par défaut) : sur des doubles croches, ils hachent le trait.
/// slur_hold : part de l'entrée d'une note liée pendant laquelle la précédente tient encore (0,5 par défaut) ; un creux y détache des croches liées.
/// slur_damp : 0 à 1, relâchement raccourci (contrôleur 68) de la note quittée sous une liaison ; à 0, sa queue de 0,8 s sonne sous la suivante et un soliste se dédouble.
/// slur_db remonte les notes liées : sans attaque d'archet, elles sont plus faibles que leurs voisines. Sans gap_ms ni slur_ms, la note liée entre d'un coup et la détachée se
/// fond dans la précédente : on entend les coups d'archet à l'envers.
/// Prises : `even = { from_bar = 14, amount = 1.0 }` d'une voix du descriptif : à partir de cette mesure, les prises alternées de
/// l'instrument sont ramenées au même niveau (contrôleur 24, SFZ de bank/sfzeven.fsx) ; amount de 0 à 1.
/// Rapide : `fast_below_ms = 100` dans un sfz : sous cet écart, les notes prennent la version rapide du son (contrôleur 25), dont l'archet est
/// déjà lancé ; le coup d'archet n'a pas le temps de monter. Sans autre retouche ; `steady_below_ms` d'une voix passe avant.
/// Prise fixe : `steady_below_ms = 200` d'une voix du descriptif : les notes plus rapprochées que ce seuil gardent toutes le même
/// échantillon (contrôleur 25, SFZ de bank/sfzsteady.fsx) ; alternées, des doubles croches font entendre des accidents. 0 : jamais.
/// Cordes : `string_ring = 0.5` d'une voix du descriptif : dans un trait qui alterne entre deux cordes, part du temps jusqu'au retour de
/// la même corde où la note continue de sonner sous l'autre (0 : non ; 1 : jusqu'à son retour).
/// Reprises : `repeat_ring = 0.5` d'une voix du descriptif : part de la résonance laissée à une note rejouée aussitôt sur la même hauteur,
/// quand les attaques sont à moins de 0,3 s (0 : coupée par repeat_gap_ms et le relâchement court ; 1 : ni silence ni relâchement court).
/// Répétitions rapides : `fast_repeat_gap = 0.35` d'une voix du descriptif : part du temps entre deux attaques laissée en silence quand la même
/// hauteur est rejouée sous `steady_below_ms`, avec un relâchement court. Sans elle, 8 % et un relâchement long : les deux notes se fondent.
/// Entrée d'un trémolo : `tremolo_lead_drop = 30` d'une voix du descriptif : vélocité retirée à la note détachée jouée juste avant un
/// trémolo enregistré, sur la même hauteur ; `tremolo_end_drop`, à celle qui le termine. `tremolo_skip_ms = 400` (0-500) : le trémolo part plus loin dans l'enregistrement, après son
/// accent de départ, qui sort jusqu'à 10 dB au-dessus de la suite (contrôleur 26, SFZ de bank/sfzstroke.fsx).
/// Traits liés : `fast_slur_overlap = 0.8` d’une voix du descriptif : part de la note suivante pendant laquelle une note liée rapide tient encore
/// (60 ms au plus). Sans lui : 0,45, 45 ms au plus ; dans un trait très vif, la suivante n’était pas encore entrée et chaque note s’entendait séparée.
/// Avec lui, chaque note du trait entre aussi en fondu (contrôleur 23) et l’appui sur le temps est lissé.
/// Rebond d'une danse à trois temps (`bounce` d'une voix du descriptif : une table, ou une liste de tables pour changer d'humeur en route), sur des plages de mesures : un appui par mesure, les temps faibles
/// plus légers (WeakDrop) et plus courts (WeakLength, notes d'un temps au plus), les notes entre les temps plus légères (OffbeatDrop), la ligne
/// qui enfle vers l'aigu (Rise, vélocité par quinte) et le niveau de l'ensemble (Level).
/// Envoi (`hall`) et Serrage (`compress`) : part de salle et compression de la voix sur ces mesures, changées pendant la lecture ; ailleurs, celles
/// de la voix. RepriseVive (`fast_repeat_gap`) : part de silence entre les notes répétées rapides de ces mesures, à la place de celle de la voix.
/// BaisseTremolo (`tremolo_drop`) : vélocité retirée au trémolo enregistré de ces mesures, pour laisser entendre un soliste qui frappe les mêmes notes.
/// C'est la distance : au loin, le son direct baisse (gain) et se resserre, la salle reste (hall au-delà de 127 : l'envoi compense
/// le gain, qui agit avant lui). Jouer plus doucement (level) ne suffit pas : on entend un jeu doux, pas un jeu lointain.
/// Detache (`detach`) : dans un trait de doubles sans liaison écrite, part du temps jusqu'à la note suivante où l'archet tient ; collées, elles s'entendaient liées.
/// CoupsPedale (`pedal_strokes`) : la note posée qui revient à la même hauteur (corde à vide sous des arpèges) change à chaque fois de coup
/// d'archet, de longueur et de force ; toujours la même prise, elle couvrait le trait et trahissait la machine.
/// ArchetMelodique (`melodic_bow`, 0 à 1) : dans un trait détaché, le poids de l'archet suit la mélodie au lieu d'alterner fort-faible : la première
/// note de la mesure et son sommet sont appuyés et plus longs, les notes de passage plus légères et plus courtes. Aucun hasard.
type Rebond = { Plages: (int * int) list; RetraitFaible: float; LongueurFaible: float; RetraitEntre: float; Montee: float; Niveau: float; BaisseTremolo: float; ArchetMelodique: float; CoupsPedale: bool; Detache: float; Envoi: int option; RepriseVive: float option; Serrage: (float * float * float) option }

/// TremoloEcrit (`written_tremolo = { bars = [60, 68], hold = [55, 67] }` d'une voix) : mesures où la partition abrège un trémolo (trois barres
/// sur la hampe), que le MIDI rend en notes tenues ; hold : hauteurs liées d'un bout à l'autre du passage.
/// Plusieurs passages : bars = [84, 85, 94, 95]. Une alternance rapide de deux hauteurs y devient les deux hauteurs tremblées ensemble.
/// MesuresLiees (`slur_bars = [141, 141]` d'une voix) : plages de mesures jouées d'un seul archet, sans liaison écrite (choix d'interprétation).
/// CoupsSepares (`stroke_bars = [22, 25]` d'une voix) : plages de mesures où des notes répétées très vite restent des coups d'archet un par un,
/// en crescendo vers la note d'arrivée, au lieu du trémolo enregistré. Pour un soliste ; un pupitre ferait l'hélicoptère.
///
/// Intentions de jeu (`play`) : en % de la durée de chaque note, et jamais au-delà de ce que le son enregistré permet. Entree : la note liée entre en
/// fondu sous la précédente (0 : d'un coup) ; FinLiaison : part coupée à la fin de la dernière note d'une liaison (0 : elle touche la suivante) ;
/// Repetition : la même chose pour une note suivie de la même hauteur. Montee et Extinction (ms), mesurées sur le son : le temps qu'il met à atteindre
/// son plein niveau, celui qu'il met à s'éteindre une fois relâché. Fichier : la version du SFZ qui sait entrer en fondu (bank/sfzplay.fsx), "" si c'est
/// déjà le cas. Le son du catalogue porte ses propres valeurs (RenduSfont.Jeu) ; une voix les prend, ou les change, par sa ligne
/// `play = { slur_onset?, slur_gap?, repeat_gap? }` (RenduSfont.Intentions). Une voix qui a `play` ne reçoit aucune des retouches ci-dessus.
type Jeu = { Entree: float; FinLiaison: float; Repetition: float; Montee: float; Extinction: float; Fichier: string }
/// La plus grande part d'une note qu'une intention peut prendre (%).
let partMax = 50.0

type RenduSfont = { Jeu: Jeu option; Intentions: Jeu option; CoupsSepares: (int * int) list; MesuresLiees: (int * int) list; TremoloEcrit: (int * int * int list) list; Rebonds: Rebond list; PriseFixe: float; Rapide: float; Cordes: float; Reprise: float; RepriseVive: float; Recouvrement: float; RetraitTremolo: int; RetraitArrivee: int; SautTremolo: float; Soundfont: string; Banque: int; Programme: int; Trille: string; TrilleVelocite: int; Resonance: float; Volume: int; Sfz: string; Vst: string; Preset: string; Salle: int; Seuil: float; Ratio: float; Gain: float; Courbe: (float * float) list; Toucher: (float * (float * float) list) list; Articulations: (int * int * float * float) option; Liaisons: bool; Ensemble: (float * float * float * float * float) option; Tremolo: float; Battement: (float * float) option; Archet: (float * float * bool * bool * float * float * float * float * float) option; Prises: (int * float) option; Famille: string; Libelle: string }

/// `bow` d'un son ou d'une voix : silence (ms), fondu (ms), silence avant tous les coups d'archet, trilles tenues.
let private lireArchet (ou: string) (x: obj) =
    match x with
    | :? TomlTable as b when b.Keys |> Seq.forall (fun k -> List.contains k [ "gap_ms"; "slur_ms"; "every_stroke"; "held_trills"; "trill_db"; "slur_db"; "slur_from_ms"; "slur_hold"; "slur_damp" ]) ->
        let ms (cle: string) = match b.TryGetValue cle with | true, (:? int64 as n) when n >= 0L && n <= 1000L -> float n | true, x -> failwithf "%s: bow %s %O, expected 0-1000" ou cle x | _ -> 0.0
        let oui (cle: string) = match b.TryGetValue cle with | true, (:? bool as t) -> t | true, x -> failwithf "%s: bow %s %O, expected true or false" ou cle x | _ -> false
        let db (cle: string) = match b.TryGetValue cle with | true, (:? int64 as n) when n >= -24L && n <= 6L -> float n | true, (:? float as x) when x >= -24.0 && x <= 6.0 -> x | true, x -> failwithf "%s: bow %s %O, expected -24 to 6" ou cle x | _ -> 0.0
        if b.ContainsKey "trill_db" && not (oui "held_trills") then failwithf "%s: bow trill_db needs held_trills = true" ou
        let tenue = match b.TryGetValue "slur_hold" with | true, x when System.Convert.ToDouble x >= 0.0 && System.Convert.ToDouble x <= 2.0 -> System.Convert.ToDouble x | true, x -> failwithf "%s: bow slur_hold %O, expected 0.0-2.0" ou x | _ -> 0.5
        let etouffe = match b.TryGetValue "slur_damp" with | true, x when System.Convert.ToDouble x >= 0.0 && System.Convert.ToDouble x <= 1.0 -> System.Convert.ToDouble x | true, x -> failwithf "%s: bow slur_damp %O, expected 0.0-1.0" ou x | _ -> 0.0
        Some(ms "gap_ms", ms "slur_ms", oui "every_stroke", oui "held_trills", db "trill_db", db "slur_db", (if b.ContainsKey "slur_from_ms" then ms "slur_from_ms" else 300.0), tenue, etouffe)
    | x -> failwithf "%s: bow %O, expected { gap_ms?, slur_ms?, every_stroke?, held_trills?, trill_db?, slur_db?, slur_from_ms?, slur_hold?, slur_damp? }" ou x

/// Noms General MIDI des programmes 1 à 128 (banque 0).
let nomsGM =
    [| "Acoustic Grand Piano"; "Bright Acoustic Piano"; "Electric Grand Piano"; "Honky-tonk Piano"
       "Electric Piano 1"; "Electric Piano 2"; "Harpsichord"; "Clavinet"; "Celesta"; "Glockenspiel"
       "Music Box"; "Vibraphone"; "Marimba"; "Xylophone"; "Tubular Bells"; "Dulcimer"; "Drawbar Organ"
       "Percussive Organ"; "Rock Organ"; "Church Organ"; "Reed Organ"; "Accordion"; "Harmonica"
       "Tango Accordion"; "Acoustic Guitar (nylon)"; "Acoustic Guitar (steel)"; "Electric Guitar (jazz)"
       "Electric Guitar (clean)"; "Electric Guitar (muted)"; "Overdriven Guitar"; "Distortion Guitar"
       "Guitar Harmonics"; "Acoustic Bass"; "Electric Bass (finger)"; "Electric Bass (pick)"
       "Fretless Bass"; "Slap Bass 1"; "Slap Bass 2"; "Synth Bass 1"; "Synth Bass 2"; "Violin"; "Viola"
       "Cello"; "Contrabass"; "Tremolo Strings"; "Pizzicato Strings"; "Orchestral Harp"; "Timpani"
       "String Ensemble 1"; "String Ensemble 2"; "Synth Strings 1"; "Synth Strings 2"; "Choir Aahs"
       "Voice Oohs"; "Synth Voice"; "Orchestra Hit"; "Trumpet"; "Trombone"; "Tuba"; "Muted Trumpet"
       "French Horn"; "Brass Section"; "Synth Brass 1"; "Synth Brass 2"; "Soprano Sax"; "Alto Sax"
       "Tenor Sax"; "Baritone Sax"; "Oboe"; "English Horn"; "Bassoon"; "Clarinet"; "Piccolo"; "Flute"
       "Recorder"; "Pan Flute"; "Blown Bottle"; "Shakuhachi"; "Whistle"; "Ocarina"; "Lead 1 (square)"
       "Lead 2 (sawtooth)"; "Lead 3 (calliope)"; "Lead 4 (chiff)"; "Lead 5 (charang)"; "Lead 6 (voice)"
       "Lead 7 (fifths)"; "Lead 8 (bass + lead)"; "Pad 1 (new age)"; "Pad 2 (warm)"; "Pad 3 (polysynth)"
       "Pad 4 (choir)"; "Pad 5 (bowed)"; "Pad 6 (metallic)"; "Pad 7 (halo)"; "Pad 8 (sweep)"
       "FX 1 (rain)"; "FX 2 (soundtrack)"; "FX 3 (crystal)"; "FX 4 (atmosphere)"; "FX 5 (brightness)"
       "FX 6 (goblins)"; "FX 7 (echoes)"; "FX 8 (sci-fi)"; "Sitar"; "Banjo"; "Shamisen"; "Koto"; "Kalimba"
       "Bagpipe"; "Fiddle"; "Shanai"; "Tinkle Bell"; "Agogo"; "Steel Drums"; "Woodblock"; "Taiko Drum"
       "Melodic Tom"; "Synth Drum"; "Reverse Cymbal"; "Guitar Fret Noise"; "Breath Noise"; "Seashore"
       "Bird Tweet"; "Telephone Ring"; "Helicopter"; "Applause"; "Gunshot" |]

/// Familles de sons, dans l'ordre où bank play les parcourt (touches ( et )). La famille dit quel
/// instrument on entend, pas quel moteur le rend : le piano Ravel (plugin) est dans keyboards, à côté des
/// pianos des soundfonts et du Salamander. « drums » : les kits de batterie, un élément par touche (General MIDI) ; seule la batterie
/// d'un morceau les joue, et elle ne joue rien d'autre.
let familles = [ "keyboards"; "mallets"; "strings"; "winds"; "percussion"; "voices"; "synths"; "drums"; "effects" ]

/// Famille d'un programme General MIDI (1-128) ; la banque 128 est celle des batteries.
let familleGM (banque: int) (programme: int) =
    if banque = 128 || banque = 120 then "percussion"   // 120 : kits de batterie GS (GeneralUser)
    else
        match programme with
        | p when p <= 8 -> "keyboards"                    // pianos, clavecin, clavinet
        | p when p <= 16 -> "mallets"                     // claviers à percussion : célesta, glockenspiel, vibraphone, marimba, cloches, tympanon
        | 23 -> "winds"                                   // harmonica
        | p when p <= 24 -> "keyboards"                   // orgues, accordéons
        | p when p <= 38 -> "strings"                     // guitares, basses
        | p when p <= 40 -> "synths"                      // basses synthétiques
        | 48 -> "percussion"                              // timbales
        | p when p <= 50 -> "strings"
        | p when p <= 52 -> "synths"                      // cordes synthétiques
        | p when p <= 54 -> "voices"                      // chœurs
        | 55 -> "synths"
        | 56 -> "effects"                                 // orchestra hit
        | p when p <= 62 -> "winds"                       // cuivres
        | p when p <= 64 -> "synths"
        | p when p <= 80 -> "winds"                       // anches et flûtes
        | p when p <= 96 -> "synths"                      // leads et pads
        | p when p <= 104 -> "effects"
        | 109 | 113 | 115 -> "mallets"                  // kalimba, tinkle bell, steel drums
        | 110 | 112 -> "winds"                           // cornemuse, shanai
        | p when p <= 112 -> "strings"                    // sitar, banjo, shamisen, koto, fiddle
        | p when p <= 119 -> "percussion"
        | _ -> "effects"

/// Famille d'un instrument d'après son nom de fichier (SFZ, plugin) : mots-clés, du plus précis au plus vague.
let familleParMots (nom: string) =
    let n = nom.ToLowerInvariant()
    let a (mots: string list) = mots |> List.exists n.Contains
    // claviers d'abord : un « Perc. Organ » est un orgue
    if a [ "piano"; "upright"; "organ"; "harpsi"; "ravel"; "rhodes"; "clav" ] then Some "keyboards"
    elif a [ "celesta"; "glock"; "marimba"; "xylo"; "vibraphone"; "tubularbell"; "bells"; "chime"; "mallet"; "music box"; "kalimba"; "dulcimer" ] then Some "mallets"
    elif a [ "timpani"; "perc"; "drum"; "kit"; "cymbal"; "tambourine" ] then Some "percussion"
    elif a [ "saw"; "square"; "pad"; "synth"; "lead" ] then Some "synths"   // avant les cordes : « Synth Strings »
    elif a [ "violin"; "viola"; "cello"; "contrabass"; "harp"; "guitar"; "string" ] then Some "strings"
    elif a [ "flute"; "piccolo"; "oboe"; "clarinet"; "bassoon"; "horn"; "trumpet"; "trombone"; "tuba"; "sax"; "woodwind" ] then Some "winds"
    elif a [ "choir"; "voice"; "vox" ] then Some "voices"
    else None

/// Famille d'un instrument d'après son nom de fichier (SFZ, plugin), synths faute de mieux.
let familleParNom (nom: string) = familleParMots nom |> Option.defaultValue "synths"

/// Nom GM d'un rendu (banque 0 seulement ; les autres banques dépendent de la soundfont).
let nomGM (r: RenduSfont) =
    if r.Libelle <> "" then r.Libelle
    elif r.Sfz <> "" then Path.GetFileNameWithoutExtension r.Sfz
    elif r.Vst <> "" then Path.GetFileNameWithoutExtension r.Vst
    elif r.Banque = 0 && r.Programme >= 1 && r.Programme <= 128 then nomsGM[r.Programme - 1] else sprintf "bank %d" r.Banque

/// Voix des passages « Solo » d'un pupitre (`solo = { sound, velocity? }` d'une voix du descriptif) : canal du pupitre d'où
/// viennent les notes, et vélocité ajoutée (l'interprétation met l'orchestre en retrait pendant un solo).
/// velocity peut être une liste, une valeur par passage « Solo » du pupitre dans l'ordre (la dernière vaut pour les suivants).
/// tutti_bar : mesure où le pupitre rejoue ensemble quand l'édition a oublié son « Tutti ».
type Solo = { Pupitre: int; Velocites: int list; Tutti: int option }

/// Voix d'un passage réglé à part (`parts` d'une voix du descriptif, ou de sa ligne `solo`, ou un choix du dock) : canal de la voix
/// d'où viennent ses notes, les mesures de l'un des passages du morceau (« 116-175 »), qui le nomment, et si cette voix est la voix
/// solo du pupitre. Elle joue sur un canal libre, avec son son, son volume et ses intentions ; la place et la salle restent celles de la voix.
type Partie = { Voix: int; Mesures: string; DuSolo: bool }

/// Réglages de son d'un synthé, en écarts autour de son preset (SynthTone.fs les applique). Brightness, Attack, Length : -100 à 100 ; Dynamics :
/// ce que la force des notes change au volume et à la brillance, 0 à 100 ; Glide : 0 le glissé du preset, au-dessous
/// moins (-100 : aucun), au-dessus plus, de -100 à 100. LFO : LfoTarget "pitch", "brightness" ou "volume", sa
/// vitesse, sa force (0 : éteint) et le temps qu'il met à monter après l'attaque, 0 à 100. Movement : combien le filtre s'ouvre pendant une note longue,
/// 0 (rien, comme avant ce réglage) à 100.
/// Ceux du Wurlitzer, les seuls qu'il a : Tremolo 0 à 100 ; Speaker (son direct ou haut-parleur) et Amp (son bouton de volume : propre ou qui sature),
/// de -100 à 100 ; Correction : 0 ou 1.
/// Knobs : ceux des synthés décrits dans bank/synths.toml (SynthKnobs.fs), par clé ; seulement ceux qui ne sont pas à 0.
/// Tous à 0 au neutre : une version enregistrée avant eux n'a pas ces clés.
/// Expert : les réglages du mode expert (Expert.fs), par clé ; seulement ceux qu'on a changés.
type Tone =
    { Brightness: int; Attack: int; Length: int; Dynamics: int; Glide: int
      LfoTarget: string; LfoRate: int; LfoDepth: int; LfoRamp: int; Movement: int
      Tremolo: int; Speaker: int; Amp: int; Correction: int
      Knobs: Map<string, int>; Expert: Map<string, int> }
let toneNeutre = { Brightness = 0; Attack = 0; Length = 0; Dynamics = 50; Glide = 0; LfoTarget = "pitch"; LfoRate = 75; LfoDepth = 0; LfoRamp = 40; Movement = 0
                   Tremolo = 0; Speaker = 0; Amp = 0; Correction = 0; Knobs = Map.empty; Expert = Map.empty }
let toneDansBornes (t: Tone) =
    let entre a b x = max a (min b x)
    { Brightness = entre -100 100 t.Brightness; Attack = entre -100 100 t.Attack; Length = entre -100 100 t.Length
      Dynamics = entre 0 100 t.Dynamics; Glide = entre -100 100 t.Glide
      LfoTarget = (if List.contains t.LfoTarget [ "pitch"; "brightness"; "volume" ] then t.LfoTarget else toneNeutre.LfoTarget)
      LfoRate = entre 0 100 t.LfoRate; LfoDepth = entre 0 100 t.LfoDepth; LfoRamp = entre 0 100 t.LfoRamp; Movement = entre 0 100 t.Movement
      Tremolo = entre -100 100 t.Tremolo; Speaker = entre -100 100 t.Speaker; Amp = entre -100 100 t.Amp; Correction = entre 0 1 t.Correction
      Knobs = SynthKnobs.propres t.Knobs; Expert = Expert.clean t.Expert }
/// Ces réglages par rapport à ceux du morceau (None : ceux du preset) ; None : rien de changé.
let toneContre (duMorceau: Tone option) (t: Tone) =
    let t = toneDansBornes t
    if t = defaultArg duMorceau toneNeutre then None else Some t
/// Les clés de `synth` dans un descriptif.
let private clesTone = [ "brightness"; "attack"; "length"; "dynamics"; "glide"; "lfo_target"; "lfo_rate"; "lfo_depth"; "lfo_ramp"; "movement"
                         "tremolo"; "speaker"; "amp"; "correction" ]
/// `synth` du descriptif : seules les clés qui s'écartent du preset.
let private ecrireTone (t: Tone) =
    let n = toneNeutre
    let nombres = [ "brightness", t.Brightness, n.Brightness; "attack", t.Attack, n.Attack; "length", t.Length, n.Length; "dynamics", t.Dynamics, n.Dynamics
                    "glide", t.Glide, n.Glide; "lfo_rate", t.LfoRate, n.LfoRate; "lfo_depth", t.LfoDepth, n.LfoDepth; "lfo_ramp", t.LfoRamp, n.LfoRamp; "movement", t.Movement, n.Movement
                    "tremolo", t.Tremolo, n.Tremolo; "speaker", t.Speaker, n.Speaker; "amp", t.Amp, n.Amp; "correction", t.Correction, n.Correction ]
    let l = [ if t.LfoTarget <> n.LfoTarget then yield sprintf "lfo_target = \"%s\"" t.LfoTarget
              for cle, x, neutre in nombres do if x <> neutre then yield sprintf "%s = %d" cle x
              for KeyValue(cle, x) in t.Knobs do yield sprintf "%s = %d" cle x
              if not t.Expert.IsEmpty then yield sprintf "expert = { %s }" (t.Expert |> Map.toList |> List.map (fun (cle, x) -> sprintf "%s = %d" cle x) |> String.concat ", ") ]
    if l.IsEmpty then "{}" else "{ " + String.concat ", " l + " }"

/// Une voix prête à jouer : piste MIDI, canal (1 à 16, comme [sfont~]), nom affiché, son, son rendu et
/// volume (contrôleur 7, 0 à 127 ; 100 sans `volume` dans le descriptif, le niveau de la soundfont).
/// Jumeau : canal où phrase.fsx envoie une note répétée sur deux (même son, même volume, même coupure).
/// Place : de -100 (gauche) à 100 (droite), 0 au centre (`place` du descriptif) ; seulement pour les sons SFZ.
/// Gain (`level`, dB) et Tone (`synth`) : le volume et les réglages de son d'un plugin, qui ne suit pas le contrôleur 7.
type Voix = { Piste: string; Canal: int; Jumeau: int option; Nom: string; Son: string; Rendu: RenduSfont; Volume: int; Place: int; Gain: int; Tone: Tone option; Echo: int; EchoType: int; EchoTime: string; EchoFeedback: int; EchoMix: int; Solo: Solo option; Partie: Partie option }

/// Canaux d'une voix : le sien et son jumeau.
let canauxDe (v: Voix) = v.Canal :: Option.toList v.Jumeau

/// Volume d'une voix quand le descriptif n'en donne pas.
let volumeParDefaut = 100   // sans `volume`, ni dans la voix ni dans son son

let private table (t: TomlTable) (cle: string) =
    match t.TryGetValue cle with
    | true, (:? TomlTable as v) -> v
    | _ -> failwithf "table \"%s\" missing" cle

/// Plugins de ce poste, d'après BANK_VST : absent, tous ; "false", aucun ; sinon leurs fichiers, séparés par des virgules (serveur Linux :
/// "CA-72.vst3").
let tousLesPlugins () = System.String.IsNullOrWhiteSpace(System.Environment.GetEnvironmentVariable "BANK_VST")
let pluginPermis (plugin: string) =
    tousLesPlugins () || (System.Environment.GetEnvironmentVariable "BANK_VST").Split(',', System.StringSplitOptions.TrimEntries) |> Array.contains plugin

/// Catalogue instrumentation.toml : nom du son → rendu (soundfont `sfont`, ou instrument SFZ `sfz`).
let lireCatalogue (racineBanque: string) =
    let modele = Toml.ToModel(File.ReadAllText(Path.Combine(racineBanque, "instrumentation.toml")))
    let parDefaut =
        match modele.TryGetValue "soundfont" with
        | true, (:? string as s) -> s
        | _ -> failwith "instrumentation.toml: soundfont missing (the default soundfont file)"
    let sons = table modele "sounds"
    [ for KeyValue(nom, v) in sons do
        let t = v :?> TomlTable
        let estVst = t.ContainsKey "vst"
        // un son VST se traite comme un SFZ : instrument propre à la voix, ni banque ni programme
        let estSfz = t.ContainsKey "sfz" || estVst
        let sfont = table t (if estVst then "vst" elif estSfz then "sfz" else "sfont")
        let vst =
            if not estVst then ""
            else match sfont.TryGetValue "plugin" with | true, (:? string as s) -> s | _ -> failwithf "instrumentation.toml: %s: vst without plugin" nom
        let preset =
            if not estVst then ""
            else match sfont.TryGetValue "preset" with | true, (:? string as s) -> s | _ -> Path.Combine("presets", nom + ".vstpreset")
        let sfz =
            if not estSfz || estVst then ""
            else match sfont.TryGetValue "file" with | true, (:? string as s) -> s | _ -> failwithf "instrumentation.toml: %s: sfz without file" nom
        let programme = if estSfz then 1 else int (sfont["program"] :?> int64)
        if programme < 1 || programme > 128 then failwithf "instrumentation.toml: %s: program %d, expected 1-128 (General MIDI numbering)" nom programme
        let trille =
            match sfont.TryGetValue "trill" with
            | true, (:? string as s) when List.contains s [ "notes"; "bend"; "legato" ] -> s
            | true, x -> failwithf "instrumentation.toml: %s: trill %O, expected notes, bend or legato" nom x
            | _ -> "notes"
        let trilleVel = match sfont.TryGetValue "trill_velocity" with | true, (:? int64 as n) -> int n | _ -> 0
        let fichier = if estSfz then "" else match sfont.TryGetValue "font" with | true, (:? string as s) -> s | _ -> parDefaut
        let resonance = match sfont.TryGetValue "ring" with | true, (:? int64 as n) -> float n | true, (:? float as x) -> x | _ -> 0.0
        let volume = match sfont.TryGetValue "volume" with | true, (:? int64 as n) when n >= 0L && n <= 127L -> int n | true, x -> failwithf "instrumentation.toml: %s: volume %O, expected 0-127" nom x | _ -> 100
        let salle = match sfont.TryGetValue "hall" with | true, (:? int64 as n) when n >= 0L && n <= 127L -> int n | true, x -> failwithf "instrumentation.toml: %s: hall %O, expected 0-127" nom x | _ -> (if estVst then 0 else 64)   // un plugin porte souvent sa propre salle (micros d'ambiance) ; SFZ et soundfont passent par la salle du lecteur
        let banque = if estSfz then 0 else int (sfont["bank"] :?> int64)
        let nombre (x: obj) = match x with :? float as f -> f | :? int64 as n -> float n | _ -> failwithf "instrumentation.toml: %s: compress: number expected, got %O" nom x
        let seuil, ratio, gain =
            match sfont.TryGetValue "compress" with
            | true, (:? TomlTable as c) ->
                nombre c["threshold"], nombre c["ratio"], (match c.TryGetValue "gain" with | true, g -> nombre g | _ -> 0.0)
            | true, x -> failwithf "instrumentation.toml: %s: compress %O, expected { threshold, ratio, gain? }" nom x
            | _ -> 0.0, 1.0, 0.0
        if ratio < 1.0 then failwithf "instrumentation.toml: %s: compress ratio %g, expected >= 1" nom ratio
        // courbe de vélocité : [[écrite, jouée], …], points croissants, interpolée entre eux (bank play) ; les
        // vélocités sont réglées sur FluidR3, un autre son les traduit
        let courbe =
            match sfont.TryGetValue "velocity_curve" with
            | true, (:? TomlArray as a) ->
                let pts =
                    [ for x in a ->
                        match x with
                        | :? TomlArray as p when p.Count = 2 -> nombre p[0], nombre p[1]
                        | _ -> failwithf "instrumentation.toml: %s: velocity_curve point %O, expected [written, played]" nom x ]
                if pts |> List.pairwise |> List.exists (fun ((a, _), (b, _)) -> b <= a) then
                    failwithf "instrumentation.toml: %s: velocity_curve points must have increasing written velocities" nom
                pts
            | true, x -> failwithf "instrumentation.toml: %s: velocity_curve %O, expected [[written, played], …]" nom x
            | _ -> []
        // toucher : la même traduction, note par note, mesurée par bank/synthtouch.fsx ; (hauteur, [écrite, jouée]) croissants
        let toucher =
            match sfont.TryGetValue "touch" with
            | true, (:? string as fichier) when courbe.IsEmpty ->
                File.ReadAllLines(Path.Combine(racineBanque, fichier)) |> List.ofArray |> List.tail
                |> List.map (fun l -> let c = l.Split '\t' in float c[0], (float c[1], float c[2]))
                |> List.groupBy fst |> List.map (fun (hauteur, l) -> hauteur, List.map snd l)
            | true, x -> failwithf "instrumentation.toml: %s: touch %O, expected a file, without velocity_curve" nom x
            | _ -> []
        // touches d'articulation d'un SFZ (notes SFZ : c4 = 60, comme sfizz)
        let touche (x: obj) =
            match x with
            | :? int64 as n when n >= 0L && n <= 127L -> int n
            | :? string as n ->
                let n = n.ToLowerInvariant()
                let degre = match n[0] with 'c' -> 0 | 'd' -> 2 | 'e' -> 4 | 'f' -> 5 | 'g' -> 7 | 'a' -> 9 | 'b' -> 11 | _ -> failwithf "instrumentation.toml: %s: articulation key %s" nom n
                let alt, reste = if n.Length > 2 && n[1] = '#' then 1, n.Substring 2 elif n.Length > 2 && n[1] = 'b' then -1, n.Substring 2 else 0, n.Substring 1
                (int reste + 1) * 12 + degre + alt
            | _ -> failwithf "instrumentation.toml: %s: articulation key %O, expected a note (c2) or 0-127" nom x
        let articulations =
            match sfont.TryGetValue "articulations" with
            | true, (:? TomlTable as a) when estSfz ->
                Some(touche a["long"], (match a.TryGetValue "short" with | true, x -> touche x | _ -> -1), (match a.TryGetValue "short_below" with | true, x -> nombre x | _ -> 0.25), (match a.TryGetValue "skip_attack_below" with | true, x -> nombre x | _ -> 0.0))
            | true, x -> failwithf "instrumentation.toml: %s: articulations %O, expected { long, short?, short_below?, skip_attack_below? } in an sfz" nom x
            | _ -> None
        let liaisons =
            match sfont.TryGetValue "slurs" with
            | true, (:? bool as b) when estSfz -> b
            | true, x -> failwithf "instrumentation.toml: %s: slurs %O, expected true or false in an sfz" nom x
            | _ -> false
        let ensemble =
            match sfont.TryGetValue "ensemble" with
            | true, (:? TomlTable as e) when estSfz ->
                let ms (cle: string) = match e.TryGetValue cle with | true, (:? int64 as n) when n >= 0L -> float n | true, (:? float as x) when x >= 0.0 -> x | true, x -> failwithf "instrumentation.toml: %s: ensemble %s %O, expected a positive number" nom cle x | _ -> 0.0
                Some(ms "repeat_gap_ms", ms "drift_ms", ms "note_ms", ms "trill_start_drop", ms "rebow_s")
            | true, x -> failwithf "instrumentation.toml: %s: ensemble %O, expected { repeat_gap_ms?, drift_ms?, note_ms?, trill_start_drop?, rebow_s? } in an sfz" nom x
            | _ -> None
        let archet =
            match sfont.TryGetValue "bow" with
            | true, x when liaisons -> lireArchet (sprintf "instrumentation.toml: %s" nom) x
            | true, _ -> failwithf "instrumentation.toml: %s: bow needs slurs = true" nom
            | _ -> None
        let rapide =
            match sfont.TryGetValue "fast_below_ms" with
            | true, (:? int64 as n) when n > 0L && n <= 300L && estSfz -> float n
            | true, x -> failwithf "instrumentation.toml: %s: fast_below_ms %O, expected 1-300 in an sfz" nom x
            | _ -> 0.0
        let tremolo =
            match sfont.TryGetValue "tremolo_below_ms" with
            | true, (:? int64 as n) when estSfz && n >= 0L -> float n
            | true, x -> failwithf "instrumentation.toml: %s: tremolo_below_ms %O, expected milliseconds in an sfz" nom x
            | _ -> 0.0
        let battement =
            match sfont.TryGetValue "written_trill" with
            | true, (:? TomlTable as e) when estSfz ->
                let lire (cle: string) maxi = match e.TryGetValue cle with | true, x when nombre x >= 0.0 && nombre x <= maxi -> nombre x | true, x -> failwithf "instrumentation.toml: %s: written_trill %s %O, expected 0 to %g" nom cle x maxi | _ -> 0.0
                Some(lire "rubato" 0.5, lire "swell" 40.0)
            | true, x -> failwithf "instrumentation.toml: %s: written_trill %O, expected { rubato?, swell? } in an sfz" nom x
            | _ -> None
        // famille : `family` du son, sinon déduite (programme GM, nom du fichier SFZ ou du plugin)
        let famille =
            match t.TryGetValue "family" with
            | true, (:? string as f) when List.contains f familles -> f
            | true, x -> failwithf "instrumentation.toml: %s: family %O, expected one of %s" nom x (String.concat ", " familles)
            | _ -> if estVst then familleParNom (vst + " " + nom) elif estSfz then familleParNom sfz else familleGM banque programme
        // son libre qui remplace un VST là où les plugins manquent (serveur Linux) : `fallback = "grand-piano"`
        let repli = if not estVst then "" else match sfont.TryGetValue "fallback" with | true, (:? string as s) -> s | _ -> ""
        let jeu =
            match sfont.TryGetValue "play" with
            | true, (:? TomlTable as p) when estSfz && p.Keys |> Seq.forall (fun k -> List.contains k [ "slur_onset"; "slur_gap"; "repeat_gap"; "rise_ms"; "fall_ms"; "file" ]) ->
                let lire (cle: string) maxi = match p.TryGetValue cle with | true, x when nombre x >= 0.0 && nombre x <= maxi -> nombre x | true, x -> failwithf "instrumentation.toml: %s: play %s %O, expected 0 to %g" nom cle x maxi | _ -> 0.0
                Some { Entree = lire "slur_onset" partMax; FinLiaison = lire "slur_gap" partMax; Repetition = lire "repeat_gap" partMax
                       Montee = lire "rise_ms" 2000.0; Extinction = lire "fall_ms" 5000.0
                       Fichier = (match p.TryGetValue "file" with | true, (:? string as s) -> s | _ -> "") }
            | true, x -> failwithf "instrumentation.toml: %s: play %O, expected { slur_onset, slur_gap, repeat_gap, rise_ms, fall_ms, file? } in an sfz" nom x
            | _ -> None
        nom, { Jeu = jeu; Intentions = None; CoupsSepares = []; MesuresLiees = []; TremoloEcrit = []; Rebonds = []; PriseFixe = 0.0; Rapide = rapide; Cordes = 0.0; Reprise = 0.0; RepriseVive = 0.0; Recouvrement = 0.0; RetraitTremolo = 0; RetraitArrivee = 0; SautTremolo = 0.0; Soundfont = fichier; Banque = banque; Programme = programme; Trille = trille; TrilleVelocite = trilleVel; Resonance = resonance; Volume = volume; Sfz = sfz; Vst = vst; Preset = preset; Salle = salle; Seuil = seuil; Ratio = ratio; Gain = gain; Courbe = courbe; Toucher = toucher; Articulations = articulations; Liaisons = liaisons; Ensemble = ensemble; Tremolo = tremolo; Battement = battement; Archet = archet; Prises = None; Famille = famille; Libelle = "" }, repli ]
    |> fun liste ->
        let catalogue = liste |> List.map (fun (nom, r, _) -> nom, r) |> Map.ofList
        // un plugin que ce poste n'a pas (BANK_VST) : le son joue son repli libre
        if tousLesPlugins () then catalogue
        else
            liste
            |> List.map (fun (nom, r, repli) ->
                if r.Vst = "" || pluginPermis r.Vst then nom, r
                else
                    match catalogue.TryFind repli with
                    | Some libre when libre.Vst = "" -> nom, libre
                    | _ -> failwithf "instrumentation.toml: %s: VST sound without a free fallback (fallback = \"<sound>\"), needed when BANK_VST leaves its plugin out" nom)
            |> Map.ofList

/// Nombre de boîtes à ouvrir au lancement du serveur, sur chaque platine, pour un plugin long à préparer (`preload = 2` dans un `vst`).
let lirePrecharges (racineBanque: string) : Map<string, int> =
    let t = Toml.ToModel(File.ReadAllText(Path.Combine(racineBanque, "instrumentation.toml")))
    [ for KeyValue(_, son) in (t["sounds"] :?> TomlTable) do
        match (son :?> TomlTable).TryGetValue "vst" with
        | true, (:? TomlTable as v) when v.ContainsKey "preload" -> yield string v["plugin"], int (string v["preload"])
        | _ -> () ]
    |> Map.ofList

/// Son libre qui remplace chaque son VST (`fallback`), quand son plugin n'est pas prêt au départ d'un morceau.
let lireReplis (racineBanque: string) : Map<string, string> =
    match Toml.ToModel(File.ReadAllText(Path.Combine(racineBanque, "instrumentation.toml"))).TryGetValue "sounds" with
    | true, (:? TomlTable as sons) ->
        [ for KeyValue(nom, s) in sons do
            match s with
            | :? TomlTable as s ->
                match s.TryGetValue "vst" with
                | true, (:? TomlTable as v) when v.ContainsKey "fallback" -> yield nom, string v["fallback"]
                | _ -> ()
            | _ -> () ]
        |> Map.ofList
    | _ -> Map.empty

/// Nom affiché d'un plugin (table `[plugins]`, fichier = "nom") ; sans elle, celui de son fichier.
let lireNomsPlugins (racineBanque: string) : Map<string, string> =
    match Toml.ToModel(File.ReadAllText(Path.Combine(racineBanque, "instrumentation.toml"))).TryGetValue "plugins" with
    | true, (:? TomlTable as t) -> Map.ofList [ for KeyValue(fichier, nom) in t -> fichier, string nom ]
    | _ -> Map.empty

/// Sons gardés pour un autre usage que les partitions (`context`, par exemple "effects") : pas proposés pour une voix.
let lireHorsPartitions (racineBanque: string) : Map<string, string> =
    match Toml.ToModel(File.ReadAllText(Path.Combine(racineBanque, "instrumentation.toml"))).TryGetValue "sounds" with
    | true, (:? TomlTable as sons) ->
        [ for KeyValue(nom, s) in sons do
            match s with
            | :? TomlTable as s ->
                match s.TryGetValue "context" with
                | true, (:? string as contexte) -> yield nom, contexte
                | _ -> ()
            | _ -> () ]
        |> Map.ofList
    | _ -> Map.empty

/// Catégorie et étiquettes d'un son (`category`, `tags`), pour le ranger et le chercher dans le dock ; "" et [] sans elles.
let lireEtiquettes (racineBanque: string) : Map<string, string * string list> =
    match Toml.ToModel(File.ReadAllText(Path.Combine(racineBanque, "instrumentation.toml"))).TryGetValue "sounds" with
    | true, (:? TomlTable as sons) ->
        [ for KeyValue(nom, s) in sons do
            match s with
            | :? TomlTable as s ->
                let categorie = match s.TryGetValue "category" with | true, (:? string as c) -> c | _ -> ""
                let etiquettes = match s.TryGetValue "tags" with | true, (:? TomlArray as t) -> [ for x in t -> string x ] | _ -> []
                if categorie <> "" || not etiquettes.IsEmpty then yield nom, (categorie, etiquettes)
            | _ -> () ]
        |> Map.ofList
    | _ -> Map.empty

let estKit (r: RenduSfont) = r.Famille = "drums"
/// Dans un morceau avec batterie, les autres voix jouent un peu plus bas, toutes autant : elles couvraient ses frappes. En dB ; mesuré sur un
/// morceau de huit voix de synthé, qui jouaient 9 dB au-dessus de la 808. Player.fs l'applique en jouant ; les curseurs n'en savent rien.
let retraitSousBatterie (autres: seq<RenduSfont>) (r: RenduSfont) = if not (estKit r) && autres |> Seq.exists estKit then -4 else 0
/// Un plugin de ces familles calcule ses sons : vite prêt, et une boîte par voix.
let estSynthe (r: RenduSfont) = r.Famille = "synths" || estKit r

/// Instrument propre à la voix (SFZ ou VST), joué hors des soundfonts du lecteur.
let instrumentPropre (r: RenduSfont) = r.Sfz <> "" || r.Vst <> ""

// ── Sons bruts : ce qu'il y a sur le disque, essayable sans être déclaré ──────────────────────────────────

let private slug (s: string) =
    let b = System.Text.StringBuilder()
    for c in s.ToLowerInvariant() do b.Append(if System.Char.IsLetterOrDigit c && c < '\u0080' then c else '-') |> ignore
    System.Text.RegularExpressions.Regex.Replace(b.ToString(), "-+", "-").Trim('-')

/// Presets d'une soundfont (.sf2) : banque, programme numéroté de 1 à 128, nom ; lus dans son bloc phdr.
let presetsSf2 (chemin: string) =
    let b = File.ReadAllBytes chemin
    let u16 i = int b[i] ||| (int b[i + 1] <<< 8)
    let u32 i = int b[i] ||| (int b[i + 1] <<< 8) ||| (int b[i + 2] <<< 16) ||| (int b[i + 3] <<< 24)
    let id i = System.Text.Encoding.ASCII.GetString(b, i, 4)
    // parcours des blocs RIFF jusqu'à phdr (dans LIST pdta)
    let rec chercher i fin =
        if i + 8 > fin then None
        else
            let taille = u32 (i + 4)
            match id i with
            | "phdr" -> Some(i + 8, taille)
            | "RIFF" | "LIST" -> match chercher (i + 12) (i + 8 + taille) with Some r -> Some r | None -> chercher (i + 8 + taille + taille % 2) fin
            | _ -> chercher (i + 8 + taille + taille % 2) fin
    match chercher 0 b.Length with
    | None -> []
    | Some(debut, taille) ->
        [ for k in 0 .. taille / 38 - 2 do   // le dernier enregistrement (EOP) ferme la liste
            let i = debut + k * 38
            let nom = System.Text.Encoding.ASCII.GetString(b, i, 20).TrimEnd('\000', ' ')
            yield u16 (i + 22), u16 (i + 20) + 1, nom ]
        |> List.distinctBy (fun (banque, programme, _) -> banque, programme)
        |> List.sortBy (fun (banque, programme, _) -> banque, programme)

/// Rendu d'un son brut : réglages neutres (trilles telles quelles, volume 100, salle de son moteur).
let private brut soundfont banque programme sfz famille libelle =
    { Soundfont = soundfont; Banque = banque; Programme = programme; Trille = "notes"; TrilleVelocite = 0; Resonance = 0.0
      Volume = 100; Sfz = sfz; Vst = ""; Preset = ""; Salle = (if sfz <> "" then 64 else 0); Seuil = 0.0; Ratio = 1.0
      Gain = 0.0; Courbe = []; Toucher = []; Articulations = None; Liaisons = false; Ensemble = None; Tremolo = 0.0; Battement = None; Archet = None; Prises = None; Jeu = None; Intentions = None; CoupsSepares = []; MesuresLiees = []; TremoloEcrit = []; Rebonds = []; PriseFixe = 0.0; Rapide = 0.0; Cordes = 0.0; Reprise = 0.0; RepriseVive = 0.0; Recouvrement = 0.0; RetraitTremolo = 0; RetraitArrivee = 0; SautTremolo = 0.0; Famille = famille; Libelle = libelle }

/// Sons bruts du dossier soundfonts de la banque, hors ceux que le catalogue rend déjà : les presets des
/// soundfonts chargées par le lecteur (deux au plus) et tous les instruments SFZ (un nom de fichier avec une
/// espace est écarté : Pd ne le reçoit pas). Clé : <soundfont>-<programme>-<nom> (banque glissée devant le
/// programme si elle n'est pas 0), ou <dossier>-<fichier> pour un SFZ.
let sonsBruts (racineBanque: string) (catalogue: Map<string, RenduSfont>) (soundfontsChargees: string list) =
    let dossier = Path.Combine(racineBanque, "soundfonts")
    let dejaRendus = catalogue |> Map.toList |> List.map snd
    let sf2 =
        [ for f in soundfontsChargees do
            let chemin = Path.Combine(dossier, f)
            if File.Exists chemin then
                let court = slug (Path.GetFileNameWithoutExtension f)
                for (banque, programme, nom) in presetsSf2 chemin do
                    if not (dejaRendus |> List.exists (fun r -> not (instrumentPropre r) && r.Soundfont = f && r.Banque = banque && r.Programme = programme)) then
                        let cle = if banque = 0 then sprintf "%s-%03d-%s" court programme (slug nom) else sprintf "%s-%d-%03d-%s" court banque programme (slug nom)
                        let source = Path.GetFileNameWithoutExtension f
                        // une variante (banque ≠ 0) se range d'après son nom quand il le dit (Tambourine en banque 12 du programme 120)
                        let famille =
                            if banque = 0 || banque = 120 || banque = 128 then familleGM banque programme
                            else familleParMots nom |> Option.defaultWith (fun () -> familleGM banque programme)
                        yield cle, brut f banque programme "" famille (sprintf "%s (%s)" nom source) ]
    let sfz =
        if not (Directory.Exists dossier) then []
        else
            [ for chemin in Directory.GetFiles(dossier, "*.sfz", SearchOption.AllDirectories) |> Array.sort do
                let relatif = Path.GetRelativePath(dossier, chemin).Replace('\\', '/')
                if not (relatif.Contains " ") && not (dejaRendus |> List.exists (fun r -> r.Sfz = relatif)) then
                    let haut = relatif.Split('/')[0]
                    let stem = Path.GetFileNameWithoutExtension chemin
                    yield sprintf "%s-%s" (slug haut) (slug stem), brut "" 0 1 relatif (familleParNom relatif) (sprintf "%s (%s)" stem haut) ]
    sf2 @ sfz |> List.distinctBy fst |> List.filter (fun (cle, _) -> not (catalogue.ContainsKey cle))

/// Déclare un son brut dans instrumentation.toml (ajouté à la fin, réglages neutres à affiner ensuite).
let declarerSon (racineBanque: string) (cle: string) (r: RenduSfont) =
    let chemin = Path.Combine(racineBanque, "instrumentation.toml")
    let rendu =
        if r.Sfz <> "" then sprintf "sfz = { file = \"%s\" }" r.Sfz
        else sprintf "sfont = { font = \"%s\", bank = %d, program = %d }" r.Soundfont r.Banque r.Programme
    let texte = sprintf "\n[sounds.%s]   # %s, ajouté par bank play : réglages à affiner\nfamily = \"%s\"\n%s\n" cle r.Libelle r.Famille rendu
    File.AppendAllText(chemin, texte)

/// Chemin d'un plugin : un chemin donné tel quel, sinon son nom cherché dans les dossiers de plugins de macOS
/// (système puis utilisateur ; VST3 puis VST) ou de Linux, jusqu'à deux niveaux de sous-dossiers.
let cheminPlugin (plugin: string) =
    if Path.IsPathRooted plugin then plugin
    else
        let maison = System.Environment.GetFolderPath System.Environment.SpecialFolder.UserProfile
        let dossiers =
            [ for racine in [ "/Library/Audio/Plug-Ins"; Path.Combine(maison, "Library", "Audio", "Plug-Ins") ] do
                for format in [ "VST3"; "VST" ] -> Path.Combine(racine, format)
              if System.OperatingSystem.IsLinux() then yield! [ "/usr/lib/vst3"; "/usr/local/lib/vst3"; Path.Combine(maison, ".vst3") ] ]
        // un dossier interdit (installeurs) se saute : il ne doit pas cacher les plugins des dossiers suivants
        let permis = EnumerationOptions(IgnoreInaccessible = true, AttributesToSkip = enum<FileAttributes> 0)
        let rec chercher profondeur (d: string) =
            if not (Directory.Exists d) then None
            else
                let ici = Path.Combine(d, plugin)
                if Directory.Exists ici || File.Exists ici then Some ici
                elif profondeur = 0 then None
                else Directory.GetDirectories(d, "*", permis) |> Array.filter (fun s -> not (s.EndsWith ".vst3" || s.EndsWith ".vst"))
                     |> Array.tryPick (chercher (profondeur - 1))
        match dossiers |> List.tryPick (chercher 2) with
        | Some c -> c
        | None -> failwithf "plugin not found in the plugin folders: %s" plugin

let private be32 (b: byte[]) i = (int b[i] <<< 24) ||| (int b[i + 1] <<< 16) ||| (int b[i + 2] <<< 8) ||| int b[i + 3]
let rec private vlq (b: byte[]) i acc =
    let v = (acc <<< 7) ||| (int b[i] &&& 0x7F)
    if b[i] &&& 0x80uy <> 0uy then vlq b (i + 1) v else v, i + 1

/// Pour chaque piste d'un MIDI : son nom (méta FF 03), le canal de son premier événement canal (0 à 15) et
/// le deuxième canal qu'elle utilise, s'il y en a un (jumeau des notes répétées, posé par phrase.fsx).
let canauxParPiste (midi: string) =
    let b = File.ReadAllBytes midi
    let pistes = ResizeArray()
    let mutable i = 8 + be32 b 4
    while i + 8 <= b.Length do
        let fin = i + 8 + be32 b (i + 4)
        if System.Text.Encoding.ASCII.GetString(b, i, 4) = "MTrk" then
            let mutable j = i + 8
            let mutable courant = 0uy
            let mutable nom = ""
            let canaux = ResizeArray<int>()
            while j < fin do
                let _, k = vlq b j 0
                j <- k
                match b[j] with
                | 0xFFuy ->
                    let len, k = vlq b (j + 2) 0
                    if b[j + 1] = 0x03uy && nom = "" then nom <- System.Text.Encoding.Latin1.GetString(b, k, len)
                    j <- k + len
                | 0xF0uy | 0xF7uy ->
                    let len, k = vlq b (j + 1) 0
                    j <- k + len
                | octet ->
                    let statut, donnees = if octet &&& 0x80uy <> 0uy then octet, j + 1 else courant, j
                    courant <- statut
                    let c = int (statut &&& 0x0Fuy)
                    if not (canaux.Contains c) then canaux.Add c
                    j <- donnees + (match statut &&& 0xF0uy with 0xC0uy | 0xD0uy -> 1 | _ -> 2)
            if canaux.Count > 0 then pistes.Add((nom, (canaux[0], (if canaux.Count > 1 then Some canaux[1] else None))))
        i <- fin
    List.ofSeq pistes

/// Les types d'écho, dans l'ordre des numéros que reçoit Pd (echo.pd). Le lecteur n'a qu'un écho : toutes les voix d'un morceau ont le même.
let typesEcho = [ "digital"; "analog"; "tape" ]
/// Durées d'écho calées sur la musique, en noires : d pour pointée, t pour triolet.
let divisionsEcho =
    [ "1/32", 0.125; "1/16t", 1.0 / 6.0; "1/16", 0.25; "1/16d", 0.375; "1/8t", 1.0 / 3.0; "1/8", 0.5; "1/8d", 0.75
      "1/4t", 2.0 / 3.0; "1/4", 1.0; "1/4d", 1.5; "1/2", 2.0 ]
let dureeEchoDefaut = "1/8d"
/// Bornes en ms : ce que garde la ligne à retard d'echo.pd.
let echoMin, echoMax = 30, 3000
/// Part de chaque retour qui repart dans l'écho (0 : une seule répétition ; plus de 90 ne s'éteindrait presque plus), et niveau de l'écho face au son direct, en %.
let echoFeedbackDefaut, echoFeedbackMax, echoMixDefaut = 50, 90, 70
[<RequireQualifiedAccess>]
type DureeEcho = Noires of float | Ms of int
/// « 1/8d » (une division) ou « 350 » (des millisecondes) ; None : ni l'un ni l'autre.
let lireDureeEcho (t: string) =
    match divisionsEcho |> List.tryFind (fun (nom, _) -> nom = t), System.Int32.TryParse t with
    | Some(_, noires), _ -> Some(DureeEcho.Noires noires)
    | None, (true, ms) when ms >= echoMin && ms <= echoMax && string ms = t -> Some(DureeEcho.Ms ms)
    | _ -> None
/// Clés d'une ligne `solo` : le son, les écarts de vélocité, la mesure du « Tutti » oublié, puis ce qu'une voix sait régler.
let private clesSolo = [ "sound"; "velocity"; "tutti_bar"; "volume"; "level"; "synth"; "place"; "hall"; "echo"; "echo_type"; "echo_time"; "echo_feedback"; "echo_mix"; "play"; "parts" ]

/// Nom d'une voix dans un choix de son (voixAvec) : sa piste ; « <piste>/solo » pour la voix des passages « Solo » d'un pupitre.
let nomSolo (piste: string) = piste + "/solo"
/// Nom d'un passage réglé à part : la piste et les mesures (« solo:@116-175 »).
let nomPartie (piste: string) (mesures: string) = piste + "@" + mesures
let estPartie (nom: string) = nom.Contains "@"
let pisteDePartie (nom: string) = nom.Substring(0, nom.IndexOf '@')
let mesuresDePartie (nom: string) = nom.Substring(nom.IndexOf '@' + 1)
let nomVoix (v: Voix) =
    match v.Partie, v.Solo with
    | Some p, _ -> nomPartie (if p.DuSolo then nomSolo v.Piste else v.Piste) p.Mesures
    | None, Some _ -> nomSolo v.Piste
    | None, None -> v.Piste

/// Remplace le son d'une voix du descriptif (lu en mémoire, le fichier ne change pas). Les réglages de la voix ont été
/// choisis pour l'ancien son : son volume garde l'écart qu'il avait avec celui du son, et une technique que le nouveau
/// ne sait pas jouer (coups d'archet, trémolo enregistré) est oubliée au lieu d'être une erreur. La place, la salle et
/// l'humeur (`bounce`) appartiennent au morceau : elles restent.
let private changerSon (catalogue: Map<string, RenduSfont>) (v: TomlTable) (son: string) =
    let r = match catalogue.TryFind son with Some r -> r | None -> failwithf "sound \"%s\" missing from instrumentation.toml" son
    let ancien = match v.TryGetValue "sound" with | true, (:? string as s) -> catalogue.TryFind s | _ -> None
    match v.TryGetValue "volume", ancien with
    | (true, (:? int64 as n)), Some a when a.Volume > 0 ->
        v["volume"] <- box (int64 (max 0.0 (min 127.0 (round (float n * float r.Volume / float a.Volume)))))
    | _ -> v.Remove "volume" |> ignore
    let oublier cles = for (c: string) in cles do v.Remove c |> ignore
    if not r.Liaisons then oublier [ "bow"; "slur_bars" ]
    if r.Tremolo <= 0.0 then oublier [ "stroke_bars"; "written_tremolo"; "tremolo_below_ms"; "tremolo_skip_ms"; "tremolo_lead_drop"; "tremolo_end_drop" ]
    if r.Sfz = "" || r.Famille <> "strings" then oublier [ "even"; "steady_below_ms"; "string_ring"; "repeat_ring"; "fast_slur_overlap"; "fast_repeat_gap" ]
    if r.Sfz = "" then oublier [ "bounce" ]
    // le volume gardé pour un plugin passe au contrôleur 7 d'un autre son, dont celui qui le remplace tant qu'il s'ouvre
    match v.TryGetValue "level" with
    | true, (:? int64 as n) when r.Vst = "" ->
        let depart = match v.TryGetValue "volume" with | true, (:? int64 as x) -> float x | _ -> float r.Volume
        v["volume"] <- box (int64 (max 0.0 (min 127.0 (round (depart * 10.0 ** (float n / 40.0))))))
        oublier [ "level" ]
    | _ -> ()
    match v.TryGetValue "sound" with | true, (:? string as s) when s = son -> () | _ -> oublier [ "synth" ]   // réglés pour l'autre preset
    v["sound"] <- box son

/// Notes que joue un son, de la plus grave à la plus aiguë, d'après son fichier SFZ : une note hors de là est muette.
/// None : pas un SFZ, ou fichier absent de ce poste.
let etendue (racineBanque: string) (r: RenduSfont) =
    let chemin = Path.Combine(racineBanque, "soundfonts", r.Sfz)
    if r.Sfz = "" || not (File.Exists chemin) then None
    else
        let note (s: string) =
            match System.Int32.TryParse s with
            | true, n -> n
            | _ ->
                let m = System.Text.RegularExpressions.Regex.Match(s.ToLowerInvariant(), "^([a-g])([#b]?)(-?[0-9]+)$")
                if not m.Success then -1
                else
                    let degre = match m.Groups[1].Value with "c" -> 0 | "d" -> 2 | "e" -> 4 | "f" -> 5 | "g" -> 7 | "a" -> 9 | _ -> 11
                    (int m.Groups[3].Value + 1) * 12 + degre + (match m.Groups[2].Value with "#" -> 1 | "b" -> -1 | _ -> 0)
        let valeurs cle =
            [ for m in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText chemin, @"(?m)(?<![\w])(?:" + cle + @"|key)=([\w#-]+)") -> note m.Groups[1].Value ]
            |> List.filter (fun n -> n >= 0 && n <= 127)
        match valeurs "lokey", valeurs "hikey" with
        | [], _ | _, [] -> None
        | bas, hauts -> Some(List.min bas, List.max hauts)

/// Passages d'un descriptif lu ([[passages]]), dans l'ordre : leurs mesures (« 31-43 », « 59- » sans fin), qui nomment un passage réglé
/// à part, et leur repère ("" s'il n'en a pas).
let private passagesDuModele (modele: TomlTable) =
    match modele.TryGetValue "passages" with
    | true, (:? TomlTableArray as a) ->
        [ for p in a do
            let repere = match p.TryGetValue "mark" with | true, (:? string as m) -> m | _ -> ""
            match p.TryGetValue "start", p.TryGetValue "end" with
            | (true, (:? int64 as d)), (true, (:? int64 as f)) -> yield sprintf "%d-%d" d f, repere
            | (true, (:? int64 as d)), _ -> yield sprintf "%d-" d, repere
            | _ -> () ]
    | _ -> []
/// Passages du descriptif d'un MIDI : mesures et repère.
let passagesDe (midi: string) =
    let descriptif = Path.ChangeExtension(midi.Replace(".played.mid", ".mid"), ".toml")
    if File.Exists descriptif then passagesDuModele (Toml.ToModel(File.ReadAllText descriptif)) else []

/// Voix d'un MIDI de la banque, d'après le descriptif <même nom>.toml et le catalogue. Une voix sans
/// `sound`, ou dont la piste n'existe pas dans le MIDI, est une erreur : mieux vaut le savoir avant de jouer.
/// `sons` : sons choisis à la place de ceux du descriptif (nomVoix → son), pour cette lecture. `reglees` : passages réglés à part
/// par un mixage (nomPartie), qui ont leur voix même sans son choisi.
let voixAvecParties (sons: Map<string, string>) (reglees: string list) (racineBanque: string) (midi: string) =
    let descriptif = Path.ChangeExtension(midi.Replace(".played.mid", ".mid"), ".toml")
    if not (File.Exists descriptif) then failwithf "description missing: %s" descriptif
    let catalogue = lireCatalogue racineBanque
    let canaux = canauxParPiste midi |> Map.ofList
    let modele = Toml.ToModel(File.ReadAllText descriptif)
    match modele.TryGetValue "voices" with
    | true, (:? TomlTableArray as voix) ->
        let connues =
            [ for v in voix do
                let piste = string v["track"]
                yield piste
                sons.TryFind piste |> Option.iter (changerSon catalogue v)
                match v.TryGetValue "solo" with
                | true, (:? TomlTable as s) ->
                    yield nomSolo piste
                    sons.TryFind(nomSolo piste) |> Option.iter (changerSon catalogue s)
                | _ -> () ]
        for KeyValue(nom, _) in sons do
            if not (List.contains nom connues || (estPartie nom && List.contains (pisteDePartie nom) connues)) then failwithf "%s: no voice \"%s\" (%s)" (Path.GetFileName descriptif) nom (String.concat ", " connues)
        /// La voix solo d'un pupitre comme une voix du descriptif : la piste et l'instrument du pupitre, et les clés de sa ligne `solo`.
        let tableSolo (v: TomlTable) (s: TomlTable) =
            let t = TomlTable()
            t["track"] <- v["track"]
            match v.TryGetValue "instrument" with | true, x -> t["instrument"] <- x | _ -> ()
            for k in [ "sound"; "volume"; "level"; "synth"; "place"; "hall"; "echo"; "echo_type"; "echo_time"; "echo_feedback"; "echo_mix"; "play" ] do match s.TryGetValue k with | true, x -> t[k] <- x | _ -> ()
            t
        let lireVoix (v: TomlTable) =
            let piste = string v["track"]
            let son =
                match v.TryGetValue "sound" with
                | true, (:? string as s) -> s
                | _ -> failwithf "%s: voice %s has no sound" (Path.GetFileName descriptif) piste
            let rendu =
                match catalogue.TryFind son with
                | Some r -> r
                | None -> failwithf "%s: sound \"%s\" missing from instrumentation.toml" (Path.GetFileName descriptif) son
            let canal =
                match canaux.TryFind piste with
                | Some (c, _) -> c + 1
                | None -> failwithf "%s: track \"%s\" missing from the MIDI" (Path.GetFileName midi) piste
            let volume =
                match v.TryGetValue "volume" with
                | true, (:? int64 as n) when n >= 0L && n <= 127L -> int n
                | true, x -> failwithf "%s: voice %s: volume %O, expected 0-127" (Path.GetFileName descriptif) piste x
                | _ -> rendu.Volume
            // `hall` de la voix (0-127) : son envoi vers la salle, à la place de celui du son
            let rendu = match v.TryGetValue "hall" with | true, (:? int64 as n) when n >= 0L && n <= 127L -> { rendu with Salle = int n } | _ -> rendu
            let rendu =
                match v.TryGetValue "bow" with
                | true, x when rendu.Liaisons -> { rendu with Archet = lireArchet (sprintf "%s: voice %s" (Path.GetFileName descriptif) piste) x }
                | true, _ -> failwithf "%s: voice %s: bow needs a sound with slurs" (Path.GetFileName descriptif) piste
                | _ -> rendu
            let rendu =
                match v.TryGetValue "even" with
                | true, (:? TomlTable as e) when rendu.Sfz <> "" && e.Keys |> Seq.forall (fun k -> k = "from_bar" || k = "amount") ->
                    let mesure = match e.TryGetValue "from_bar" with | true, (:? int64 as n) when n >= 0L -> int n | true, x -> failwithf "%s: voice %s: even from_bar %O, expected a bar number" (Path.GetFileName descriptif) piste x | _ -> 0
                    let part =
                        match e.TryGetValue "amount" with
                        | true, (:? float as x) when x >= 0.0 && x <= 1.0 -> x
                        | true, (:? int64 as n) when n = 0L || n = 1L -> float n
                        | true, x -> failwithf "%s: voice %s: even amount %O, expected 0 to 1" (Path.GetFileName descriptif) piste x
                        | _ -> 1.0
                    { rendu with Prises = Some(mesure, part) }
                | true, x -> failwithf "%s: voice %s: even %O, expected { from_bar?, amount? } on an sfz sound" (Path.GetFileName descriptif) piste x
                | _ -> rendu
            let rendu =
                match v.TryGetValue "slur_bars" with
                | true, (:? TomlArray as a) when rendu.Liaisons && a.Count > 0 && a.Count % 2 = 0 ->
                    { rendu with MesuresLiees = [ for x in a -> System.Convert.ToInt32 x ] |> List.chunkBySize 2 |> List.map (fun p -> p[0], p[1]) }
                | true, _ -> failwithf "%s: voice %s: slur_bars: expected [first, last, ...] on a sound with slurs" (Path.GetFileName descriptif) piste
                | _ -> rendu
            let rendu =
                match v.TryGetValue "stroke_bars" with
                | true, (:? TomlArray as a) when rendu.Tremolo > 0.0 && a.Count > 0 && a.Count % 2 = 0 ->
                    { rendu with CoupsSepares = [ for x in a -> System.Convert.ToInt32 x ] |> List.chunkBySize 2 |> List.map (fun p -> p[0], p[1]) }
                | true, _ -> failwithf "%s: voice %s: stroke_bars: expected [first, last, ...] on a sound with a recorded tremolo" (Path.GetFileName descriptif) piste
                | _ -> rendu
            let rendu =
                match v.TryGetValue "written_tremolo" with
                | true, (:? TomlTable as t) when rendu.Tremolo > 0.0 ->
                    let entiers (nom: string) = match t.TryGetValue nom with | true, (:? TomlArray as a) -> [ for x in a -> System.Convert.ToInt32 x ] | _ -> []
                    match entiers "bars" with
                    | l when not l.IsEmpty && l.Length % 2 = 0 && l |> List.chunkBySize 2 |> List.forall (fun p -> p[1] >= p[0]) && t.Keys |> Seq.forall (fun k -> k = "bars" || k = "hold") ->
                        { rendu with TremoloEcrit = l |> List.chunkBySize 2 |> List.map (fun p -> p[0], p[1], entiers "hold") }
                    | _ -> failwithf "%s: voice %s: written_tremolo: expected { bars = [first, last, ...], hold? = [pitches] }" (Path.GetFileName descriptif) piste
                | true, _ -> failwithf "%s: voice %s: written_tremolo needs a sound with a recorded tremolo" (Path.GetFileName descriptif) piste
                | _ -> rendu
            let rendu =
                match v.TryGetValue "bounce" with
                | true, ((:? TomlTable | :? TomlArray) as x) when rendu.Sfz <> "" ->
                  let tables = match x with :? TomlArray as a -> List.ofSeq a | x -> [ x ]
                  let lireRebond (x: obj) =
                    let b = match x with :? TomlTable as b -> b | x -> failwithf "%s: voice %s: bounce %O, expected tables" (Path.GetFileName descriptif) piste x
                    let refuser quoi = failwithf "%s: voice %s: bounce: %s" (Path.GetFileName descriptif) piste quoi
                    let connues = [ "bars"; "weak_drop"; "weak_length"; "offbeat_drop"; "rise"; "level"; "hall"; "compress"; "fast_repeat_gap"; "tremolo_drop"; "melodic_bow"; "pedal_strokes"; "detach" ]
                    for k in b.Keys do if not (List.contains k connues) then refuser (sprintf "unknown key %s" k)
                    let lire (nom: string) defaut = match b.TryGetValue nom with | true, x -> System.Convert.ToDouble x | _ -> defaut
                    let bornes = match b.TryGetValue "bars" with | true, (:? TomlArray as a) -> [ for x in a -> System.Convert.ToInt32 x ] | _ -> []
                    if bornes.IsEmpty || bornes.Length % 2 <> 0 then refuser "expected bars = [first, last, ...]"
                    let longueur = lire "weak_length" 1.0
                    if longueur < 0.3 || longueur > 1.0 then refuser "expected weak_length 0.3-1.0"
                    { Plages = bornes |> List.chunkBySize 2 |> List.map (fun l -> l[0], l[1]); RetraitFaible = lire "weak_drop" 0.0; LongueurFaible = longueur
                      RetraitEntre = lire "offbeat_drop" 0.0; Montee = lire "rise" 0.0; Niveau = lire "level" 0.0; BaisseTremolo = lire "tremolo_drop" 0.0; Detache = (match lire "detach" 1.0 with x when x >= 0.3 && x <= 1.0 -> x | x -> refuser (sprintf "detach %g, expected 0.3-1.0" x)); CoupsPedale = (match b.TryGetValue "pedal_strokes" with | true, (:? bool as t) -> t | true, x -> refuser (sprintf "pedal_strokes %O, expected true or false" x) | _ -> false); ArchetMelodique = (match lire "melodic_bow" 0.0 with x when x >= 0.0 && x <= 1.0 -> x | x -> refuser (sprintf "melodic_bow %g, expected 0.0-1.0" x))
                      Envoi = (match b.TryGetValue "hall" with
                               | true, (:? int64 as n) when n >= 0L && n <= 508L -> Some(int n)
                               | true, x -> refuser (sprintf "hall %O, expected 0-508" x)
                               | _ -> None)
                      RepriseVive = (match b.TryGetValue "fast_repeat_gap" with
                                     | true, x when System.Convert.ToDouble x >= 0.0 && System.Convert.ToDouble x <= 0.8 -> Some(System.Convert.ToDouble x)
                                     | true, x -> refuser (sprintf "fast_repeat_gap %O, expected 0.0-0.8" x)
                                     | _ -> None)
                      Serrage = (match b.TryGetValue "compress" with
                                 | true, (:? TomlTable as t) ->
                                     let v (nom: string) defaut = match t.TryGetValue nom with | true, x -> System.Convert.ToDouble x | _ -> defaut
                                     let seuil, ratio, gain = v "threshold" 0.0, v "ratio" 1.0, v "gain" 0.0
                                     if t.Keys |> Seq.exists (fun k -> k <> "threshold" && k <> "ratio" && k <> "gain") || seuil > 0.0 || ratio < 1.0 || abs gain > 30.0 then
                                         refuser "expected compress = { threshold <= 0, ratio >= 1, gain -30..30 }"
                                     Some(seuil, ratio, gain)
                                 | true, x -> refuser (sprintf "compress %O, expected a table" x)
                                 | _ -> None) }
                  { rendu with Rebonds = tables |> List.map lireRebond }
                | true, x -> failwithf "%s: voice %s: bounce %O, expected a table on an sfz sound" (Path.GetFileName descriptif) piste x
                | _ -> rendu
            let rendu =
                match v.TryGetValue "string_ring" with
                | true, (:? float as x) when x >= 0.0 && x <= 1.0 && rendu.Sfz <> "" -> { rendu with Cordes = x }
                | true, x -> failwithf "%s: voice %s: string_ring %O, expected 0.0-1.0 on an sfz sound" (Path.GetFileName descriptif) piste x
                | _ -> rendu
            let rendu =
                match v.TryGetValue "repeat_ring" with
                | true, (:? float as x) when x >= 0.0 && x <= 1.0 && rendu.Sfz <> "" -> { rendu with Reprise = x }
                | true, x -> failwithf "%s: voice %s: repeat_ring %O, expected 0.0-1.0 on an sfz sound" (Path.GetFileName descriptif) piste x
                | _ -> rendu
            let rendu =
                match v.TryGetValue "tremolo_lead_drop" with
                | true, (:? int64 as n) when n >= 0L && n <= 100L && rendu.Sfz <> "" -> { rendu with RetraitTremolo = int n }
                | true, x -> failwithf "%s: voice %s: tremolo_lead_drop %O, expected 0-100 on an sfz sound" (Path.GetFileName descriptif) piste x
                | _ -> rendu
            let rendu =
                match v.TryGetValue "tremolo_end_drop" with
                | true, (:? int64 as n) when n >= 0L && n <= 100L && rendu.Sfz <> "" -> { rendu with RetraitArrivee = int n }
                | true, x -> failwithf "%s: voice %s: tremolo_end_drop %O, expected 0-100 on an sfz sound" (Path.GetFileName descriptif) piste x
                | _ -> rendu
            let rendu =
                match v.TryGetValue "tremolo_below_ms" with
                | true, (:? int64 as n) when n >= 0L && n <= 300L && rendu.Sfz <> "" -> { rendu with Tremolo = float n }
                | true, x -> failwithf "%s: voice %s: tremolo_below_ms %O, expected 0-300 on an sfz sound" (Path.GetFileName descriptif) piste x
                | _ -> rendu
            let rendu =
                match v.TryGetValue "fast_slur_overlap" with
                | true, (:? float as x) when x > 0.0 && x <= 0.95 && rendu.Sfz <> "" -> { rendu with Recouvrement = x }
                | true, x -> failwithf "%s: voice %s: fast_slur_overlap %O, expected 0.0-0.95 on an sfz sound" (Path.GetFileName descriptif) piste x
                | _ -> rendu
            let rendu =
                match v.TryGetValue "fast_repeat_gap" with
                | true, (:? float as x) when x >= 0.0 && x <= 0.8 && rendu.Sfz <> "" -> { rendu with RepriseVive = x }
                | true, x -> failwithf "%s: voice %s: fast_repeat_gap %O, expected 0.0-0.8 on an sfz sound" (Path.GetFileName descriptif) piste x
                | _ -> rendu
            let rendu =
                match v.TryGetValue "tremolo_skip_ms" with
                | true, (:? int64 as n) when n >= 0L && n <= 500L && rendu.Sfz <> "" -> { rendu with SautTremolo = float n }
                | true, x -> failwithf "%s: voice %s: tremolo_skip_ms %O, expected 0-500 on an sfz sound" (Path.GetFileName descriptif) piste x
                | _ -> rendu
            let rendu =
                match v.TryGetValue "steady_below_ms" with
                | true, (:? int64 as n) when n >= 0L && n <= 1000L && rendu.Sfz <> "" -> { rendu with PriseFixe = float n }
                | true, x -> failwithf "%s: voice %s: steady_below_ms %O, expected 0-1000 on an sfz sound" (Path.GetFileName descriptif) piste x
                | _ -> rendu
            // `play` : le son nu et ses intentions, sans aucune des retouches ; un son qui n'en a pas joue comme d'habitude
            let rendu =
                match v.TryGetValue "play", rendu.Jeu with
                | (true, (:? TomlTable as p)), jeu when p.Keys |> Seq.forall (fun k -> List.contains k [ "slur_onset"; "slur_gap"; "repeat_gap" ]) ->
                    let lire (cle: string) defaut =
                        match p.TryGetValue cle with
                        | true, (:? int64 as n) when n >= 0L && float n <= partMax -> float n
                        | true, (:? float as x) when x >= 0.0 && x <= partMax -> x
                        | true, x -> failwithf "%s: voice %s: play %s %O, expected 0 to %g (%% of the note)" (Path.GetFileName descriptif) piste cle x partMax
                        | _ -> defaut
                    match jeu with
                    | None -> rendu
                    | Some j ->
                        { rendu with
                            Intentions = Some { j with Entree = lire "slur_onset" j.Entree; FinLiaison = lire "slur_gap" j.FinLiaison; Repetition = lire "repeat_gap" j.Repetition }
                            Sfz = (if j.Fichier = "" then rendu.Sfz else j.Fichier)
                            Liaisons = true; Ensemble = None; Tremolo = 0.0; Battement = None; Archet = None; Prises = None; PriseFixe = 0.0; Rapide = 0.0
                            CoupsSepares = []; MesuresLiees = []; TremoloEcrit = []; Rebonds = []; Cordes = 0.0; Reprise = 0.0; RepriseVive = 0.0
                            Recouvrement = 0.0; RetraitTremolo = 0; RetraitArrivee = 0; SautTremolo = 0.0 }
                | (true, x), _ -> failwithf "%s: voice %s: play %O, expected { slur_onset?, slur_gap?, repeat_gap? }" (Path.GetFileName descriptif) piste x
                | _ -> rendu
            let place =
                match v.TryGetValue "place" with
                | true, (:? int64 as n) when n >= -100L && n <= 100L -> int n
                | true, x -> failwithf "%s: voice %s: place %O, expected -100 (left) to 100 (right)" (Path.GetFileName descriptif) piste x
                | _ -> 0
            let echo =
                match v.TryGetValue "echo" with
                | true, (:? int64 as n) when n >= 0L && n <= 100L -> int n
                | true, x -> failwithf "%s: voice %s: echo %O, expected 0 to 100" (Path.GetFileName descriptif) piste x
                | _ -> 0
            let typeEcho =
                match v.TryGetValue "echo_type" with
                | true, (:? string as t) when List.contains t typesEcho -> List.findIndex ((=) t) typesEcho
                | true, x -> failwithf "%s: voice %s: echo_type %O, expected %s" (Path.GetFileName descriptif) piste x (String.concat ", " typesEcho)
                | _ -> 0
            let dureeEcho =
                match v.TryGetValue "echo_time" with
                | true, (:? string as t) when (lireDureeEcho t).IsSome -> t
                | true, (:? int64 as n) when (lireDureeEcho (string n)).IsSome -> string n
                | true, x -> failwithf "%s: voice %s: echo_time %O, expected %d to %d (ms) or one of %s" (Path.GetFileName descriptif) piste x echoMin echoMax (String.concat ", " (List.map fst divisionsEcho))
                | _ -> dureeEchoDefaut
            let pourcent cle maximum defaut =
                match v.TryGetValue cle with
                | true, (:? int64 as n) when n >= 0L && n <= int64 maximum -> int n
                | true, x -> failwithf "%s: voice %s: %s %O, expected 0 to %d" (Path.GetFileName descriptif) piste cle x maximum
                | _ -> defaut
            let gain =
                match v.TryGetValue "level" with
                | true, (:? int64 as n) when rendu.Vst <> "" && n >= -24L && n <= 6L -> int n
                | true, x -> failwithf "%s: voice %s: level %O, expected -24 to 6 (dB) on a plugin sound" (Path.GetFileName descriptif) piste x
                | _ -> 0
            let tone =
                // un synthé décrit a ses clés à lui ; les autres se partagent celles d'ici
                let decrit = SynthKnobs.duPlugin rendu.Vst
                let connues = "expert" :: (match decrit with Some s -> s.Knobs |> List.map (fun k -> k.Key) | None -> clesTone)
                match v.TryGetValue "synth" with
                | true, (:? TomlTable as p) when rendu.Vst <> "" && p.Keys |> Seq.forall (fun k -> List.contains k connues) ->
                    let n = toneNeutre
                    let lire (cle: string) defaut =
                        match p.TryGetValue cle with
                        | true, (:? int64 as x) when x >= -100L && x <= 100L -> int x
                        | true, x -> failwithf "%s: voice %s: synth %s %O, expected a number from -100 to 100" (Path.GetFileName descriptif) piste cle x
                        | _ -> defaut
                    let expert =
                        match p.TryGetValue "expert" with
                        | true, (:? TomlTable as e) ->
                            let connus = Expert.settingsOf rendu.Vst
                            [ for KeyValue(cle, x) in e do
                                match connus.TryFind cle, x with
                                | Some _, (:? int64 as x) -> cle, int x
                                | _ -> failwithf "%s: voice %s: synth expert %s %O, expected a setting of %s (bank/expert.tsv) and a whole number" (Path.GetFileName descriptif) piste cle x rendu.Vst ]
                            |> Map.ofList
                        | _ -> Map.empty
                    if decrit.IsSome then toneContre None { n with Knobs = connues |> List.filter ((<>) "expert") |> List.map (fun cle -> cle, lire cle 0) |> Map.ofList; Expert = expert }
                    else
                    toneContre None
                        { Brightness = lire "brightness" n.Brightness; Attack = lire "attack" n.Attack; Length = lire "length" n.Length; Dynamics = lire "dynamics" n.Dynamics
                          Glide = lire "glide" n.Glide; LfoTarget = (match p.TryGetValue "lfo_target" with | true, x -> string x | _ -> n.LfoTarget)
                          LfoRate = lire "lfo_rate" n.LfoRate; LfoDepth = lire "lfo_depth" n.LfoDepth; LfoRamp = lire "lfo_ramp" n.LfoRamp; Movement = lire "movement" n.Movement
                          Tremolo = lire "tremolo" n.Tremolo; Speaker = lire "speaker" n.Speaker; Amp = lire "amp" n.Amp; Correction = lire "correction" n.Correction
                          Knobs = Map.empty; Expert = expert }
                | true, x -> failwithf "%s: voice %s: synth %O, expected { %s } on a plugin sound" (Path.GetFileName descriptif) piste x (String.concat "?, " connues + "?")
                | _ -> None
            let jumeau = canaux.TryFind piste |> Option.bind snd |> Option.map ((+) 1)
            { Piste = piste; Canal = canal; Jumeau = jumeau; Nom = (match v.TryGetValue "instrument" with | true, x -> string x | _ -> piste.TrimEnd ':'); Son = son; Rendu = rendu; Volume = volume; Place = place; Gain = gain; Tone = tone; Echo = echo; EchoType = typeEcho; EchoTime = dureeEcho; EchoFeedback = pourcent "echo_feedback" echoFeedbackMax echoFeedbackDefaut; EchoMix = pourcent "echo_mix" 100 echoMixDefaut; Solo = None; Partie = None }
        [ for v in voix -> lireVoix v ]
        |> fun base' ->
            // une voix de plus par pupitre qui a des solos, sur un canal libre (le 10 reste aux percussions), après les autres
            let pris = canaux |> Map.toList |> List.collect (fun (_, (c, j)) -> (c + 1) :: (Option.toList j |> List.map ((+) 1)))
            let libres = [ 1 .. 16 ] |> List.filter (fun c -> c <> 10 && not (List.contains c pris))
            let solos = [ for v in voix do match v.TryGetValue "solo" with | true, (:? TomlTable as s) -> string v["track"], s | true, x -> failwithf "%s: solo %O, expected { sound, velocity? }" (Path.GetFileName descriptif) x | _ -> () ]
            if solos.Length > libres.Length then failwithf "%s: no free MIDI channel for the solo voices" (Path.GetFileName descriptif)
            base' @ [ for (piste, s), canal in List.zip solos (List.truncate solos.Length libres) do
                        let pupitre = base' |> List.find (fun v -> v.Piste = piste)
                        for k in s.Keys do if not (List.contains k clesSolo) then failwithf "%s: voice %s: solo: unknown key %s" (Path.GetFileName descriptif) piste k
                        if not (s.ContainsKey "sound") then failwithf "%s: voice %s: solo without sound" (Path.GetFileName descriptif) piste
                        let lue = lireVoix (tableSolo (voix |> Seq.find (fun v -> string v["track"] = piste)) s)
                        let velocites =
                            let mauvais (x: obj) = failwithf "%s: voice %s: solo velocity %O, expected a number or a list of numbers" (Path.GetFileName descriptif) piste x
                            match s.TryGetValue "velocity" with
                            | true, (:? int64 as n) -> [ int n ]
                            | true, (:? TomlArray as l) when l.Count > 0 -> [ for x in l -> match x with :? int64 as n -> int n | x -> mauvais x ]
                            | true, x -> mauvais x
                            | _ -> [ 0 ]
                        let tutti =
                            match s.TryGetValue "tutti_bar" with
                            | true, (:? int64 as n) when n >= 1L -> Some(int n)
                            | true, x -> failwithf "%s: voice %s: solo tutti_bar %O, expected a bar number" (Path.GetFileName descriptif) piste x
                            | _ -> None
                        { lue with Canal = canal; Jumeau = None; Nom = pupitre.Nom + " (solo)"; Place = (if s.ContainsKey "place" then lue.Place else pupitre.Place)
                                   Solo = Some { Pupitre = pupitre.Canal; Velocites = velocites; Tutti = tutti } } ]
        |> fun avecSolos ->
            // une voix de plus par passage réglé à part, sur un canal libre, après les solos
            let pris = avecSolos |> List.collect canauxDe
            let libres = [ 1 .. 16 ] |> List.filter (fun c -> c <> 10 && not (List.contains c pris))
            let nom = Path.GetFileName descriptif
            let debut (mesures: string) = match System.Int32.TryParse(mesures.Split('-')[0]) with | true, n -> n | _ -> failwithf "%s: passage %s: expected bars like 116-175" nom mesures
            let passagesDuMorceau = passagesDuModele modele |> List.map fst
            // d'où viennent les notes d'un passage : la voix du pupitre, ou sa voix solo (nom, table qui porte `parts`, la voix telle qu'elle est)
            let origines =
                [ for v in voix do
                    let piste = string v["track"]
                    let t = TomlTable()
                    for KeyValue(k, x) in v do if k <> "parts" && k <> "solo" then t[k] <- x
                    yield piste, v, t, false
                    match v.TryGetValue "solo" with
                    | true, (:? TomlTable as s) -> yield nomSolo piste, s, tableSolo v s, true
                    | _ -> () ]
            let parties =
                [ for (cle, porteuse, telleQuelle, duSolo) in origines do
                    let piste = string telleQuelle["track"]
                    let v = porteuse
                    let ecrites =
                        let entrees =
                            match v.TryGetValue "parts" with
                            | true, (:? TomlTableArray as a) -> List.ofSeq a
                            | true, (:? TomlArray as a) -> [ for x in a -> match x with :? TomlTable as t -> t | x -> failwithf "%s: voice %s: parts: %O, expected tables" nom piste x ]
                            | true, x -> failwithf "%s: voice %s: parts %O, expected [{ bars, sound?, volume?, play? }]" nom piste x
                            | _ -> []
                        [ for e in entrees do
                            for k in e.Keys do if not (List.contains k [ "bars"; "sound"; "volume"; "level"; "synth"; "echo"; "echo_type"; "echo_time"; "echo_feedback"; "echo_mix"; "play" ]) then failwithf "%s: voice %s: parts: unknown key %s" nom piste k
                            match e.TryGetValue "bars" with
                            | true, (:? string as b) -> yield b, e
                            | _ -> failwithf "%s: voice %s: parts: each one needs bars = \"first-last\"" nom piste ]
                    let demandees = (sons |> Map.toList |> List.map fst) @ reglees |> List.filter (fun k -> estPartie k && pisteDePartie k = cle) |> List.map mesuresDePartie
                    let toutes = (List.map fst ecrites @ demandees) |> List.distinct |> List.sortBy (fun m -> debut m, m)
                    for mesures in toutes do
                        if not (List.contains mesures passagesDuMorceau) then
                            failwithf "%s: voice %s: bars %s is not one of the piece's passages (%s)" nom cle mesures (if passagesDuMorceau.IsEmpty then "none described" else String.concat ", " passagesDuMorceau)
                    let principale = avecSolos |> List.find (fun x -> x.Piste = piste && x.Solo.IsSome = duSolo && x.Partie.IsNone)
                    for mesures in toutes do
                        // la voix telle qu'elle est, puis ce que le passage change
                        let t = TomlTable()
                        for KeyValue(k, x) in telleQuelle do t[k] <- x
                        match ecrites |> List.tryFind (fun (m, _) -> m = mesures) with
                        | Some(_, e) ->
                            match e.TryGetValue "sound" with | true, (:? string as s) -> changerSon catalogue t s | true, x -> failwithf "%s: voice %s: parts: sound %O" nom piste x | _ -> ()
                            match e.TryGetValue "volume" with | true, x -> t["volume"] <- x | _ -> ()
                            for k in [ "level"; "synth"; "echo"; "echo_type"; "echo_time"; "echo_feedback"; "echo_mix"; "play" ] do match e.TryGetValue k with | true, x -> t[k] <- x | _ -> ()
                        | None -> ()
                        sons.TryFind(nomPartie cle mesures) |> Option.iter (changerSon catalogue t)
                        let p = lireVoix t
                        yield { p with Jumeau = None; Nom = sprintf "%s (bars %s)" principale.Nom mesures; Place = principale.Place
                                       Rendu = { p.Rendu with Salle = principale.Rendu.Salle }; Solo = None; Partie = Some { Voix = principale.Canal; Mesures = mesures; DuSolo = duSolo } } ]
            if parties.Length > libres.Length then failwithf "%s: no free MIDI channel left for %d passage(s) of their own" nom parties.Length
            avecSolos @ List.map2 (fun p c -> { p with Canal = c }) parties (List.truncate parties.Length libres)
    | _ -> failwithf "%s: no [[voices]]" (Path.GetFileName descriptif)

/// Voix d'un MIDI avec ces sons choisis (nomVoix → son).
let voixAvec (sons: Map<string, string>) racineBanque midi = voixAvecParties sons [] racineBanque midi

/// Synthés par morceau sur ce poste ; None : pas de limite (le Mac, qui joue le direct). Le serveur de secours, reconnu à BANK_VST, en permet
/// quatre par cœur en plus de celui de Pd : huit, pendant l'enchaînement de deux morceaux, y prennent environ un cœur (mesuré sur Oracle avec
/// le Moog). Un cœur de plus au serveur, et la limite monte au lancement suivant. SYNTH_LIMIT la fixe à la main.
let limiteSynthes: int option =
    match System.Int32.TryParse(System.Environment.GetEnvironmentVariable "SYNTH_LIMIT") with
    | true, n when n >= 0 -> Some n
    | _ when tousLesPlugins () -> None
    | _ -> Some(4 * max 1 (System.Environment.ProcessorCount - 1))

/// Les mêmes sons, où les synthés au-delà de `limite` laissent la place à leur remplaçant (`fallback`). Les plus en vue gardent le leur :
/// la mélodie, puis le contrechant, la basse, l'harmonie. La batterie ne compte pas : un morceau n'en a qu'une et elle demande peu (la 808, autant qu'un
/// Moog). Rien n'est écrit : l'arrangement garde ses synthés pour un poste qui les tient.
let limiterSynthes (limite: int option) (racineBanque: string) (midi: string) (sons: Map<string, string>) =
    match limite with
    | None -> sons
    | Some limite ->
        let piste (v: Voix) = let nom = nomVoix v in if estPartie nom then pisteDePartie nom else nom
        // un synthé par piste et par preset, comme les boîtes du lecteur
        let synthe (v: Voix) = v.Rendu.Vst, v.Rendu.Preset, piste v
        let voix = voixAvec sons racineBanque midi |> List.filter (fun v -> v.Rendu.Vst <> "" && estSynthe v.Rendu && not (estKit v.Rendu))
        if (voix |> List.distinctBy synthe).Length <= limite then sons
        else
            let roles =
                match Toml.ToModel(File.ReadAllText(Path.ChangeExtension(midi.Replace(".played.mid", ".mid"), ".toml"))).TryGetValue "voices" with
                | true, (:? TomlTableArray as l) -> Map.ofList [ for v in l -> string v["track"], (match v.TryGetValue "role" with | true, r -> string r | _ -> "") ]
                | _ -> Map.empty
            let rang (v: Voix) =
                if (nomVoix v).Contains "/solo" then 0
                else match roles.TryFind v.Piste with Some "melody" -> 0 | Some "countermelody" -> 1 | Some "bass" -> 2 | _ -> 3
            let gardes = voix |> List.sortBy rang |> List.map synthe |> List.distinct |> List.truncate limite |> Set.ofList
            let replis = lireReplis racineBanque
            (sons, voix) ||> List.fold (fun sons v ->
                match replis.TryFind v.Son with
                | Some repli when not (gardes.Contains(synthe v)) -> Map.add (nomVoix v) repli sons
                | _ -> sons)
/// Voix d'un MIDI avec les sons de son descriptif.
let voixPour racineBanque midi = voixAvec Map.empty racineBanque midi

/// Mixage d'une voix choisi à l'écoute, en écarts autour de l'équilibre du descriptif. Level : dB ; Reverb : envoi vers la salle
/// (sur 127) ; Pan : place (de -100 à gauche à 100 à droite). SlurOnset, SlurGap, RepeatGap : les intentions de jeu, en % de la note ; None : celles du
/// morceau, ou du son choisi. Elles se calculent avec les notes : on les entend au départ suivant, pas pendant qu'on tire le curseur.
type Dosage = { Level: int; Reverb: int; Pan: int; Echo: int; EchoType: int option; EchoTime: string option; EchoFeedback: int option; EchoMix: int option; SlurOnset: int option; SlurGap: int option; RepeatGap: int option
                Tone: Tone option }   // son d'un synthé ; None : celui du preset. Un arrangement d'avant ne l'a pas
/// Les réglages de son qu'on entend : ceux de ce mixage, sinon ceux du morceau.
let toneDe (d: Dosage) (v: Voix) = d.Tone |> Option.orElse v.Tone
let dosageNeutre = { Level = 0; Reverb = 0; Pan = 0; Echo = 0; EchoType = None; EchoTime = None; EchoFeedback = None; EchoMix = None; SlurOnset = None; SlurGap = None; RepeatGap = None; Tone = None }
/// Passages réglés à part par ce mixage, qui ont besoin de leur voix (voixAvecParties).
let partiesReglees (mix: Map<string, Dosage>) = [ for KeyValue(k, d) in mix do if estPartie k && d <> dosageNeutre then yield k ]
/// Une voix avec les intentions de ce mixage ; inchangée si elle n'en a pas (`play`).
let intentionsAvec (d: Dosage) (v: Voix) =
    match v.Rendu.Intentions with
    | None -> v
    | Some j ->
        let ou defaut (x: int option) = match x with Some n -> max 0.0 (min partMax (float n)) | None -> defaut
        { v with Rendu = { v.Rendu with Intentions = Some { j with Entree = ou j.Entree d.SlurOnset; FinLiaison = ou j.FinLiaison d.SlurGap; Repetition = ou j.Repetition d.RepeatGap } } }
/// Le niveau est borné : une voix ne disparaît pas.
let ecartMin, ecartMax = -12, 6
/// Le curseur de volume du dock : toujours la même plage, en dB (osc/wwwroot/music.html a les mêmes bornes).
let curseurMin, curseurMax = -24, 6
let private borner a b x = max a (min b x)
/// Volume (contrôleur 7) d'une voix avec cet écart. Le contrôleur suit la loi du General MIDI : gain = 40 log10(v / 127) dB. Un
/// plugin ne le suit pas : son écart passe par le gain du compresseur (Player.fs).
let volumeAvec (ecart: int) (v: Voix) =
    if ecart = 0 || v.Rendu.Vst <> "" then v.Volume
    else int (borner 1.0 127.0 (System.Math.Round(float v.Volume * 10.0 ** (float ecart / 40.0))))
let salleAvec (d: Dosage) (envoi: int) = borner 0 127 (envoi + d.Reverb)
/// Envoi d'une voix vers l'écho commun du lecteur, de 0 à 100.
let echoAvec (d: Dosage) (v: Voix) = borner 0 100 (v.Echo + d.Echo)
let typeEchoAvec (d: Dosage) (v: Voix) = d.EchoType |> Option.defaultValue v.EchoType |> borner 0 (typesEcho.Length - 1)
let dureeEchoAvec (d: Dosage) (v: Voix) = d.EchoTime |> Option.filter (fun t -> (lireDureeEcho t).IsSome) |> Option.defaultValue v.EchoTime
let feedbackEchoAvec (d: Dosage) (v: Voix) = d.EchoFeedback |> Option.defaultValue v.EchoFeedback |> borner 0 echoFeedbackMax
let mixEchoAvec (d: Dosage) (v: Voix) = d.EchoMix |> Option.defaultValue v.EchoMix |> borner 0 100
/// Comme elle s'écrit dans un descriptif : un nombre de ms, ou une division entre guillemets.
let private ecrireDureeEcho (t: string) = match lireDureeEcho t with Some(DureeEcho.Ms n) -> string n | _ -> sprintf "\"%s\"" t
let placeAvec (d: Dosage) (v: Voix) = borner -100 100 (v.Place + d.Pan)
/// Contrôleur 10 pour une place de -100 à 100.
let controleurPlace (place: int) = int (64.0 + System.Math.Round(float place * 0.63))
/// Le plus grand écart de niveau utile : au-delà, le contrôleur est au bout de sa course.
let niveauPossible (v: Voix) =
    if v.Rendu.Vst <> "" then min ecartMax (curseurMax - v.Gain) elif v.Volume <= 0 then 0 else min ecartMax (int (floor (40.0 * System.Math.Log10(127.0 / float v.Volume) + 0.01)))
/// Les écarts de niveau que le curseur du dock permet à cette voix, dont le descriptif garde déjà `garde` dB : le curseur a une
/// plage fixe, l'écart part de ce qui est gardé. En haut, le contrôleur peut être au bout de sa course avant.
let ecartsDuCurseur (garde: int) (v: Voix) =
    let haut =
        if v.Rendu.Vst <> "" then curseurMax - v.Gain
        elif v.Volume <= 0 then 0
        else min (curseurMax - garde) (int (floor (40.0 * System.Math.Log10(127.0 / float v.Volume) + 0.01)))
    min 0 (curseurMin - garde), max 0 haut
/// Écrit le son et le volume de chaque voix dans le descriptif du MIDI, à la place de ses lignes `sound`
/// et `volume` (ajoutée sous `sound` si absente ; retirée si c'est le volume par défaut). Le reste du
/// fichier est gardé à l'octet : commentaires, ordre, mise en forme.
let enregistrerReglages (midi: string) (voix: Voix list) =
    let descriptif = Path.ChangeExtension(midi.Replace(".played.mid", ".mid"), ".toml")
    let lignes = File.ReadAllLines descriptif
    let cle (l: string) = let t = l.TrimStart() in if t.Contains "=" then t.Substring(0, t.IndexOf '=').Trim() else ""
    let valeur (l: string) = l.Substring(l.IndexOf '=' + 1).Trim().Trim('"')
    // blocs [[voices]] : de leur en-tête à l'en-tête suivant
    let debuts = [ for i in 0 .. lignes.Length - 1 do if lignes[i].Trim().StartsWith "[" then yield i ] @ [ lignes.Length ]
    let res = ResizeArray<string>(lignes |> Array.take debuts.Head)
    for (a, b) in List.pairwise debuts do
        let bloc = lignes[a .. b - 1]
        let piste = bloc |> Array.tryFind (fun l -> cle l = "track") |> Option.map valeur
        match bloc[0].Trim(), piste |> Option.bind (fun p -> voix |> List.tryFind (fun v -> v.Piste = p && v.Solo.IsNone)) with
        | "[[voices]]", Some v ->
            for l in bloc do
                match cle l with
                | "volume" -> ()
                | "sound" ->
                    res.Add(sprintf "sound = \"%s\"" v.Son)
                    if v.Volume <> v.Rendu.Volume then res.Add(sprintf "volume = %d" v.Volume)
                | _ -> res.Add l
        | _ -> res.AddRange bloc
    File.WriteAllLines(descriptif, res)
    descriptif

/// Crochets et accolades ouverts moins fermés dans une ligne de TOML, hors chaînes et commentaire.
let private ouverts (l: string) =
    let mutable n, chaine, i = 0, false, 0
    while i < l.Length do
        match l[i] with
        | '\\' when chaine -> i <- i + 1
        | '"' -> chaine <- not chaine
        | '#' when not chaine -> i <- l.Length
        | '[' | '{' when not chaine -> n <- n + 1
        | ']' | '}' when not chaine -> n <- n - 1
        | _ -> ()
        i <- i + 1
    n

/// Les lignes d'une table, une entrée par clé : une valeur écrite sur plusieurs lignes (`bounce = [` … `]`) part ou reste entière.
let private enEntrees (bloc: string[]) =
    let res, reste = ResizeArray<string>(), ref 0
    for l in bloc do
        if reste.Value > 0 then res[res.Count - 1] <- res[res.Count - 1] + "\n" + l else res.Add l
        reste.Value <- reste.Value + ouverts l
    res.ToArray()

/// Écrit dans le descriptif d'un MIDI une version choisie à l'écoute (sons et mixage par voix) : elle devient le morceau. Seules les lignes `sound`,
/// `volume`, `level`, `synth`, `hall`, `place`, `echo` et `play` des voix changées bougent, et les réglages que le nouveau son ne sait pas jouer partent, comme à l'écoute
/// (changerSon). Le fichier est relu : s'il ne donne pas la version entendue, il est remis comme il était et c'est une erreur.
let enregistrerVersion (racineBanque: string) (midi: string) (sons: Map<string, string>) (mixage: Map<string, Dosage>) =
    let descriptif = Path.ChangeExtension(midi.Replace(".played.mid", ".mid"), ".toml")
    let avant = File.ReadAllText descriptif
    let regler (v: Voix) = match mixage.TryFind(nomVoix v) with Some d -> { intentionsAvec d v with Volume = volumeAvec d.Level v; Place = placeAvec d v; Echo = echoAvec d v; EchoType = (if echoAvec d v = 0 then 0 else typeEchoAvec d v); EchoTime = (if echoAvec d v = 0 then dureeEchoDefaut else dureeEchoAvec d v); EchoFeedback = (if echoAvec d v = 0 then echoFeedbackDefaut else feedbackEchoAvec d v); EchoMix = (if echoAvec d v = 0 then echoMixDefaut else mixEchoAvec d v) } | None -> v
    let voulues =
        voixAvecParties sons (partiesReglees mixage) racineBanque midi |> List.map (fun v ->
            let d = mixage.TryFind(nomVoix v) |> Option.defaultValue dosageNeutre
            if d.Reverb <> 0 && v.Rendu.Rebonds |> List.exists (fun r -> r.Envoi.IsSome) then failwithf "%s: its reverb changes along the piece and cannot be kept yet" v.Nom
            let v' = regler v
            { v' with Rendu = { v'.Rendu with Salle = salleAvec d v'.Rendu.Salle }
                      Gain = (if v.Rendu.Vst <> "" then borner curseurMin curseurMax (v.Gain + d.Level) else 0)
                      Tone = toneDe d v |> Option.bind (toneContre None) })
    let changees = voulues |> List.filter (fun v -> sons.ContainsKey(nomVoix v) || mixage.ContainsKey(nomVoix v))
    // une voix (pupitre ou solo, par son canal) dont un passage change réécrit sa ligne `parts`, avec tous ses passages
    let partiesChangees = changees |> List.choose (fun v -> v.Partie |> Option.map (fun p -> p.Voix)) |> set
    let principales = voulues |> List.filter (fun v -> v.Solo.IsNone && v.Partie.IsNone)
    let solos = voulues |> List.filter (fun v -> v.Solo.IsSome && v.Partie.IsNone)
    let aReecrire (v: Voix) = List.contains v changees || partiesChangees.Contains v.Canal
    let ecrirePartie (x: Voix) =
        let jeu = match x.Rendu.Intentions with Some j -> sprintf ", play = { slur_onset = %g, slur_gap = %g, repeat_gap = %g }" j.Entree j.FinLiaison j.Repetition | None -> ""
        // toujours écrits : un passage prend sinon ceux de sa voix
        let synthe = if x.Rendu.Vst = "" then "" else sprintf ", level = %d, synth = %s" x.Gain (ecrireTone (defaultArg x.Tone toneNeutre))
        let echo = if x.Echo <> 0 || voulues |> List.exists (fun v -> v.Canal = x.Partie.Value.Voix && v.Echo <> 0) then sprintf ", echo = %d, echo_type = \"%s\", echo_time = %s, echo_feedback = %d, echo_mix = %d" x.Echo typesEcho[x.EchoType] (ecrireDureeEcho x.EchoTime) x.EchoFeedback x.EchoMix else ""
        sprintf "{ bars = \"%s\", sound = \"%s\", volume = %d%s%s%s }" x.Partie.Value.Mesures x.Son x.Volume synthe echo jeu
    let partiesDe (v: Voix) = voulues |> List.filter (fun x -> x.Partie |> Option.exists (fun p -> p.Voix = v.Canal))
    let modeleAvant = Toml.ToModel avant
    let catalogue = lireCatalogue racineBanque
    // les clés qu'oublie un changement de son
    let oubliees =
        match Toml.ToModel(avant).TryGetValue "voices" with
        | true, (:? TomlTableArray as voix) ->
            Map.ofList
                [ for v in voix do
                    let piste = string v["track"]
                    match sons.TryFind piste with
                    | Some son ->
                        let cles = Set.ofSeq v.Keys
                        changerSon catalogue v son
                        yield piste, cles - Set.ofSeq v.Keys
                    | None -> () ]
        | _ -> Map.empty
    let ligneSolo (v: Voix) (ancienne: string) =
        let s =
            match modeleAvant.TryGetValue "voices" with
            | true, (:? TomlTableArray as a) -> a |> Seq.find (fun x -> string x["track"] = v.Piste) |> fun x -> x["solo"] :?> TomlTable
            | _ -> failwithf "%s: no [[voices]]" (Path.GetFileName descriptif)
        let d = mixage.TryFind(nomVoix v) |> Option.defaultValue dosageNeutre
        let duSon = catalogue[v.Son]
        let valeur (x: obj) = match x with :? TomlArray as l -> "[" + String.concat ", " [ for y in l -> string y ] + "]" | x -> string x
        let champs =
            [ yield sprintf "sound = \"%s\"" v.Son
              for k in [ "velocity"; "tutti_bar" ] do match s.TryGetValue k with | true, x -> yield sprintf "%s = %s" k (valeur x) | _ -> ()
              if v.Volume <> duSon.Volume then yield sprintf "volume = %d" v.Volume
              if v.Gain <> 0 then yield sprintf "level = %d" v.Gain
              match v.Tone with Some t -> yield "synth = " + ecrireTone t | None -> ()
              if s.ContainsKey "place" || d.Pan <> 0 then yield sprintf "place = %d" v.Place
              if s.ContainsKey "hall" || d.Reverb <> 0 then yield sprintf "hall = %d" v.Rendu.Salle
              if v.Echo <> 0 then yield sprintf "echo = %d" v.Echo
              if v.EchoType <> 0 then yield sprintf "echo_type = \"%s\"" typesEcho[v.EchoType]
              if v.EchoTime <> dureeEchoDefaut then yield "echo_time = " + ecrireDureeEcho v.EchoTime
              if v.EchoFeedback <> echoFeedbackDefaut then yield sprintf "echo_feedback = %d" v.EchoFeedback
              if v.EchoMix <> echoMixDefaut then yield sprintf "echo_mix = %d" v.EchoMix
              match v.Rendu.Intentions with
              | Some j when s.ContainsKey "play" || d.SlurOnset.IsSome || d.SlurGap.IsSome || d.RepeatGap.IsSome ->
                  yield sprintf "play = { slur_onset = %g, slur_gap = %g, repeat_gap = %g }" j.Entree j.FinLiaison j.Repetition
              | _ -> ()
              match partiesDe v with [] -> () | l -> yield "parts = [" + String.concat ", " (List.map ecrirePartie l) + "]" ]
        let commentaire = match ancienne.IndexOf "   #" with -1 -> "" | i -> ancienne.Substring i
        sprintf "solo = { %s }%s" (String.concat ", " champs) commentaire
    let cle (l: string) = let t = l.TrimStart() in if t.StartsWith "#" || not (t.Contains "=") then "" else t.Substring(0, t.IndexOf '=').Trim()
    let lignes = avant.Split '\n'
    let debuts = [ for i in 0 .. lignes.Length - 1 do if lignes[i].StartsWith "[" then yield i ] @ [ lignes.Length ]
    let res = ResizeArray<string>(lignes |> Array.take debuts.Head)
    for (a, b) in List.pairwise debuts do
        let bloc = lignes[a .. b - 1] |> enEntrees
        let piste = bloc |> Array.tryFind (fun l -> cle l = "track") |> Option.map (fun l -> l.Split('"')[1])
        let solo = piste |> Option.bind (fun p -> solos |> List.tryFind (fun v -> v.Piste = p && aReecrire v))
        match bloc[0].Trim(), piste |> Option.bind (fun p -> principales |> List.tryFind (fun v -> v.Piste = p && aReecrire v)) with
        | "[[voices]]", None when solo.IsSome ->
            for l in bloc do res.Add(if cle l = "solo" then ligneSolo solo.Value l else l)
        | "[[voices]]", Some v ->
            let d = mixage.TryFind v.Piste |> Option.defaultValue dosageNeutre
            let duSon = catalogue[v.Son]
            // valeur à écrire ; None : la ligne s'en va ; absente d'ici : elle ne bouge pas
            let ecrites =
                [ if sons.ContainsKey v.Piste then yield "sound", Some(sprintf "\"%s\"" v.Son)
                  if sons.ContainsKey v.Piste || d.Level <> 0 then yield "volume", (if v.Volume = duSon.Volume then None else Some(string v.Volume))
                  if v.Rendu.Vst <> "" && d.Level <> 0 then yield "level", (if v.Gain = 0 then None else Some(string v.Gain))
                  if d.Tone.IsSome then yield "synth", (v.Tone |> Option.map ecrireTone)
                  if d.Reverb <> 0 then yield "hall", Some(string v.Rendu.Salle)
                  if d.Pan <> 0 then yield "place", Some(string v.Place)
                  if d.Echo <> 0 then yield "echo", (if v.Echo = 0 then None else Some(string v.Echo))
                  if d.Echo <> 0 || d.EchoType.IsSome then yield "echo_type", (if v.EchoType = 0 then None else Some(sprintf "\"%s\"" typesEcho[v.EchoType]))
                  if d.Echo <> 0 || d.EchoTime.IsSome then yield "echo_time", (if v.EchoTime = dureeEchoDefaut then None else Some(ecrireDureeEcho v.EchoTime))
                  if d.Echo <> 0 || d.EchoFeedback.IsSome then yield "echo_feedback", (if v.EchoFeedback = echoFeedbackDefaut then None else Some(string v.EchoFeedback))
                  if d.Echo <> 0 || d.EchoMix.IsSome then yield "echo_mix", (if v.EchoMix = echoMixDefaut then None else Some(string v.EchoMix))
                  match v.Rendu.Intentions with
                  | Some j when d.SlurOnset.IsSome || d.SlurGap.IsSome || d.RepeatGap.IsSome ->
                      yield "play", Some(sprintf "{ slur_onset = %g, slur_gap = %g, repeat_gap = %g }   # %% de la note" j.Entree j.FinLiaison j.Repetition)
                  | _ -> ()
                  if partiesChangees.Contains v.Canal then
                      let siennes = partiesDe v
                      yield "parts", (if siennes.IsEmpty then None else Some("[" + String.concat ", " (List.map ecrirePartie siennes) + "]   # passages réglés à part")) ]
            let ligne (c, x) = sprintf "%s = %s" c x
            let presentes = bloc |> Array.map cle |> Set.ofArray
            let nouvelles = ecrites |> List.choose (fun (c, x) -> if presentes.Contains c then None else x |> Option.map (fun x -> ligne (c, x)))
            let partent = oubliees.TryFind v.Piste |> Option.defaultValue Set.empty
            for l in bloc do
                match ecrites |> List.tryFind (fun (c, _) -> c = cle l) with
                | _ when cle l = "solo" && solo.IsSome -> res.Add(ligneSolo solo.Value l)
                | Some(c, Some x) -> res.Add(ligne (c, x))
                | Some(_, None) -> ()
                | None when cle l <> "" && partent.Contains(cle l) -> ()
                | None -> res.Add l
                if cle l = "sound" then res.AddRange nouvelles
        | _ -> res.AddRange bloc
    File.WriteAllText(descriptif, String.concat "\n" res)
    let relues = try Ok(voixAvec Map.empty racineBanque midi) with e -> Error e.Message
    if relues <> Ok voulues then
        File.WriteAllText(descriptif, avant)
        failwithf "%s: this version could not be written in the piece, nothing was changed%s" (Path.GetFileName descriptif) (match relues with Error e -> " (" + e + ")" | _ -> "")

/// tempo_scale du descriptif d'un MIDI (1 s'il n'en a pas) : multiplie les tempos des indications (tempo.fsx).
let lireEchelleTempo (midi: string) =
    let descriptif = Path.ChangeExtension(midi.Replace(".played.mid", ".mid"), ".toml")
    match (Toml.ToModel(File.ReadAllText descriptif)).TryGetValue "tempo_scale" with
    | true, (:? float as x) -> x
    | true, (:? int64 as n) -> float n
    | _ -> 1.0

/// Écrit une clé d'en-tête du descriptif d'un MIDI (`ligne` = None la retire) : à la place de la ligne existante,
/// sinon sous la clé `apres`, sinon avant la première table. Le reste du fichier est gardé à l'octet.
let private ecrireCleEnTete (midi: string) (cleVoulue: string) (apres: string) (ligne: string option) =
    let descriptif = Path.ChangeExtension(midi.Replace(".played.mid", ".mid"), ".toml")
    let lignes = File.ReadAllLines descriptif |> List.ofArray
    let cle (l: string) = let t = l.TrimStart() in if t.Contains "=" then t.Substring(0, t.IndexOf '=').Trim() else ""
    let nouvelle = Option.toList ligne
    let premiereTable = lignes |> List.tryFindIndex (fun l -> l.TrimStart().StartsWith "[") |> Option.defaultValue lignes.Length
    let tete, reste = List.splitAt premiereTable lignes
    let tete =
        match tete |> List.tryFindIndex (fun l -> cle l = cleVoulue) with
        | Some i -> List.take i tete @ nouvelle @ List.skip (i + 1) tete
        | None ->
            match tete |> List.tryFindIndex (fun l -> cle l = apres) with
            | Some i -> List.take (i + 1) tete @ nouvelle @ List.skip (i + 1) tete
            | None -> tete @ nouvelle
    File.WriteAllLines(descriptif, tete @ reste)
    descriptif

/// Écrit tempo_scale dans le descriptif (retiré s'il vaut 1), sous tempo_marking.
let enregistrerEchelleTempo (midi: string) (echelle: float) =
    let ligne = if echelle = 1.0 then None else Some(sprintf "tempo_scale = %s" (echelle.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)))
    ecrireCleEnTete midi "tempo_scale" "tempo_marking" ligne

/// Une salle de halls.toml (racine de la banque) : nom court (clé, pour les touches et le chat), nom affiché,
/// et sa réponse impulsionnelle mesurée (`ir`, chemin sous soundfonts sans « -<fréquence>.wav », préparée par
/// bank/hall-ir.fsx), que le lecteur convolue avec les voix SFZ.
type Salle = { Cle: string; Nom: string; Reponse: string }

/// Salles du catalogue, dans l'ordre du fichier, et le nom de la salle par défaut.
let lireSalles (racineBanque: string) =
    let fichier = Path.Combine(racineBanque, "halls.toml")
    let modele = Toml.ToModel(File.ReadAllText fichier)
    let salles =
        [ for KeyValue(cle, v) in table modele "halls" do
            let t = v :?> TomlTable
            let texte k = match t.TryGetValue k with | true, (:? string as s) -> Some s | _ -> None
            match texte "ir" with
            | Some ir -> yield { Cle = cle; Nom = defaultArg (texte "name") cle; Reponse = ir }
            | None -> failwithf "halls.toml: %s: ir missing (impulse response, see bank/hall-ir.fsx)" cle ]
    let parDefaut =
        match modele.TryGetValue "default" with
        | true, (:? string as s) when salles |> List.exists (fun s' -> s'.Cle = s) -> s
        | true, x -> failwithf "halls.toml: default %O is not a hall" x
        | _ -> failwith "halls.toml: default missing"
    salles, parDefaut

/// Salle choisie par le descriptif d'un MIDI (`hall`), s'il en choisit une.
let lireSalle (midi: string) =
    let descriptif = Path.ChangeExtension(midi.Replace(".played.mid", ".mid"), ".toml")
    match (Toml.ToModel(File.ReadAllText descriptif)).TryGetValue "hall" with
    | true, (:? string as s) -> Some s
    | _ -> None

/// Écrit la salle dans le descriptif (`hall`, sous tempo_marking).
let enregistrerSalle (midi: string) (cle: string) =
    ecrireCleEnTete midi "hall" "tempo_marking" (Some(sprintf "hall = \"%s\"" cle))


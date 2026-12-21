% Export des événements de la partition pendant le rendu MIDI, pour les outils d'interprétation.
%
% Inclus par build.fsx (lilypond -dinclude-settings=events.ly) : aucun fichier de la source
% n'est modifié. Écrit <sortie>.events.tsv, une ligne par événement, colonnes séparées par des
% tabulations :
%   moment   portée   voix   type   valeurs…
% moment en rondes depuis le début (0.25 = une noire) ; une note d'ornement porte en plus la durée
% de grâce, négative (0.5-0.0625).
% Types : note <hauteur MIDI> <durée en rondes>, script <articulation> (trill, fermata, mordent,
% staccato…), text <texte> (Piano, Solo, Adagio…), dynamic <p|f…>, slur <-1 début|1 fin> (liaison ou liaison de phrasé),
% tie, arpeggio (accord arpégé), breathe (signe de respiration \breathe), cresc/decresc <-1|1>, mark <texte du \mark>, time <num>/<den>, tempo <unité> <battements> (le texte d'un \tempo "…" en plus, comme un text de portée « - »),
% bar <barre spéciale> (||, |., :|. : les barres simples ne sont pas écrites), partial <durée de la levée
% en rondes> (au moment 0, s'il y a une levée : la mesure 1 commence après elle, comme la gravure la numérote),
% measure <numéro> (début d'une mesure, quand le numéro de LilyPond change : une cadence \cadenzaOn n'en
% commence pas, la mesure qui la contient s'allonge d'autant ; une pause de plusieurs mesures saute plusieurs numéros).
% Une ligne de nuances (\new Dynamics) écrit ses événements comme une portée sans notes, sous son nom ou « dynamics ».

\version "2.24.0"

#(define (evenements-moment ctx)
   (let* ((m (ly:context-current-moment ctx))
          (principal (exact->inexact (/ (ly:moment-main-numerator m) (ly:moment-main-denominator m))))
          (grace (ly:moment-grace-numerator m)))
     (if (zero? grace)
         (ly:format "~a" principal)
         (ly:format "~a~a" principal
                    (exact->inexact (/ grace (ly:moment-grace-denominator m)))))))

#(define (evenements-texte x)
   (cond ((string? x) x)
         ((markup? x) (markup->string x))
         (else (ly:format "~a" x))))

#(define (evenements-id ctx type)
   (let ((c (ly:context-find ctx type)))
     (cond ((and c (not (string-null? (ly:context-id c)))) (ly:context-id c))
           ;; ligne de nuances (\new Dynamics) sans nom : elle a les alias Staff et Voice, et ne doit pas passer
           ;; pour un événement de partition (« - »)
           ((and c (eq? (ly:context-name c) 'Dynamics)) "dynamics")
           (else "-"))))

#(define (evenements-ecrire ctx . valeurs)
   (let ((p (open-file (string-append (ly:parser-output-name) ".events.tsv") "a")))
     (display (string-append
               (string-join
                (append (list (evenements-moment ctx)
                              (evenements-id ctx 'Staff)
                              (evenements-id ctx 'Voice))
                        (map evenements-texte valeurs))
                "\t")
               "\n")
              p)
     (close p)))

#(define (evenements-duree ev)
   (let ((l (ly:duration-length (ly:event-property ev 'duration))))
     (exact->inexact (/ (ly:moment-main-numerator l) (ly:moment-main-denominator l)))))

#(define (evenements-voix ctx)
   (make-performer
    (listeners
     ((note-event p ev)
      (let ((h (ly:event-property ev 'pitch)))
        (if (ly:pitch? h)
            (evenements-ecrire ctx "note" (+ 60 (ly:pitch-semitones h)) (evenements-duree ev)))))
     ((articulation-event p ev)
      (evenements-ecrire ctx "script" (ly:event-property ev 'articulation-type)))
     ((text-script-event p ev)
      (evenements-ecrire ctx "text" (ly:event-property ev 'text)))
     ;; texte sur un silence de plusieurs mesures (R2.^"Lent et douloureux" : Gymnopédies) : un autre événement
     ((multi-measure-text-event p ev)
      (evenements-ecrire ctx "text" (ly:event-property ev 'text)))
     ((absolute-dynamic-event p ev)
      (evenements-ecrire ctx "dynamic" (ly:event-property ev 'text)))
     ((slur-event p ev)
      (evenements-ecrire ctx "slur" (ly:event-property ev 'span-direction)))
     ;; liaison de phrasé \( \) : écrite comme une liaison (l'Hiver I en note ses paires de croches)
     ((phrasing-slur-event p ev)
      (evenements-ecrire ctx "slur" (ly:event-property ev 'span-direction)))
     ((tie-event p ev)
      (evenements-ecrire ctx "tie"))
     ;; accord arpégé (\arpeggio) : une ligne par accord et par voix
     ((arpeggio-event p ev)
      (evenements-ecrire ctx "arpeggio"))
     ((breathing-event p ev)
      (evenements-ecrire ctx "breathe"))
     ((crescendo-event p ev)
      (evenements-ecrire ctx "cresc" (ly:event-property ev 'span-direction)))
     ((decrescendo-event p ev)
      (evenements-ecrire ctx "decresc" (ly:event-property ev 'span-direction))))))

#(define (evenements-barres ctx)
   (define derniere #f)
   (make-performer
    ((process-music tr)
     ;; début de mesure : numéro de LilyPond, celui de la gravure (data-bar de score.fsx)
     (let ((n (ly:context-property ctx 'currentBarNumber))
           (p (ly:context-property ctx 'measurePosition)))
       (if (and (integer? n) (ly:moment? p) (zero? (ly:moment-main p)) (not (eqv? n derniere)))
           (begin (set! derniere n) (evenements-ecrire ctx "measure" n))))
     ;; levée (\partial) : measurePosition est négatif au début (-1/8 pour \partial 8, mesuré en 2.24)
     (let ((m (ly:context-current-moment ctx))
           (p (ly:context-property ctx 'measurePosition)))
       (if (and (zero? (ly:moment-main m)) (ly:moment? p) (negative? (ly:moment-main p)))
           (evenements-ecrire ctx "partial" (exact->inexact (- (ly:moment-main p))))))
     (let ((b (ly:context-property ctx 'whichBar)))
       (if (and (string? b) (not (member b (list "" "|"))))
           (evenements-ecrire ctx "bar" b))))))

#(define (evenements-partition ctx)
   (make-performer
    (listeners
     ((ad-hoc-mark-event p ev)
      (evenements-ecrire ctx "mark" (ly:event-property ev 'text)))
     ((rehearsal-mark-event p ev)
      (evenements-ecrire ctx "mark" (ly:event-property ev 'label)))
     ((time-signature-event p ev)
      (evenements-ecrire ctx "time"
                         (ly:event-property ev 'numerator) "/" (ly:event-property ev 'denominator)))
     ((tempo-change-event p ev)
      (evenements-ecrire ctx "tempo"
                         (ly:event-property ev 'tempo-unit) (ly:event-property ev 'metronome-count))
      ;; \tempo "Calmato" : le texte est aussi écrit comme un texte (portée « - »), que lisent les outils
      ;; d'interprétation au même titre qu'un « Adagio » écrit en markup
      (let ((x (ly:event-property ev 'text)))
        (if (or (string? x) (markup? x))
            (evenements-ecrire ctx "text" x)))))))

\midi {
  \context { \Voice \consists #evenements-voix }
  % ligne de nuances entre les portées d'un piano : ses nuances, soufflets et textes (rit.) ne sont dans aucune voix
  \context { \Dynamics \consists #evenements-voix }
  \context { \Score \consists #evenements-partition \consists #evenements-barres }
}

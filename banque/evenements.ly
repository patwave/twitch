% Export des événements de la partition pendant le rendu MIDI, pour les outils d'interprétation.
%
% Inclus par construire.fsx (lilypond -dinclude-settings=evenements.ly) : aucun fichier de la source
% n'est modifié. Écrit <sortie>.evenements.tsv, une ligne par événement, colonnes séparées par des
% tabulations :
%   moment   portée   voix   type   valeurs…
% moment en rondes depuis le début (0.25 = une noire) ; une note d'ornement porte en plus la durée
% de grâce, négative (0.5-0.0625).
% Types : note <hauteur MIDI> <durée en rondes>, script <articulation> (trill, fermata, mordent,
% staccato…), texte <texte> (Piano, Solo, Adagio…), nuance <p|f…>, liaison <-1 début|1 fin>,
% lie, cresc/decresc <-1|1>, repere <texte du \mark>, mesure <num>/<den>, tempo <unité> <battements>.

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
     (if (and c (not (string-null? (ly:context-id c)))) (ly:context-id c) "-")))

#(define (evenements-ecrire ctx . valeurs)
   (let ((p (open-file (string-append (ly:parser-output-name) ".evenements.tsv") "a")))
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
      (evenements-ecrire ctx "texte" (ly:event-property ev 'text)))
     ((absolute-dynamic-event p ev)
      (evenements-ecrire ctx "nuance" (ly:event-property ev 'text)))
     ((slur-event p ev)
      (evenements-ecrire ctx "liaison" (ly:event-property ev 'span-direction)))
     ((tie-event p ev)
      (evenements-ecrire ctx "lie"))
     ((crescendo-event p ev)
      (evenements-ecrire ctx "cresc" (ly:event-property ev 'span-direction)))
     ((decrescendo-event p ev)
      (evenements-ecrire ctx "decresc" (ly:event-property ev 'span-direction))))))

#(define (evenements-partition ctx)
   (make-performer
    (listeners
     ((ad-hoc-mark-event p ev)
      (evenements-ecrire ctx "repere" (ly:event-property ev 'text)))
     ((rehearsal-mark-event p ev)
      (evenements-ecrire ctx "repere" (ly:event-property ev 'label)))
     ((time-signature-event p ev)
      (evenements-ecrire ctx "mesure"
                         (ly:event-property ev 'numerator) "/" (ly:event-property ev 'denominator)))
     ((tempo-change-event p ev)
      (evenements-ecrire ctx "tempo"
                         (ly:event-property ev 'tempo-unit) (ly:event-property ev 'metronome-count))))))

\midi {
  \context { \Voice \consists #evenements-voix }
  \context { \Score \consists #evenements-partition }
}

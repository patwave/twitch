-- Lance OBS avec --enable-media-stream (caméra autorisée dans les sources Navigateur).
-- Compilé en « Lancer OBS Face Props.app » par build-mac.sh.
try
	do shell script "pgrep -xq OBS"
	display dialog "OBS est déjà ouvert." & return & return & "Quittez-le complètement (menu OBS → Quitter, ou ⌘Q), puis relancez ce lanceur." buttons {"OK"} default button 1 with title "Lancer OBS Face Props" with icon caution
on error
	try
		do shell script "open -a OBS --args --enable-media-stream"
	on error
		display dialog "OBS est introuvable. Installez OBS Studio depuis obsproject.com, puis relancez ce lanceur." buttons {"OK"} default button 1 with title "Lancer OBS Face Props" with icon stop
	end try
end try

# Serveur de musique sur Oracle (arm64) : Pd sans interface (pd/stream.pd) + le cerveau F# (osc/), dans un seul
# conteneur. Le son de Pd sort par JACK (pilote dummy, pas de carte son) vers ffmpeg, qui l'envoie en RTP au
# relais (relay/, entrée MUSIC_SOURCE). Contexte de construction : la racine du dépôt (docker build -f server/Dockerfile .).

# ── ELSE (Porres), compilé : Ubuntu ne l'empaquette pas, et la version deken n'a pas de binaires Linux arm64 ──
FROM ubuntu:26.04 AS else
RUN apt-get update && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
      git ca-certificates cmake make g++ pkg-config puredata-dev libssl-dev \
    && rm -rf /var/lib/apt/lists/*
# même version que sur le Mac (1.0-0 rc14)
RUN git clone --depth 1 --branch v.1.0-rc14 --recursive --shallow-submodules https://github.com/porres/pd-else.git /src
WORKDIR /src
# Correctif sfizz : une fin de note ne coupe que la note la plus ancienne encore tenue (même correctif que sur le Mac).
COPY server/sfizz-note-off-oldest.patch /tmp/sfizz-note-off-oldest.patch
RUN git apply --check /tmp/sfizz-note-off-oldest.patch && git apply /tmp/sfizz-note-off-oldest.patch && rm /tmp/sfizz-note-off-oldest.patch
# pd.cmake cherche les en-têtes dans <PD_PATH>/src. Le ffmpeg embarqué (play.file~ et voisins) ne se construit
# pas ici et ne sert pas : -k laisse passer ses échecs, la vérification qui suit garde ce dont les patchs ont besoin.
RUN mkdir -p /pd && ln -s /usr/include/pd /pd/src \
    && cmake -BBuild -DPD_PATH=/pd -DCMAKE_BUILD_TYPE=Release \
    && (cmake --build Build -j2 -- -k || true) \
    && for o in else sfz~ sfont~ conv~ midi; do test -f "Build/else/$o.l_arm64" || { echo "ELSE: $o missing"; exit 1; }; done
# Correctif sfont~ (fuite mémoire à chaque 'open') : appliqué après le build complet pour garder le cache de sfizz.
COPY server/sfont-unload-previous.patch /tmp/sfont-unload-previous.patch
RUN git apply --check /tmp/sfont-unload-previous.patch && git apply /tmp/sfont-unload-previous.patch && rm /tmp/sfont-unload-previous.patch \
    && cmake --build Build --target sfont_tilde -j2

# ── cerveau F# : osc/ et la bibliothèque de la banque, publiés autonomes (pas de runtime .NET à installer) ──
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS brain
WORKDIR /src
COPY bank ./bank
COPY osc ./osc
RUN dotnet publish osc/TwitchOsc.fsproj -c Release -r linux-arm64 --self-contained true -o /out

# ── image finale ──
FROM ubuntu:26.04
RUN apt-get update && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
      puredata-core pd-list-abs pd-lua jackd2 jack-example-tools ffmpeg libicu78 ca-certificates \
    && rm -rf /var/lib/apt/lists/*
# le Moog (CA-72) : vstplugin~, et l'écran virtuel sans lequel son interface ne s'ouvre pas ; le plugin lui-même est monté (compose.yaml)
RUN apt-get update && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
      pd-vstplugin xvfb libgl1 libx11-xcb1 libxcb-icccm4 libxcb-dri2-0 libxcursor1 libxkbcommon-x11-0 libxkbcommon0 \
      libxcb-keysyms1 libfontconfig1 libdbus-1-3 \
    && rm -rf /var/lib/apt/lists/*
COPY --from=else /src/Build/else /usr/lib/pd/extra/else
COPY --from=brain /out /srv/brain
# les patchs à la même place relative que sur le Mac : lecteur.pd trouve les soundfonts par
# `declare -path ../../stream-midi/soundfonts`, la banque est montée en /srv/stream-midi
COPY pd /srv/twitch/pd
COPY server/music.sh /usr/local/bin/music.sh
ENV BANK=/srv/stream-midi BANK_VST=false ENGRAVE=false CHAT_ENABLED=false MUSIC_MONITOR=true
EXPOSE 3000
ENTRYPOINT ["/usr/local/bin/music.sh"]

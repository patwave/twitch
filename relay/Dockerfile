# Relais SRT → Twitch avec bascule sur une boucle vidéo.
# Ubuntu 26.04 : premier LTS qui empaquette fallbacksrc (gst-plugins-rs).
FROM ubuntu:26.04
RUN apt-get update && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
      gstreamer1.0-tools gstreamer1.0-plugins-base gstreamer1.0-plugins-good \
      gstreamer1.0-plugins-bad gstreamer1.0-plugins-ugly gstreamer1.0-libav \
      gstreamer1.0-fallbackswitch ca-certificates \
    && rm -rf /var/lib/apt/lists/*
COPY relay.sh /usr/local/bin/relay.sh
EXPOSE 9000/udp
ENTRYPOINT ["/usr/local/bin/relay.sh"]

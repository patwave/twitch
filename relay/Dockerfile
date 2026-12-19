# Relais SRT → Twitch, avec fondu vers une playlist du serveur quand l'entrée tombe.
# Ubuntu 26.04 : premier LTS qui empaquette fallbacksrc (gst-plugins-rs). Le programme (src/main.rs) est
# compilé dans une première étape, avec les en-têtes de la même version de GStreamer.
FROM ubuntu:26.04 AS build
RUN apt-get update && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
      cargo rustc pkg-config libgstreamer1.0-dev libgstreamer-plugins-base1.0-dev ca-certificates \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /src
COPY Cargo.toml Cargo.lock ./
COPY src ./src
RUN cargo build --release --locked

FROM ubuntu:26.04
RUN apt-get update && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
      gstreamer1.0-tools gstreamer1.0-plugins-base gstreamer1.0-plugins-good \
      gstreamer1.0-plugins-bad gstreamer1.0-plugins-ugly gstreamer1.0-libav \
      gstreamer1.0-fallbackswitch ca-certificates \
    && rm -rf /var/lib/apt/lists/*
COPY --from=build /src/target/release/relay /usr/local/bin/relay
COPY relay.sh /usr/local/bin/relay.sh
EXPOSE 9000/udp
ENTRYPOINT ["/usr/local/bin/relay.sh"]

# syntax=docker/dockerfile:1
#
# The game server as one static binary in an empty image (about 4 MB).
#
#   docker build -t lsk-server server
#   docker run --rm -p 7777:7777/udp -p 7778:7778/udp lsk-server
#
# Both ports are UDP: 7777 for desktop clients, 7778 for WebTransport (QUIC).

FROM rust:1-alpine AS build
# musl-dev for the static C runtime; ring (TLS for WebTransport) compiles a little C.
RUN apk add --no-cache musl-dev gcc
WORKDIR /src
COPY Cargo.toml Cargo.lock ./
COPY net net
COPY destruction destruction
COPY plugin plugin
COPY server server
# Workspace members of which only the manifests are read, as they are not built: the Editor tests' library, and the
# record of what the plugins were built from.
COPY testplugin testplugin
COPY record record
RUN --mount=type=cache,target=/usr/local/cargo/registry \
    --mount=type=cache,target=/src/target \
    cargo build --release --locked -p lsk-server \
    && cp target/release/lsk-server /lsk-server

FROM scratch
COPY --from=build /lsk-server /lsk-server
EXPOSE 7777/udp 7778/udp
# Nothing in here needs root.
USER 65534:65534
ENTRYPOINT ["/lsk-server"]

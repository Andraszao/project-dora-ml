# The MDC24 prediction container (pre-registered in PATHWAY.md). Built by tools/mdc24/build.sh from a context holding
# the self-contained dora-bio executable, predict.sh and model/ (the board's weights); never built from the repository
# root. The base is Microsoft's runtime-deps image for self-contained .NET apps, pinned by digest (the multi-platform
# index; build.sh's --platform linux/amd64 picks the platform Grand Challenge runs).
FROM mcr.microsoft.com/dotnet/runtime-deps:8.0@sha256:54c5e25d41d6df433e520750bacfa4eed1f664140cd36b37c189dd6c6df33d79

# image-stack-structured-noise (Hagen, SUPPORT) or image-stack-unstructured-noise (JUMP, W2S).
ARG INPUT_INTERFACE
ENV DORA_INPUT=/input/images/${INPUT_INTERFACE} \
    DOTNET_BUNDLE_EXTRACT_BASE_DIR=/tmp/dotnet-bundle \
    DOTNET_CLI_TELEMETRY_OPTOUT=1

# The image's non-root user (UID 1654 in .NET 8 images); /tmp is a scratch volume on Grand Challenge.
USER app
WORKDIR /opt/dora
COPY --chown=app:app dora-bio predict.sh /opt/dora/
COPY --chown=app:app model /opt/dora/model
ENTRYPOINT ["/opt/dora/predict.sh"]

# syntax=docker/dockerfile:1
#
# A container variant's image (feature 0008 R1; ADR-0021, ADR-0022): the variant's self-contained, single-file
# cogito-supervisor, the one its archive would carry for the platform, run unattended as a non-root user with its data
# folder (its secret store and identity) the volume /data.
#
# Built by the build program, not by hand: `./build.sh image --variant <project>` for this machine, `images-push` for
# linux/amd64 and linux/arm64. Its context is artifacts/image/<variant>/, which the build program fills from the
# variant's publish: <platform>/cogito-supervisor and <platform>/appsettings.json for each platform, and data/, empty.
# Nothing is compiled or run here, so every platform builds on any machine without emulation.
FROM mcr.microsoft.com/dotnet/runtime-deps:10.0-noble-chiseled

ARG TARGETPLATFORM
ARG VERSION
ARG REVISION
ARG SOURCE

LABEL org.opencontainers.image.source=$SOURCE \
      org.opencontainers.image.version=$VERSION \
      org.opencontainers.image.revision=$REVISION

# its settings, the environments it declares among them, are read from its working folder
WORKDIR /app
COPY --chmod=0755 $TARGETPLATFORM/cogito-supervisor ./
COPY --chmod=0644 $TARGETPLATFORM/appsettings.json ./

# a named volume takes the folder's owner from the image on its first mount: the non-root user's (the chiseled images'
# app, 1654)
COPY --chown=1654:1654 data /data
VOLUME /data
USER 1654

# The store's key is released by the platform at each start (cogito2 ADR-0276), so nothing need be provisioned for it;
# a deployment may name another key source. Refused, it stays up and asks again rather than exit, since its runtime
# would start it again whatever its exit code (cogito2 ADR-0333). Its first connection key is Connection__InitialKey,
# read only while it holds none (ADR-0023).
#
# Its log is its standard output, which its runtime collects (ADR-0037); a settings file mounted at /settings is read
# when there is one, after its own and before the environment (ADR-0033).
ENV KeySource=cogito2 \
    OnRefusal=wait \
    Log=console \
    SettingsFile=/settings/appsettings.json

ENTRYPOINT ["/app/cogito-supervisor", "--data", "/data"]

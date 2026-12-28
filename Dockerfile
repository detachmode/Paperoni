FROM --platform=$BUILDPLATFORM node:24-bookworm-slim AS node
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0 AS build
COPY --from=node /usr/local/ /usr/local/
ARG TARGETARCH
ARG VERSION
ARG GIT_SHA
WORKDIR /src

COPY *.props .
COPY *.slnx .
COPY src/ ./src/

RUN dotnet restore src/Paperoni/Paperoni.csproj && \
    dotnet restore src/Paperoni.Worker/Paperoni.Worker.csproj

RUN case "$TARGETARCH" in \
        arm64) RID=linux-arm64 ;; \
        *)     RID=linux-x64 ;; \
    esac && \
    dotnet publish src/Paperoni/Paperoni.csproj \
        -c Release \
        -r "$RID" \
        -o /app \
        --self-contained false \
        -p:Version="${VERSION}" \
        -p:GitSha="${GIT_SHA}" && \
    dotnet publish src/Paperoni.Worker/Paperoni.Worker.csproj \
        -c Release \
        -r "$RID" \
        -o /app \
        --self-contained false \
        -p:Version="${VERSION}" \
        -p:GitSha="${GIT_SHA}"

FROM mcr.microsoft.com/dotnet/aspnet:11.0
RUN apt-get update && apt-get install -y --no-install-recommends poppler-utils \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
ENV DOTNET_gcServer=0 \
    DOTNET_GCConserveMemory=9 \
    MALLOC_ARENA_MAX=2
COPY --from=build /app .
ENTRYPOINT ["./Paperoni"]

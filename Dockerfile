# Declare ARGs for build platform and target architecture for clarity
ARG BUILDPLATFORM

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
EXPOSE 8080

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src

# Copy project files first for layer caching
COPY ["Ticky.Web/Ticky.Web.csproj", "Ticky.Web/"]
COPY ["Ticky.Internal/Ticky.Internal.csproj", "Ticky.Internal/"]
COPY ["Ticky.Base/Ticky.Base.csproj", "Ticky.Base/"]

# Map Docker's TARGETARCH to the arch used in .NET RIDs and restore dependencies
RUN export DOTNET_ARCH=$(case ${TARGETARCH} in \
	"amd64") echo "x64" ;; \
	"arm64") echo "arm64" ;; \
	"arm") echo "arm" ;; \
	*) echo "Unsupported architecture: ${TARGETARCH}"; exit 1 ;; \
	esac) && \
	dotnet restore "Ticky.Web/Ticky.Web.csproj" -r "linux-${DOTNET_ARCH}"

# Copy the rest of the source code
COPY . .

# The version the app shows in its profile menu, taken from the git tag by the workflows: 2.0.0 for a release,
# 2.0.0-5-g2e3240b for a build five commits after it. Declared here, after the restore, so a new version doesn't
# throw away the cached restore layer. Left out, the app shows itself as a dev build.
# APP_RELEASE_TAG is the release's tag as it is on GitHub, given for release images only; APP_REPOSITORY is the
# repository the image is built from (a fork's own). The menu links the version to that release or commit.
ARG APP_VERSION=0.0.0-dev
ARG APP_COMMIT=
ARG APP_RELEASE_TAG=
ARG APP_REPOSITORY=

# Build and publish the application for the target runtime
RUN export DOTNET_ARCH=$(case ${TARGETARCH} in \
	"amd64") echo "x64" ;; \
	"arm64") echo "arm64" ;; \
	"arm") echo "arm" ;; \
	esac) && \
	dotnet publish "Ticky.Web/Ticky.Web.csproj" \
	-c Release \
	-o /app/publish \
	-r "linux-${DOTNET_ARCH}" \
	--no-restore \
	--self-contained false \
	-p:Version="${APP_VERSION}" \
	-p:SourceRevisionId="${APP_COMMIT}" \
	-p:TickyReleaseTag="${APP_RELEASE_TAG}" \
	-p:TickySourceRepository="${APP_REPOSITORY}"

# Final image stage
FROM base AS final
ARG APP_VERSION=0.0.0-dev
ARG APP_COMMIT=
ARG APP_REPOSITORY=https://github.com/dkorecko/Ticky
LABEL org.opencontainers.image.version="${APP_VERSION}" \
	org.opencontainers.image.revision="${APP_COMMIT}" \
	org.opencontainers.image.source="${APP_REPOSITORY}"
WORKDIR /app
COPY --from=build /app/publish .
# Ticky runs behind a reverse proxy that terminates HTTPS, so honour its X-Forwarded-Proto / X-Forwarded-For
# headers. Without this the app only ever sees plain HTTP and never marks the sign-in cookie as Secure.
# Switch it off with ASPNETCORE_FORWARDEDHEADERS_ENABLED=false (see the README).
ENV ASPNETCORE_FORWARDEDHEADERS_ENABLED=true
# Run as the image's unprivileged "app" user (UID 1654), not root. Uploads are kept in /app/data/uploads, which the
# user owns, so a named volume mounted there starts out writable. A folder mounted from the host must belong to 1654.
RUN mkdir -p /app/data/uploads && chown -R $APP_UID:$APP_UID /app/data
USER $APP_UID
ENTRYPOINT ["dotnet", "Ticky.Web.dll"]
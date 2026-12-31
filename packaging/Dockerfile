# The panel with everything a game server needs, so that it can also install and run servers in this container.
#   docker build -f packaging/Dockerfile -t boxkeeper .
#
# For updates from the browser, add the project whose releases it should use: --build-arg GITHUB_REPOSITORY=someone/boxkeeper
FROM --platform=$BUILDPLATFORM node:24-slim AS web
WORKDIR /src/panel/web
COPY panel/web/package.json panel/web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY panel/web ./
COPY languages /src/languages
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY VERSION LICENSE THIRD-PARTY-NOTICES.md ./
COPY packaging/boxkeeper.ico packaging/
COPY addon addon
COPY languages languages
COPY panel/Directory.Build.props panel/
COPY panel/src panel/src
COPY --from=web /src/panel/src/Boxkeeper.Panel/wwwroot panel/src/Boxkeeper.Panel/wwwroot
ARG GITHUB_REPOSITORY=
RUN dotnet publish panel/src/Boxkeeper.Panel -c Release --nologo -v q -o /app -p:DebugType=embedded -p:UseAppHost=false \
	&& cp LICENSE THIRD-PARTY-NOTICES.md /app/

FROM mcr.microsoft.com/dotnet/aspnet:10.0
# lib32gcc-s1 is for SteamCMD, a 32-bit program. libfontconfig1 is for the game server. tini passes on the signal to stop.
RUN apt-get update && apt-get install -y --no-install-recommends lib32gcc-s1 libfontconfig1 tini tzdata && rm -rf /var/lib/apt/lists/* \
	&& { userdel -r ubuntu 2>/dev/null || true; } && useradd --uid 1000 --home-dir /data --no-create-home boxkeeper && install -d -o boxkeeper -g boxkeeper -m 700 /data
COPY --from=build /app /app
USER boxkeeper
ENV HOME=/data ASPNETCORE_HTTP_PORTS= DOTNET_NOLOGO=1 \
	BOXKEEPER_Url=http://0.0.0.0:40125 BOXKEEPER_PublicUrl=http://localhost:40125 BOXKEEPER_OpenBrowser=false BOXKEEPER_Data=/data/panel
VOLUME /data
EXPOSE 40125/tcp
STOPSIGNAL SIGTERM
ENTRYPOINT ["tini", "--", "dotnet", "/app/Boxkeeper.Panel.dll"]

ARG NODE_IMAGE=node:20-bookworm-slim
ARG DOTNET_SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:6.0
ARG DOTNET_RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:6.0

FROM ${NODE_IMAGE} AS frontend-build
WORKDIR /src/app
COPY app/package.json app/pnpm-lock.yaml ./
RUN npx --yes pnpm@10.15.0 install --frozen-lockfile
COPY app/ ./
RUN npm run build

FROM ${DOTNET_SDK_IMAGE} AS publish
WORKDIR /src
COPY dy.net.csproj dy.net.sln ./
COPY lib/ ./lib/
RUN dotnet restore dy.net.csproj --disable-parallel
COPY . ./
COPY --from=frontend-build /src/app/dist/ ./app/dist/
RUN dotnet publish dy.net.csproj -c Release --no-restore \
    -p:DebugType=None -p:DebugSymbols=false -o /out /maxcpucount:1

FROM ${DOTNET_RUNTIME_IMAGE}
RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates curl ffmpeg intel-media-va-driver mesa-va-drivers vainfo unzip fontconfig \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY fonts.zip /tmp/dysync-fonts.zip
RUN unzip -oq /tmp/dysync-fonts.zip -d /usr/local/share/fonts/dysync && fc-cache -f && rm /tmp/dysync-fonts.zip
COPY --from=publish /out/ ./
ENV ASPNETCORE_URLS=http://0.0.0.0:10101 \
    DYSYNC_LISTEN_URL=http://0.0.0.0:10101 \
    TZ=Asia/Shanghai
VOLUME ["/data"]
EXPOSE 10101
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
  CMD curl -fsS http://127.0.0.1:10101/ >/dev/null || exit 1
ENTRYPOINT ["dotnet", "dy.net.dll", "/data"]

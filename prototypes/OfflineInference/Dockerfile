FROM mcr.microsoft.com/dotnet/sdk:10.0.405-noble@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS build
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
WORKDIR /src
COPY OfflineInference/ OfflineInference/
COPY Desktop/ Desktop/
RUN dotnet restore OfflineInference/OfflineInference.csproj --configfile OfflineInference/NuGet.Config --packages /packages --locked-mode -r linux-x64 \
    && dotnet publish OfflineInference/OfflineInference.csproj --no-restore -c Release -r linux-x64 --self-contained false -o /out

FROM mcr.microsoft.com/dotnet/runtime:10.0.16-noble@sha256:5248d1fe87c7a74753b99db96a1509850cd22329285e614a2b58a21956ab785d
WORKDIR /app
# Foundry's Linux native library needs libatomic, which the runtime image omits.
COPY --from=build /usr/lib/x86_64-linux-gnu/libatomic.so.1.2.0 /usr/lib/x86_64-linux-gnu/libatomic.so.1
COPY --from=build /out/ /app/
COPY model/ /model/
RUN mkdir /state && chown 1654:1654 /state && chmod 0700 /state
ENV HOME=/state TMPDIR=/state/tmp XDG_CACHE_HOME=/state/cache XDG_CONFIG_HOME=/state/config \
    DOTNET_EnableDiagnostics=0 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 \
    ORSETTO_OFFLINE_PROOF=1
USER 1654:1654
ENTRYPOINT ["dotnet", "/app/OfflineInference.dll"]

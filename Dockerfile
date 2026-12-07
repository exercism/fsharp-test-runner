FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
# The native compiler build needs a C toolchain to link.
RUN apk add --no-cache clang build-base zlib-dev
WORKDIR /src
COPY src/Runner/Runner.fsproj src/Runner/
COPY src/Fsc/Fsc.fsproj src/Fsc/
RUN dotnet restore src/Runner/Runner.fsproj && dotnet restore src/Fsc/Fsc.fsproj
COPY src/ src/
COPY scripts/make-refs.fsx scripts/
RUN dotnet publish src/Runner/Runner.fsproj -c Release --no-restore -o /out/app
# This step needs about 6 GB of memory (RAM and swap together).
RUN dotnet publish src/Fsc/Fsc.fsproj -c Release --no-restore -o /out/fsc \
    && cp /out/fsc/fsc-aot /out/app/
# Solutions compile against the reference assemblies of .NET, which describe its API and hold no code.
RUN dotnet fsi scripts/make-refs.fsx /usr/share/dotnet/packs/Microsoft.NETCore.App.Ref/*/ref/net10.0 /out/app \
    && rm /out/app/ref-words-reasons.txt

FROM mcr.microsoft.com/dotnet/runtime-deps:10.0-alpine
# Solutions use cultures (en-US dates, nl-NL currency), so the runner needs the full ICU data.
RUN apk add --no-cache icu-libs icu-data-full
# The base image turns cultures off, so this turns them back on.
ENV DOTNET_EnableDiagnostics=0 DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false
WORKDIR /opt/test-runner
COPY --from=build /out/app app/
COPY bin/run.sh bin/run.sh
ENTRYPOINT ["/opt/test-runner/bin/run.sh"]

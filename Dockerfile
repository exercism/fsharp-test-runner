FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0.401-alpine3.23 AS build
ARG TARGETARCH

WORKDIR /tmp

# Pre-install packages for offline usage
RUN dotnet new console
RUN dotnet add package Microsoft.NET.Test.Sdk --version 16.8.3
RUN dotnet add package Microsoft.NET.Test.Sdk --version 18.3.0
RUN dotnet add package xunit --version 2.4.1
RUN dotnet add package xunit.v3 --version 3.2.2
RUN dotnet add package xunit.runner.visualstudio --version 2.4.3
RUN dotnet add package xunit.runner.visualstudio --version 3.1.5
RUN dotnet add package FsUnit --version 4.0.4
RUN dotnet add package FsUnit.xUnit --version 4.0.4
RUN dotnet add package FsUnit.xUnit --version 7.1.1
RUN dotnet add package Exercism.Tests --version 0.1.0-alpha
RUN dotnet add package Exercism.Tests --version 0.1.0-beta1
RUN dotnet add package Exercism.Tests.xunit.v3 --version 0.1.0-beta1
RUN dotnet add package Aether --version 8.3.1
RUN dotnet add package BenchmarkDotNet --version 0.12.1
RUN dotnet add package FakeItEasy --version 6.2.1
RUN dotnet add package FsCheck --version 2.14.3
RUN dotnet add package FsCheck --version 3.3.2
RUN dotnet add package FsCheck.Xunit --version 2.14.3
RUN dotnet add package FsCheck.Xunit.v3 --version 3.3.2
RUN dotnet add package FSharp.Core --version 9.0.201
RUN dotnet add package FSharp.Core --version 10.0.103
RUN dotnet add package FParsec --version 1.1.1
RUN dotnet add package FsToolkit.ErrorHandling --version 4.15.2

# Student projects reference the FSharp.Core version bundled with the SDK
# without naming it. If that version is missing from the package cache, each
# run will restore it from the SDK's library-packs folder and verify its
# signature. With no network, the revocation checks in that verification wait
# about 40 s on failed DNS lookups, so every run times out. Restoring an F#
# project here caches the bundled version, so runs find it already installed.
RUN dotnet new console -lang "F#" -o /tmp/fsharp-core && dotnet restore /tmp/fsharp-core

# Build the F# compiler into a native program, which the runner's fast path uses in place of the
# SDK's fsc.dll. The native build links with clang, and needs about 6 GB of memory.
RUN apk add --no-cache clang build-base zlib-dev
WORKDIR /compiler
COPY src/Exercism.TestRunner.FSharp.Compiler/ ./
RUN dotnet fsi rd.fsx > rd.xml && dotnet publish --arch $TARGETARCH --output /opt/fsc-native

WORKDIR /app

# Copy fsproj and restore as distinct layers.
COPY src/Exercism.TestRunner.FSharp/Exercism.TestRunner.FSharp.fsproj ./
RUN dotnet restore --arch $TARGETARCH

# Copy everything else and build
COPY src/Exercism.TestRunner.FSharp/ ./
RUN dotnet publish --arch $TARGETARCH --output /opt/test-runner --no-restore

# ReadyToRun needs the runtime packs and the ReadyToRun compiler, and the native
# compiler needs the NativeAOT compiler and the F# compiler library. Only the builds
# use them. Removing them keeps them out of the runtime image. The ReadyToRun compiler
# moves to /opt/crossgen2, where the step that builds the shapes mounts it.
RUN mv /root/.nuget/packages/microsoft.netcore.app.crossgen2.* /opt/crossgen2 && \
    rm -rf /root/.nuget/packages/microsoft.netcore.app.runtime.* \
    /root/.nuget/packages/microsoft.aspnetcore.app.runtime.* \
    /root/.nuget/packages/microsoft.dotnet.ilcompiler \
    /root/.nuget/packages/runtime.*.microsoft.dotnet.ilcompiler \
    /root/.nuget/packages/fsharp.compiler.service

# Build runtime image
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0.401-alpine3.23 AS runtime

ENV DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false
ENV DOTNET_ROLL_FORWARD=Major
ENV DOTNET_NOLOGO=true
ENV DOTNET_CLI_TELEMETRY_OPTOUT=true

WORKDIR /opt/test-runner

COPY --from=build /root/.nuget/packages/ /root/.nuget/packages/
COPY --from=build /opt/test-runner/ .
COPY bin/run.sh bin/run.sh
COPY --from=build /opt/fsc-native/fsc-native bin/fsc-native

# Build a template project for each known project shape, for the runner's fast path.
# The shapes, the build script and the ReadyToRun compiler are mounted for this step only, so
# that the image keeps just what the fast path needs from each build.
RUN --mount=type=bind,source=shapes,target=/tmp/shapes \
    --mount=type=bind,source=bin/build-shapes.sh,target=/tmp/build-shapes.sh \
    --mount=type=bind,from=build,source=/opt/crossgen2,target=/tmp/crossgen2 \
    cp -R /tmp/shapes shapes && sh /tmp/build-shapes.sh

ENTRYPOINT ["sh", "/opt/test-runner/bin/run.sh"]

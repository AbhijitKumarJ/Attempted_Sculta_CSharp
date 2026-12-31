FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
RUN apk add --no-cache clang build-base zlib-dev
WORKDIR /src
COPY Sculta.slnx Directory.Build.props Directory.Packages.props ./
COPY grammar ./grammar
COPY src ./src

RUN dotnet publish src/Sculta.Server/Sculta.Server.csproj -c Release -r linux-musl-x64 -o /out/server \
 && dotnet publish src/Sculta.Cli/Sculta.Cli.csproj -c Release -r linux-musl-x64 -o /out/cli

FROM mcr.microsoft.com/dotnet/runtime-deps:10.0-alpine-chiseled
WORKDIR /app
COPY --from=build /out/server/sculta-server /app/sculta-server
COPY --from=build /out/cli/sculta /app/sculta
ENV SCULTA_BIND=0.0.0.0:8080
EXPOSE 8080
ENTRYPOINT ["/app/sculta-server"]


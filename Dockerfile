# docker build -t imap-smtp-mcp .
# Published images: ghcr.io/marcolew/imap-smtp-mcp-server (linux/amd64, linux/arm64)
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src
COPY src/ImapSmtpMcp/ImapSmtpMcp.csproj src/ImapSmtpMcp/
RUN dotnet restore src/ImapSmtpMcp/ImapSmtpMcp.csproj -a $TARGETARCH
COPY src/ src/
RUN dotnet publish src/ImapSmtpMcp/ImapSmtpMcp.csproj -c Release -a $TARGETARCH -o /app/publish --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
# The SQLite database and the generated token certificates live here: mount a volume.
RUN mkdir -p /data && chown app:app /data
VOLUME /data
ENV ASPNETCORE_URLS=http://+:8080 \
    Storage__DataDirectory=/data
EXPOSE 8080
COPY --from=build /app/publish .
USER app
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s CMD ["dotnet", "ImapSmtpMcp.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "ImapSmtpMcp.dll"]

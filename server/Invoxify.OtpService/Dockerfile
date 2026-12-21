# The Invoxify email service as a Linux container (for Render and similar hosts).
# Build from the repository root:  docker build -f server/Invoxify.OtpService/Dockerfile .
# No secrets are in the image: the host supplies them as environment variables.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# Only what the service needs; global.json is left out so the image's own .NET 10 SDK is used.
COPY Directory.Build.props nuget.config ./
COPY server/Invoxify.OtpService/ server/Invoxify.OtpService/
RUN dotnet publish server/Invoxify.OtpService -c Release -o /app -p:DebugType=none

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
# Render sends traffic to port 10000. The database is short-lived data, so a temporary folder is enough.
ENV ASPNETCORE_HTTP_PORTS=10000 \
    Storage__Database=/tmp/invoxify-otp/otp.db
EXPOSE 10000
USER $APP_UID
ENTRYPOINT ["dotnet", "Invoxify.OtpService.dll"]

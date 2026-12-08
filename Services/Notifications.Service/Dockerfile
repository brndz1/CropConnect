# Build from the repository root, since the service references CropConnect.ServiceDefaults
# and compiles the Auth and Farms contracts as a client:
#   docker build -f Services/Notifications.Service/Dockerfile -t cropconnect/notifications-service .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first, so the packages layer is reused while only the code changes.
COPY CropConnect.ServiceDefaults/CropConnect.ServiceDefaults.csproj CropConnect.ServiceDefaults/
COPY Services/Notifications.Service/Notifications.Service.csproj Services/Notifications.Service/
RUN dotnet restore Services/Notifications.Service/Notifications.Service.csproj

COPY CropConnect.ServiceDefaults/ CropConnect.ServiceDefaults/
COPY Services/Auth.Service/Protos/auth.proto Services/Auth.Service/Protos/
COPY Services/Farms.Service/Protos/farms.proto Services/Farms.Service/Protos/
COPY Services/Notifications.Service/ Services/Notifications.Service/
RUN dotnet publish Services/Notifications.Service/Notifications.Service.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# Npgsql probes for Kerberos (GSSAPI) on every connection and logs an error when the library is missing;
# curl runs the health check.
RUN apt-get update \
    && apt-get install -y --no-install-recommends libgssapi-krb5-2 curl \
    && rm -rf /var/lib/apt/lists/*

# gRPC over plain HTTP/2 (h2c), as configured in appsettings.json; TLS ends at the gateway.
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

COPY --from=build /app/publish .
USER $APP_UID

# Kestrel only speaks HTTP/2 here, so curl must use it from the first byte.
HEALTHCHECK --interval=10s --timeout=3s --start-period=20s --retries=3 \
    CMD curl -fsS --http2-prior-knowledge http://localhost:8080/health/ready || exit 1
ENTRYPOINT ["dotnet", "Notifications.Service.dll"]

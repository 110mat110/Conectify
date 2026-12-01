
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
EXPOSE 80
EXPOSE 443
EXPOSE 5000

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY ["Conectify/Conectify.Server.csproj", "Conectify/"]
COPY ["Conectify.Database/Conectify.Database.csproj", "Conectify.Database/"]
COPY ["Conectify.Shared.Library/Conectify.Shared.Library.csproj", "Conectify.Shared.Library/"]
COPY ["Conectify.Shared.Maps/Conectify.Shared.Maps.csproj", "Conectify.Conectify.Shared.Maps/"]
COPY ["Conectify.Shared.Services/Conectify.Shared.Services.csproj", "Conectify.Conectify.Shared.Services/"]
RUN dotnet restore "Conectify/Conectify.Server.csproj"
COPY . .
WORKDIR "/src/Conectify"
RUN dotnet build "Conectify.Server.csproj" -c Release -o /app/build

FROM build AS publish
RUN dotnet publish "Conectify.Server.csproj" -c Release -o /app/publish

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .

# Health check configuration
# Probed with bash alone: curl is not in the image, and installing it made every build depend on the Ubuntu archive.
HEALTHCHECK --interval=30s --timeout=10s --start-period=40s --retries=3 \
    CMD bash -c 'for port in 80; do (printf "GET /health HTTP/1.0\r\nHost: localhost\r\n\r\n" >&3 && read -r -t 5 status <&3 && [[ $status == HTTP/1.?\ [23]* ]]) 2>/dev/null 3<>/dev/tcp/127.0.0.1/$port && exit 0; done; exit 1'
ENTRYPOINT ["dotnet", "Conectify.Server.dll"]
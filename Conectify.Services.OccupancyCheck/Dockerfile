#See https://aka.ms/customizecontainer to learn how to customize your debug container and how Visual Studio uses this Dockerfile to build your images for faster debugging.

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
EXPOSE 80

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY ["Conectify.Services.TPLinkScraper/Conectify.Services.TPLinkScraper.csproj", "Conectify.Services.TPLinkScraper/"]
RUN dotnet restore "Conectify.Services.TPLinkScraper/Conectify.Services.TPLinkScraper.csproj"
COPY . .
WORKDIR "/src/Conectify.Services.TPLinkScraper"
RUN dotnet build "Conectify.Services.TPLinkScraper.csproj" -c Release -o /app/build

FROM build AS publish
RUN dotnet publish "Conectify.Services.TPLinkScraper.csproj" -c Release -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
# Probed with bash alone: curl is not in the image, and installing it made every build depend on the Ubuntu archive.
HEALTHCHECK --interval=30s --timeout=10s --start-period=40s --retries=3 \
    CMD bash -c 'for port in 80 8080; do (printf "GET /health HTTP/1.0\r\nHost: localhost\r\n\r\n" >&3 && read -r -t 5 status <&3 && [[ $status == HTTP/1.?\ [23]* ]]) 2>/dev/null 3<>/dev/tcp/127.0.0.1/$port && exit 0; done; exit 1'

ENTRYPOINT ["dotnet", "Conectify.Services.TPLinkScraper.dll"]
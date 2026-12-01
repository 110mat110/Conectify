FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
EXPOSE 8080
EXPOSE 8081

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY ["Services/Conectify.Services.Android/Conectify.Services.Android.csproj", "Services/Conectify.Services.Android/"]
RUN dotnet restore "Services/Conectify.Services.Android/Conectify.Services.Android.csproj"
COPY . .
WORKDIR "/src/Services/Conectify.Services.Android"
RUN dotnet build "Conectify.Services.Android.csproj" -c Release -o /app/build

FROM build AS publish
RUN dotnet publish "Conectify.Services.Android.csproj" -c Release -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
# Probed with bash alone: curl is not in the image, and installing it made every build depend on the Ubuntu archive.
HEALTHCHECK --interval=30s --timeout=10s --start-period=40s --retries=3 \
    CMD bash -c 'for port in 80 8080; do (printf "GET /health HTTP/1.0\r\nHost: localhost\r\n\r\n" >&3 && read -r -t 5 status <&3 && [[ $status == HTTP/1.?\ [23]* ]]) 2>/dev/null 3<>/dev/tcp/127.0.0.1/$port && exit 0; done; exit 1'

ENTRYPOINT ["dotnet", "Conectify.Services.Android.dll"]

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build

WORKDIR /src

COPY QuickSave.csproj .

RUN dotnet restore

COPY . .

RUN dotnet publish -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0

RUN apt-get update \
 && apt-get install -y --no-install-recommends ffmpeg nodejs curl ca-certificates \
 && curl -fL https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp_linux -o /usr/local/bin/yt-dlp \
 && chmod a+rx /usr/local/bin/yt-dlp \
 && rm -rf /var/lib/apt/lists/*

ENV XDG_CACHE_HOME=/tmp/.cache

WORKDIR /app

COPY --from=build /app .

USER app

CMD ["sh", "-c", "ASPNETCORE_URLS=http://0.0.0.0:${PORT:-8080} dotnet QuickSave.dll"]
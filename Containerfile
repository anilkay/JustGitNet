FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/JustGitNet/JustGitNet.csproj src/JustGitNet/
RUN dotnet restore src/JustGitNet/JustGitNet.csproj
COPY src/ src/
RUN dotnet publish src/JustGitNet/JustGitNet.csproj -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:11.0-alpine
RUN apk add --no-cache git \
    && mkdir /data \
    && chown app:app /data \
    && ln -s /app/JustGitNet /usr/local/bin/JustGitNet
COPY --from=build /app /app

# appsettings.json and wwwroot are looked up here, also by "exec ... JustGitNet admin".
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    JustGitNet__DataPath=/data
USER app
EXPOSE 8080
VOLUME /data
ENTRYPOINT ["JustGitNet"]

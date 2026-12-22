# Base images are pinned by digest; Dependabot (docker) proposes the updates.

# -------- Build stage --------
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:75e4e163eab3277548a21815b44d3ac4aef3ecfd86150ab7543ba9074555dc2e AS build
WORKDIR /app

# Copy csproj and restore
COPY *.csproj ./
RUN dotnet restore splitzy-dotnet.csproj

# Copy everything else and publish
COPY . .
RUN dotnet publish splitzy-dotnet.csproj -c Release --no-restore -o out

# -------- Runtime stage --------
FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:48d998547a4ababd526e52f9d11420393ca8671648025978813ec7f46feae8b4
WORKDIR /app

COPY --from=build /app/out .

EXPOSE 8080

# Non-root (UID 1654, set by the base image). Mounted settings and credentials must be readable by it.
USER $APP_UID

# No HEALTHCHECK: the image has no curl/wget; Kubernetes and deploy.sh probe /health instead
ENTRYPOINT ["dotnet", "splitzy-dotnet.dll"]

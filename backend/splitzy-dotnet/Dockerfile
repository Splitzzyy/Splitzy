# Base images are pinned by digest; Dependabot (docker) proposes the updates.

# -------- Build stage --------
FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:d50f6bd1a60bcc7a16eb0ea542e5663a7ddba5308a35f106c53e5c4465873831 AS build
WORKDIR /app

# Copy csproj and restore
COPY *.csproj ./
RUN dotnet restore splitzy-dotnet.csproj

# Copy everything else and publish
COPY . .
RUN dotnet publish splitzy-dotnet.csproj -c Release --no-restore -o out

# -------- Runtime stage --------
FROM mcr.microsoft.com/dotnet/aspnet:11.0@sha256:7307feb1b08419ff3d001b9f0280fbc090f5ec31f8de3caddac5b460e9e284a9
WORKDIR /app

COPY --from=build /app/out .

EXPOSE 8080

# Non-root (UID 1654, set by the base image). Mounted settings and credentials must be readable by it.
USER $APP_UID

# No HEALTHCHECK: the image has no curl/wget; Kubernetes and deploy.sh probe /health instead
ENTRYPOINT ["dotnet", "splitzy-dotnet.dll"]

# Build stage
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Copy project files first for better layer caching
COPY SDFProject.sln ./
COPY SDFProject.csproj ./

# Restore
RUN dotnet restore ./SDFProject.csproj

# Copy everything else and publish
COPY . ./
RUN dotnet publish ./SDFProject.csproj -c Release -o /app/publish /p:UseAppHost=false

# Runtime stage
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish ./

# Railway provides PORT; default to 8080 locally
ENV ASPNETCORE_URLS=http://0.0.0.0:${PORT:-8080}
EXPOSE 8080

ENTRYPOINT ["dotnet", "SDFProject.dll"]

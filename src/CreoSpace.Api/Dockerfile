# Build from the repository root:  docker build -f src/CreoSpace.Api/Dockerfile -t creospace-api .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/CreoSpace.Domain/CreoSpace.Domain.csproj src/CreoSpace.Domain/
COPY src/CreoSpace.Data/CreoSpace.Data.csproj src/CreoSpace.Data/
COPY src/CreoSpace.Application/CreoSpace.Application.csproj src/CreoSpace.Application/
COPY src/CreoSpace.Api/CreoSpace.Api.csproj src/CreoSpace.Api/
RUN dotnet restore src/CreoSpace.Api/CreoSpace.Api.csproj
COPY src/CreoSpace.Domain/ src/CreoSpace.Domain/
COPY src/CreoSpace.Data/ src/CreoSpace.Data/
COPY src/CreoSpace.Application/ src/CreoSpace.Application/
COPY src/CreoSpace.Api/ src/CreoSpace.Api/
RUN dotnet publish src/CreoSpace.Api/CreoSpace.Api.csproj -c Release -o /app --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
RUN mkdir -p /data/files /data/keys /data/updates && chown -R app:app /data
COPY --from=build /app .
USER app
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    Storage__RootPath=/data/files \
    DOTNET_gcServer=0
EXPOSE 8080
ENTRYPOINT ["dotnet", "CreoSpace.Api.dll"]

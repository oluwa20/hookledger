# Build from the repo root: docker build -f src/HookLedger.Api/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props .editorconfig ./
COPY src/HookLedger.Domain/HookLedger.Domain.csproj src/HookLedger.Domain/
COPY src/HookLedger.Data/HookLedger.Data.csproj src/HookLedger.Data/
COPY src/HookLedger.Api/HookLedger.Api.csproj src/HookLedger.Api/
RUN dotnet restore src/HookLedger.Api/HookLedger.Api.csproj
COPY src/ src/
RUN dotnet publish src/HookLedger.Api/HookLedger.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS final
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "HookLedger.Api.dll"]

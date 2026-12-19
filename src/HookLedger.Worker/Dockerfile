# Build from the repo root: docker build -f src/HookLedger.Worker/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props .editorconfig ./
COPY src/HookLedger.Domain/HookLedger.Domain.csproj src/HookLedger.Domain/
COPY src/HookLedger.Data/HookLedger.Data.csproj src/HookLedger.Data/
COPY src/HookLedger.Worker/HookLedger.Worker.csproj src/HookLedger.Worker/
RUN dotnet restore src/HookLedger.Worker/HookLedger.Worker.csproj
COPY src/ src/
RUN dotnet publish src/HookLedger.Worker/HookLedger.Worker.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/runtime:11.0 AS final
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
ENTRYPOINT ["dotnet", "HookLedger.Worker.dll"]

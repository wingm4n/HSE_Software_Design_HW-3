FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY Directory.Build.props ./
COPY src/VyshBuild.Contracts/*.csproj src/VyshBuild.Contracts/
COPY src/VyshBuild.AnalysisService/*.csproj src/VyshBuild.AnalysisService/
RUN dotnet restore src/VyshBuild.AnalysisService
COPY src/ src/
RUN dotnet publish src/VyshBuild.AnalysisService -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "VyshBuild.AnalysisService.dll"]

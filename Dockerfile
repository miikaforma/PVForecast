FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY PVForecast/PVForecast.csproj PVForecast/
RUN dotnet restore PVForecast
COPY PVForecast/ PVForecast/
RUN dotnet publish PVForecast --no-restore -c Release -o /app /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "PVForecast.dll"]

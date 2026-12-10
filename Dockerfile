
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build

WORKDIR /src

COPY ["EleicoesCaat/EleicoesCaat.csproj", "EleicoesCaat/"]

RUN dotnet restore "EleicoesCaat/EleicoesCaat.csproj"

COPY . .

WORKDIR /src/EleicoesCaat

RUN dotnet publish "EleicoesCaat.csproj" -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final

WORKDIR /app

COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://+:10000

EXPOSE 10000

ENTRYPOINT ["dotnet", "EleicoesCaat.dll"]

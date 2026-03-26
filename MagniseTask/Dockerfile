FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

COPY MagniseTask/MagniseTask.csproj MagniseTask/
RUN dotnet restore MagniseTask/MagniseTask.csproj

COPY . .
RUN dotnet publish MagniseTask/MagniseTask.csproj -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:9.0
WORKDIR /app
COPY --from=build /app/publish .
EXPOSE 8080
ENTRYPOINT ["dotnet", "MagniseTask.dll"]


FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Unbreakable.csproj packages.lock.json* ./
RUN --mount=type=secret,id=build_resolv,target=/etc/resolv.conf dotnet restore --locked-mode
COPY . ./
RUN dotnet publish Unbreakable.csproj -c Release -o /out --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out ./
EXPOSE 8080
ENTRYPOINT ["dotnet", "Unbreakable.dll"]

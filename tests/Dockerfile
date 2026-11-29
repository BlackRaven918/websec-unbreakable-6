FROM mcr.microsoft.com/dotnet/sdk:10.0
WORKDIR /src
COPY app/Unbreakable.csproj app/packages.lock.json app/
COPY tests/Auth.Tests/Auth.Tests.csproj tests/Auth.Tests/
RUN --mount=type=secret,id=build_resolv,target=/etc/resolv.conf dotnet restore tests/Auth.Tests/Auth.Tests.csproj
COPY app/ app/
COPY tests/Auth.Tests/ tests/Auth.Tests/
RUN dotnet test tests/Auth.Tests/Auth.Tests.csproj --no-restore --configuration Release

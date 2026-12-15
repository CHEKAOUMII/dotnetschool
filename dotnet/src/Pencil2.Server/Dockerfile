FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
WORKDIR /src

COPY Directory.Build.props Directory.Packages.props global.json .editorconfig ./
COPY src/Pencil2.Contracts/Pencil2.Contracts.csproj src/Pencil2.Contracts/
COPY src/Pencil2.Domain/Pencil2.Domain.csproj src/Pencil2.Domain/
COPY src/Pencil2.Application/Pencil2.Application.csproj src/Pencil2.Application/
COPY src/Pencil2.Infrastructure/Pencil2.Infrastructure.csproj src/Pencil2.Infrastructure/
COPY src/Pencil2.Infrastructure.PostgreSql/Pencil2.Infrastructure.PostgreSql.csproj src/Pencil2.Infrastructure.PostgreSql/
COPY src/Pencil2.Server/Pencil2.Server.csproj src/Pencil2.Server/

RUN dotnet restore src/Pencil2.Server/Pencil2.Server.csproj

COPY src/Pencil2.Contracts/ src/Pencil2.Contracts/
COPY src/Pencil2.Domain/ src/Pencil2.Domain/
COPY src/Pencil2.Application/ src/Pencil2.Application/
COPY src/Pencil2.Infrastructure/ src/Pencil2.Infrastructure/
COPY src/Pencil2.Infrastructure.PostgreSql/ src/Pencil2.Infrastructure.PostgreSql/
COPY src/Pencil2.Server/ src/Pencil2.Server/
COPY src/Pencil2.UI/Fonts/ src/Pencil2.UI/Fonts/

RUN rm -rf src/*/bin src/*/obj \
    && dotnet publish src/Pencil2.Server/Pencil2.Server.csproj -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine AS runtime
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_EnableDiagnostics=0

COPY --from=build /app/publish ./
RUN mkdir -p /var/lib/pencil2/multischool \
    && chown app:app /var/lib/pencil2/multischool \
    && chmod 0700 /var/lib/pencil2/multischool

USER app

EXPOSE 8080

HEALTHCHECK --interval=30s --timeout=5s --start-period=10s --retries=3 \
    CMD wget -qO- http://127.0.0.1:8080/healthz > /dev/null || exit 1

ENTRYPOINT ["dotnet", "Pencil2.Server.dll"]

# Imagem da API. Configuração por variáveis de ambiente (veja o README):
# ConnectionStrings__Default, Encryption__Key, Encryption__HmacKey, Cors__AllowedOrigins__0,
# ForwardedHeaders__KnownProxies__0, Database__MigrateOnStartup.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restaura antes de copiar o código: muda menos e aproveita o cache das camadas.
COPY src/telemed.Api/telemed.Api.csproj src/telemed.Api/
COPY src/telemed.Application/telemed.Application.csproj src/telemed.Application/
COPY src/telemed.Domain/telemed.Domain.csproj src/telemed.Domain/
COPY src/telemed.Infrastructure/telemed.Infrastructure.csproj src/telemed.Infrastructure/
RUN dotnet restore src/telemed.Api/telemed.Api.csproj

COPY src/ src/
RUN dotnet publish src/telemed.Api/telemed.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app .

# Usuário sem privilégios que a imagem oficial já traz.
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "telemed.Api.dll"]

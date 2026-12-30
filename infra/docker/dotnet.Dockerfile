# Um Dockerfile para os quatro serviços: PROJECT diz qual. Compila na própria arquitetura da VM (arm64).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG PROJECT
WORKDIR /src
COPY global.json nuget.config ./
COPY src/ src/
RUN dotnet publish "src/$PROJECT/$PROJECT.csproj" -c Release -o /app /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
ARG PROJECT
ENV APP_DLL=$PROJECT.dll
WORKDIR /app
# Pasta das chaves de sessão do gateway: o volume nasce com o dono certo.
RUN mkdir /keys && chown $APP_UID /keys
COPY --from=build /app .
USER $APP_UID
ENTRYPOINT ["sh", "-c", "exec dotnet \"$APP_DLL\""]

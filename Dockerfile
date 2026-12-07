FROM node:22-bookworm-slim AS web-build
WORKDIR /src

COPY ["package.json", "package-lock.json", "./"]
RUN npm ci

COPY vite.config.js ./
COPY scripts ./scripts
COPY wwwroot/app.js ./wwwroot/app.js
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

COPY ["Chatbot.csproj", "./"]
RUN dotnet restore "Chatbot.csproj"

COPY . .
COPY --from=web-build /src/wwwroot/dist ./wwwroot/dist
COPY --from=web-build /src/wwwroot/models ./wwwroot/models
COPY --from=web-build /src/wwwroot/wasm ./wwwroot/wasm
RUN dotnet publish "Chatbot.csproj" -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID

ENTRYPOINT ["dotnet", "Chatbot.dll"]

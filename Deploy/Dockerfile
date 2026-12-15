FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY API/SaberChat.API.csproj API/*.cs API/LICENSE API/
COPY Shared/Protocol.cs Shared/RoomProtocol.cs Shared/NoticeProtocol.cs Shared/SpaceProtocol.cs Shared/ContentProtocol.cs Shared/
COPY Server/SaberChat.Server.csproj Server/*.cs Server/
RUN dotnet publish Server/SaberChat.Server.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/runtime:10.0
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
EXPOSE 38408/udp 38408/tcp
ENTRYPOINT ["dotnet", "SaberChat.Server.dll"]
CMD ["0.0.0.0"]

FROM mcr.microsoft.com/dotnet/sdk@sha256:8c6edfb26c85153f236d26efebd9ad349aec403583f343f201ee67838b23658d AS build
WORKDIR /source

COPY global.json ./
COPY src/backend/Directory.Build.props src/backend/Directory.Packages.props src/backend/
COPY src/backend/bBasket.Api/bBasket.Api.csproj src/backend/bBasket.Api/packages.lock.json src/backend/bBasket.Api/
COPY src/backend/bBasket.Domain/bBasket.Domain.csproj src/backend/bBasket.Domain/packages.lock.json src/backend/bBasket.Domain/
COPY src/backend/bBasket.Infrastructure/bBasket.Infrastructure.csproj src/backend/bBasket.Infrastructure/packages.lock.json src/backend/bBasket.Infrastructure/
RUN dotnet restore src/backend/bBasket.Api/bBasket.Api.csproj --locked-mode

COPY src/backend/bBasket.Api/ src/backend/bBasket.Api/
COPY src/backend/bBasket.Domain/ src/backend/bBasket.Domain/
COPY src/backend/bBasket.Infrastructure/ src/backend/bBasket.Infrastructure/
RUN dotnet publish src/backend/bBasket.Api/bBasket.Api.csproj \
    --configuration Release \
    --no-restore \
    --output /app/publish

FROM mcr.microsoft.com/dotnet/aspnet@sha256:aac50ceef10391e78a899e3d2ccd00bbafa2dcb56ccf4586cbccf00edb84fc21 AS runtime
WORKDIR /app
COPY --from=build /app/publish ./
RUN install -d -m 0700 -o "$APP_UID" /app/data-protection /app/receipt-storage
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "bBasket.Api.dll"]

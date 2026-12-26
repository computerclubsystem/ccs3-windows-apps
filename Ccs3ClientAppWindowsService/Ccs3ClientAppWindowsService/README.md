# Build Docker image
- Navigate to the folder where the Ccs3ClientAppWindowsService.csproj file is
- Execute
```bash
docker buildx build --output=type=docker -t computerclubsystem/client-app-windows-service:dev -f Dockerfile .
```

## Publish single .exe
```batch
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

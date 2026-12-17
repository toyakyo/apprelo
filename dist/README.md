# Test build

`AppRelo.exe` is a framework-dependent single-file build of this branch for testing on Windows 10/11 (x64). It needs the .NET 8 Desktop Runtime and asks for administrator rights. It is unsigned and is not a release.

Built from commit 8542e9b with:

```
dotnet publish AppRelo.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```

Check the file against `SHA256SUMS.txt` before running it.

# NETworkManager — .NET Edition (Alpha 1)

A new native Windows desktop implementation built with C# and WPF, taking architectural and UX lessons from the sibling [NetSanj](https://github.com/zodiacc7/NetSanj) project.

## First alpha scope
- Native WPF dark dashboard with Persian/English UI switching and RTL/LTR layout.
- Asynchronous TCP reachability scanning for explicitly authorized hosts.
- Bounded concurrency, per-connection timeout, cancellation, live results and CSV export.
- Service labels for common ports.

This is the foundation, not feature parity with the Python edition yet. SOCKS4/5 and HTTP proxy protocol verification, CIDR/range input, monitoring, history and richer diagnostics are planned for subsequent alpha iterations.

## Build (Windows)
```powershell
dotnet build dotnet-version/NETworkManager/NETworkManager.csproj -c Release
dotnet run --project dotnet-version/NETworkManager
dotnet publish dotnet-version/NETworkManager/NETworkManager.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o artifacts
```

Only scan systems you own or are explicitly authorized to assess.

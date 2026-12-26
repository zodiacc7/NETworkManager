# NETworkManager — .NET Edition (Alpha 1)

A new native Windows desktop implementation built with C# and WPF, taking architectural and UX lessons from the sibling [NetSanj](https://github.com/zodiacc7/NetSanj) project.

## First alpha scope
- Native WPF dark dashboard with Persian/English UI switching and RTL/LTR layout.
- Asynchronous TCP reachability scanning for explicitly authorized hosts.
- Bounded concurrency, per-connection timeout, cancellation, live results and CSV export.
- Service labels for common ports.

This is the foundation, not feature parity with the Python edition yet. SOCKS4/5 and HTTP proxy protocol verification, CIDR/range input, monitoring, history and richer diagnostics are planned for subsequent alpha iterations.

## Windows x64 packages

GitHub Actions builds two separate packages:

1. **Framework-dependent (smaller):** requires the .NET 10 Desktop Runtime to be installed on the target Windows PC.
2. **Self-contained (standalone):** includes the .NET runtime and does not require a separate .NET installation; its download is larger.

Both are published as single-file Release builds. Download the matching artifact from the successful [.NET Windows CI workflow run](https://github.com/zodiacc7/NETworkManager/actions/workflows/dotnet-ci.yml).

## Build locally (Windows)

- Smaller package: `dotnet publish dotnet-version/NETworkManager/NETworkManager.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o artifacts/framework-dependent`
- Standalone package: `dotnet publish dotnet-version/NETworkManager/NETworkManager.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o artifacts/self-contained`

Only scan systems you own or are explicitly authorized to assess.

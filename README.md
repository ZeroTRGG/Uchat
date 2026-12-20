# Uchat

A desktop messenger written in C#: an ASP.NET Core + SignalR server with SQLite, and an Avalonia client.

- `uchat_server <port>`: the server. It starts as a daemon and prints its PID.
- `uchat <ip> <port>`: the client.

## Requirements

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- Arch Linux only: the ASP.NET targeting pack, otherwise the build fails with `NETSDK1226`:
  ```bash
  sudo pacman -S aspnet-targeting-pack
  ```
  Or add `-p:AllowMissingPrunePackageData=true` to every `dotnet build` command.
- Optional, for video playback in the client: `mpv` (`libmpv.so.2` on Linux, `libmpv-2.dll` on Windows).

## 1. Build

From the repository root:

```bash
dotnet build uchat.sln -c Release -m
```

The binaries end up in:

| Program | Path |
|---|---|
| Server | `server/bin/Release/net10.0/uchat_server` |
| Client | `client/bin/Release/net10.0/uchat` |

On Windows the files are `uchat_server.exe` and `uchat.exe`, and the client folder is `net10.0-windows10.0.17763.0`.

## 2. Create the HTTPS certificate (once per computer)

The server only accepts HTTPS and uses the .NET developer certificate. Create it once:

```bash
dotnet dev-certs https
```

Without it the server stops with `Unable to configure HTTPS endpoint`.

## 3. Start the server

Start it from its own folder:

```bash
cd server/bin/Release/net10.0
./uchat_server 5050
```

```
Daemon started. PID: 12345
```

- The port must be between **2500** and **65000**.
- The server runs in the background. Keep the PID to stop it later.
- The database is created and updated automatically on start. No manual migrations are needed.
- **Always start the server from the same folder.** Its JWT signing keys are encrypted for the folder it was started from. Starting it from another folder (for example a Debug build after a Release one) makes it fail on start with `CryptographicException`, see [Troubleshooting](#troubleshooting).
- `Daemon started` is printed before the server has finished starting, so check that it is really running (below).

To listen on one address only, for example a VPN interface, set `UCHAT_BIND_IP`:

```bash
UCHAT_BIND_IP=100.64.0.10 ./server/bin/Release/net10.0/uchat_server 5050
```

### Check that it is running

```bash
curl -kNs https://localhost:5050/fishing
```

An ASCII animation means the server is up. `-k` skips the certificate check. No output means it is not running: start it without the daemon to see the error:

```bash
./uchat_server 5050 --daemon
```

Or check the port:

```bash
ss -ltnp | grep 5050
```

### Stop the server

```bash
kill <PID>
```

On Windows: `taskkill /PID <PID> /F`.

## 4. Connect the client

```bash
./client/bin/Release/net10.0/uchat 127.0.0.1 5050
```

Use the server computer's IP address instead of `127.0.0.1` to connect from another machine.

**Trusting the certificate.** The client refuses an untrusted certificate (`UntrustedRoot`).

- **Windows and macOS:** run once:
  ```bash
  dotnet dev-certs https --trust
  ```
- **Linux:** export the certificate once and point the client at it:
  ```bash
  mkdir -p ~/.uchat-certs
  dotnet dev-certs https --export-path ~/.uchat-certs/devcert.pem --format PEM --no-password
  rm -f ~/.uchat-certs/devcert.key
  openssl rehash ~/.uchat-certs

  SSL_CERT_DIR="$HOME/.uchat-certs:/etc/ssl/certs" ./client/bin/Release/net10.0/uchat 127.0.0.1 5050
  ```

GIF search in the client needs a KLIPY API key: set the `KLIPY_API_KEY` environment variable, or put the key alone in `~/.local/share/Uchat/klipy_api_key` (Windows: `%LOCALAPPDATA%\Uchat\klipy_api_key`). Stickers work without it.

## Where the server keeps its data

| What | Location |
|---|---|
| Database (`uchat.db`) | Next to the server binary, e.g. `server/bin/Release/net10.0/`. Debug and Release builds have separate databases. |
| Avatars, attachments | Linux: `~/.local/share/Uchat/Server/`<br>Windows: `%LOCALAPPDATA%\Uchat\Server\` |
| JWT signing keys | `Security/` inside the folder above |

## Troubleshooting

| Problem | Fix |
|---|---|
| `Error: Port 5050 is already in use.` | Another server is running: `ss -ltnp \| grep 5050`, stop it with `kill <PID>`, or use another port. |
| `Usage: uchat_server <port>` | Pass exactly one argument, the port. |
| `Unable to configure HTTPS endpoint` | Run `dotnet dev-certs https` (step 2). |
| `CryptographicException: The payload was invalid` or `FileNotFoundException ... signing-keys.dat` on start | The signing keys were created by a server started from another folder, or the key file is missing. Start the server from the folder you used before. Or, if you want to switch folders: stop all servers, move the `Security` folder aside (`mv ~/.local/share/Uchat/Server/Security ~/.local/share/Uchat/Server/Security.old`) and start again. Everyone has to sign in again. |
| Client: `The SSL connection could not be established ... UntrustedRoot` | Trust the certificate (step 4). |
| Build: `NETSDK1226` (Arch Linux) | `sudo pacman -S aspnet-targeting-pack`, or add `-p:AllowMissingPrunePackageData=true`. |

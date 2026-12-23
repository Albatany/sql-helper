# Installing on Debian

## Requirements

| | |
|---|---|
| System | Debian 12 or later, x64. The helper needs glibc 2.34; Debian 12 has 2.36. Tested on Debian 13 only. |
| Client | `mysql` (MySQL 8 or later) or `mariadb`. On Debian: `sudo apt install default-mysql-client`, or MySQL's own packages. |
| Libraries | `libstdc++6`, and OpenSSL 3 (`libssl3`) for TLS, MySQL 8 logins and the AI services. Both normally come with the client. |
| Server account | Must be able to see the tables it asks about. `SELECT` on them is enough. |
| Only for the AI modes | An API key and the internet (with the package `ca-certificates`), or [Ollama](https://ollama.com/download) with one model. |

.NET does not have to be installed. In the default mode the application uses the network only for the MySQL connection you configure.

## Portable ZIP

```bash
unzip MySQLPromptAssistant-Linux-Debian-portable.zip
cd mysql-prompt-assistant
sha256sum -c SHA256SUMS.txt
./mysql-assistant launch --db-user myuser --db-name toko
```

The release is a small bundle, not one static binary: `mysql-assistant` (with .NET inside) and `mysql-pty-host` (the terminal
helper) must stay in the same folder. Nothing is installed and no system file is changed. To remove it, delete the folder and,
if you created it, `~/.config/mysql-prompt-assistant/`.

**USB drives.** Many are mounted without execute permission, or use a file system that cannot store it. Copy the folder to your
home directory and run `chmod +x mysql-assistant mysql-pty-host`. The computer still needs the MySQL client.

## Optional: a model on your own computer

Install Ollama from https://ollama.com/download, download one model, and type `:mode ollama` on the assistant's `~>` line.
`qwen2.5-coder:3b` is a 1.9 GB download and is made for code. On a computer without a graphics card, answers can take a while.

```bash
ollama pull qwen2.5-coder:3b
```

## Build from source

Needs the .NET 10 SDK (LTS, supported until November 2028), `gcc` and `make`. The SDK can live in your home directory:

```bash
sudo apt install build-essential zip unzip
```

```bash
curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 10.0
```

```bash
./scripts/test-linux.sh
```

```bash
./scripts/package-linux.sh
```

The scripts find the SDK in `PATH`, in `$DOTNET_ROOT` or in `~/.dotnet`. Restoring packages needs the internet once; building and
testing afterwards does not. Tests that need MySQL start their own private server in `/tmp` with an empty data directory, no
TCP port and no access to your databases. Without `mysqld` they are reported as skipped.

# naspool

Pools several drives into one network file system (WebDAV), written in C# / .NET 10.

## How it works

| Piece | What it does |
|---|---|
| Device identity | `<device>/.naspool/device.id` holds a GUID. The drive is found by that ID, whatever its letter, mount point or port. |
| Classes | A file of 1 GB or more is *large*. A device of 128 GB or more is *large*. Everything else is *normal*. |
| Placement | Large files go to large devices, normal files to normal devices, each class taking turns (round robin). |
| Catalog | SQLite maps every path to a device and blob. It, not the rotation, answers "where is this file?" |
| Data | Stored as `<device>/.naspool/blobs/xx/<id>`. Renames and moves never copy data. |
| Safety | Uploads go to a temp file, are flushed, then committed. The catalog is backed up onto every device. |

### Placement rules

- Thresholds are `LargeFileMB` and `LargeDeviceGB` in the config. GB for devices is decimal, with a 5% allowance
  so a formatted "128 GB" drive still counts as large. Override a drive with `device add <folder> --class large|normal|auto`.
- If no device of the right class is online with room, the upload is refused (error 507). So a pool with only
  large drives rejects small files. Set `AllowSpillover: true` to use the other class instead.
- Overwriting a file keeps it on its drive unless its class changes or that drive can't take it.
- Round robin evens out the number of files, not bytes.
- A new drive joins the rotation at once; `rebalance` also moves existing files onto it.
- Uploads that don't declare their size start on large storage and are moved if they turn out normal.

**This is pooling, not redundancy.** Each file lives on one drive. If that drive dies, its files are gone, so keep backups.
Files are not readable by name directly on a drive; you need the catalog (or its copy on any drive).

## Architecture

The app is composed from [Pantheon](https://github.com/itzmerobby/pantheon) modules (two-phase lifecycle:
`ConfigureBuilder` registers services, `ConfigureApplication` wires behavior). The host in `src/NasPool/Program.cs`
registers modules explicitly in dependency order; `Pantheon.AspNet` adapts the `serve` path to `WebApplication`,
and the premade `Pantheon.Logging` module (`LoggingModule`) configures console logging.

| Module project | Registers / provides |
|---|---|
| `src/NasPool.Core` | `Config`, shared records, `PoolException`, `ConfigModule` |
| `src/NasPool.Data` | EF Core `CatalogDbContext` + `Catalog`, wired with `Pantheon.Data.Sqlite` (`CatalogModule`) |
| `src/NasPool.Devices` | drive discovery, placement, `DevicePoolModule` |
| `src/NasPool.Blobs` | blob read/write, rebalance, verify, GC, catalog backup, `StorageModule` |
| `src/NasPool.WebDav` | `RequestLoggingModule`, `BasicAuthModule`, `WebDavModule`, `CatalogBackupModule`, `ModuleSetup`, `ModularServer.Create` |
| `src/NasPool.Cli` | Pantheon CLI host (`CommandApplication`), `CommandRegistry`, and command modules |

Build and test all projects with `dotnet build src/NasPool.slnx` and `dotnet test src/NasPool.slnx`.

## Install

Needs the .NET 10 SDK to build. The published application includes the runtime.

**Windows** (elevated PowerShell): `.\deploy\install-windows.ps1`

**Linux**: `sudo deploy/install-linux.sh`

To try it without installing:

```
dotnet publish src/NasPool -c Release -r linux-x64 --self-contained true -o out
copy naspool.example.json naspool.json      (Linux: cp)    then set a Password
./out/naspool device add D:\ --label d1
./out/naspool device add E:\ --label d2
./out/naspool serve
```

On Windows, publish with `-r win-x64` and run `.\out\naspool.exe`.
Use `-r linux-arm64` for 64-bit ARM Linux.

For the Linux `ob` deployment, install the stop script at the path used by
`/etc/ob/stop`: `sudo install -D -m 755 deploy/stop.sh /opt/naspool/deploy/stop.sh`.
It sends `SIGTERM` only to the NasPool executable at `/opt/naspool/naspool` and
waits up to 30 seconds for a graceful shutdown.

A "device" is any folder, so you can use a whole drive or a subfolder. Existing files there are left alone
(they are not imported into the pool; copy them in over the network).

### Linux drives

Mount each by UUID in `/etc/fstab`, with `nofail` so a missing disk doesn't block boot:

```
UUID=xxxx  /mnt/naspool/disk1  ext4  defaults,nofail  0  2
```
```
sudo chown naspool:naspool /mnt/naspool/disk1
naspool device add /mnt/naspool/disk1 --label disk1
```

On Windows with the installed service, run commands from an elevated prompt:
`C:\naspool\naspool.exe --config C:\naspool\naspool.json device add D:\ --label d1`

## Connect from other computers

**Windows, recommended: rclone** (install [rclone](https://rclone.org) and WinFsp)

```
rclone config create naspool webdav url=http://SERVER:8080 vendor=other user=nas pass=YOURPASSWORD
rclone mount naspool: N: --vfs-cache-mode writes
```

**Windows built-in network drive**: works, but Microsoft has deprecated the WebClient service behind it.
In an elevated PowerShell on the *client*:

```
$k = 'HKLM:\SYSTEM\CurrentControlSet\Services\WebClient\Parameters'
Set-ItemProperty $k BasicAuthLevel 2                  # allow password over plain HTTP (trusted LAN only)
Set-ItemProperty $k FileSizeLimitInBytes 0xffffffff   # ~4 GB max; default is about 50 MB
Set-Service WebClient -StartupType Automatic
Restart-Service WebClient
net use N: http://SERVER:8080/ /user:nas *
```

**Linux Mint / Kali**: in the file manager open `dav://SERVER:8080/`, or
`sudo apt install davfs2 && sudo mount -t davfs http://SERVER:8080/ /mnt/nas`

## Manage

| Command | Purpose |
|---|---|
| `device list` | Drives, online state, usage |
| `device add <folder>` then `rebalance` | Grow the pool and even it out (`rebalance --dry-run` previews) |
| `device remove <label>` | Drain a drive, then forget it. Unplug only after it says so |
| `locate "folder/file"` | Which drive holds a file |
| `verify` | Find missing or wrong-sized data |
| `gc` / `gc --delete` | Orphaned data left by crashes or offline deletes |
| `restore <device-folder>` | Recover the catalog if the server disk dies |

These can run while the server is running (except `restore`: stop the server first).

**After a restore**, files written since that backup are not in the catalog, and `gc --delete` would erase them.
Check `gc` output before deleting anything.

If a drive is unplugged, its files return errors until it is back; new files go to the other drives.

## Security

HTTP sends the password unencrypted. Use it on a trusted LAN only, and never port-forward it.
For HTTPS, set `"Listen": "https://0.0.0.0:8443"` and give Kestrel a certificate through the environment variables
`ASPNETCORE_Kestrel__Certificates__Default__Path` and `..__Password`. For remote access, use a VPN.

## Limits

- One server, one user account.
- WebDAV locks are advisory: if two people save the same file, the last save wins.
- Custom WebDAV properties are not stored.
- Names are case-insensitive for ASCII letters.

## Test

```
dotnet publish src/NasPool -c Release -r linux-x64 --self-contained true -o out && bash tests/e2e.sh
```
Linux only; install `litmus` for the WebDAV compliance part. Uses port 8099.

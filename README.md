# DeskLink

This repo includes a small Remote Desktop app prototype I'm making in C# as a final school project. This is not meant to be publicly used, and is only public so anyone can read and learn from this.

## DISCLAIMER

AI was used in this project as a learning tool, so there might be SOME weird snippets. I didn't know any .NET 10 before starting this project, and we have little time to learn how to make this and actually do it.

They also heavily advised us to use it to learn for the same reason. I'm very early on in my internship and neither me nor my classmates know most of these things and we just don't have the time to sit and learn by ourselves.

So, just don't take this project as an absolute measurement of my skill on C#, .NET and HTML.

I don't support vibecoding nor heavily using AI to make a project's code. Not in Roblox games, not in the videogame industry in general, not anywhere, as it's prone to issues. Please don't assume I vibecode or heavily use AI for whatever I write in my other projects because it's not the case.

Thanks for understanding.

## Firewall setup

### Host

The Host currently runs on Windows. On the first launch it automatically creates Windows Firewall rules for:

- **TCP 5000 inbound** — Viewer connects to the Host here
- **UDP 5001 inbound** — Host receives LAN discovery broadcasts here

If the rules cannot be added automatically, allow those ports for **Private** networks manually. You can also run the Host once as administrator, or pass `--skip-firewall` if you manage firewall rules yourself.

### Viewer

The Viewer connects outbound to the Host and receives LAN discovery replies:

- **TCP 5000 outbound** — connection to the Host
- **UDP 5001 outbound** — discovery broadcasts
- **UDP 5002 inbound** — discovery replies from the Host

On Windows, outbound connections are allowed by default. If Windows Firewall prompts for `DeskLink.Viewer.exe`, allow it on **Private** networks.

On Linux with UFW enabled, allow the outbound ports and the inbound discovery reply port:

```console
foo@bar:~$ sudo ufw allow out 5000/tcp
foo@bar:~$ sudo ufw allow out 5001/udp
foo@bar:~$ sudo ufw allow in 5002/udp
```

Without the inbound `5002/udp` rule, the Viewer can send discovery broadcasts but UFW may drop the Host's reply. Check the result with:

```console
foo@bar:~$ sudo ufw status verbose
```

## Running a packaged build

Build the Windows Host package from the repository root:

Windows:
```powershell
pwsh ./scripts/publish.ps1
```

Linux:
```sh
./scripts/publish.sh
```

Build the Windows / Linux Host package from the repository root:

```console
foo@bar:~$ dotnet publish DeskLink.Host/DeskLink.Host.csproj   -c Release -r win-x64 --self-contained true -o publish-host
```

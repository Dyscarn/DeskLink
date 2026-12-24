# DeskLink

This repo includes a small Remote Desktop app prototype I'm making in C# as a final school project. This is not meant to be publicly used, and is only public so anyone can read and learn from this.

## DISCLAIMER

AI was used in this project as a learning tool, so there might be SOME weird snippets. I didn't know any .NET 10 before starting this project, and we have little time to learn how to make this and actually do it.

They also heavily advised us to use it to learn for the same reason. I'm very early on in my internship and neither me nor my classmates know most of these things and we just don't have the time to sit and learn by ourselves.

So, just don't take this project as an absolute measurement of my skill on C#, .NET and HTML.

I don't support vibecoding nor heavily using AI to make a project's code. Not in Roblox games, not in the videogame industry in general, not anywhere, as it's prone to issues. Please don't assume I vibecode or heavily use AI for whatever I write in my other projects because it's not the case.

Thanks for understanding.

## Firewall setup

On Windows, the firewall rules are automatically set up the first time you open the Host to be able to receive broadcast through port 5001 and to receive data through port 5000.

On the Viewer, on both Windows and Linux, no rules should be touched as outbound rules are normally open by default. If you're using Linux and you explicitly closed both outbound ports, execute this to open them:

```console
foo@bar:~$ sudo ufw allow out 5000/tcp
foo@bar:~$ sudo ufw allow out 5001/udp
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

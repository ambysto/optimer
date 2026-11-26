# Ambysto Optimer

Optimer shows which apps use your PC's memory, CPU and disk, and reclaims disk space safely. Every cleanup starts only when
you click, asks before touching anything personal, and never ends a process on its own. This repository holds the Windows
app (Windows 11 24H2 or later, x64); the behaviour is described in [`docs/spec/`](docs/spec/) without reference to any
operating system.

- **Monitor:** live per-app memory, CPU and disk activity, memory pressure, health ratings and graceful Quit.
- **Cleanup:** measure first, auto-clean only regenerable caches, ask before touching anything personal.

## Free and Pro

Optimer is open source and free to use. Free covers the monitor, health ratings, graceful Quit, Measure, safe auto-clean, the
approval table and the on-screen report. Pro adds background alerts, report export (Markdown and JSON) and removes the purchase
reminder; a licence key unlocks them and you enter it in About. The full table is in
[`docs/spec/03-free-pro.md`](docs/spec/03-free-pro.md). Pro is paid only if you are happy to pay: "We only charge when you are
happy to pay."

Where the Pro code lives:

- Background alerts and report export are implemented in a separate private module that is not in this repository. A build from
  this repository has them locked.
- The other Pro controls are in this repository and are switched on by the licence key check. The key is verified offline. Like
  any check in open source code, it can be edited out of your own build; what a licence gets you is the signed build, updates
  and support, and it is paid on trust.

A signed build with everything comes through the normal download and licence route on https://optimer.ambysto.com/ .

## Build

This builds Optimer without the Pro module. You need Windows 11 and the .NET 10 SDK, with Visual Studio or the `dotnet`
command line.

```sh
dotnet build windows/Ambysto.Optimer.slnx -c Release
dotnet test windows/Ambysto.Optimer.slnx -c Release --filter "TestCategory!=Console&TestCategory!=Admin&TestCategory!=ProDebug"
```

The Console and Admin test suites need an interactive session and elevation, so the command above leaves them out.

The app depends on three packages of the Ambysto Kit (`Ambysto.Kit.License`, `Ambysto.Kit.Safety`, `Ambysto.Kit.Process`) by exact
version, from nuget.org. The Kit source is at https://github.com/ambysto/ambysto-kit .

## Safety rules

- A cleanup starts only on a click; Measure deletes nothing, and the sizes are measured again right before anything is deleted.
- The delete mode is the user's choice each time: the Recycle Bin by default, permanent only for regenerable caches, and an item that
  can only be deleted for good is never preselected.

## Contributing

Issues and pull requests are welcome. A change to safety behaviour (what may be deleted, protected folders) must update the specs
in `docs/spec/` in the same pull request. `scripts/windows-choke-points.sh` lists the APIs the code may not use (a tripwire).

## Licence

Apache License 2.0, see [LICENSE](LICENSE) and [NOTICE](NOTICE). For the "Ambysto" name and logo, see [TRADEMARK.md](TRADEMARK.md).

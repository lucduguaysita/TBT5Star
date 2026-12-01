# Contributing to TBT5Star

Thanks for helping. Bug reports from different hardware are as valuable as code: docks, enclosures and
controllers all behave a little differently, and nobody owns all of them.

## Reporting a bug

Open an [issue](https://github.com/lucduguaysita/TBT5Star/issues) and include:

- the Windows version (`winver`) and the PC or motherboard;
- the dock, hub or enclosure involved, and the drive or device inside it;
- what you expected and what TBT5Star showed: a screenshot of the Devices or Topology page helps most;
- for a wrong or missing device, the output of `TBT5Star.exe --collect` (it prints the USB tree as text).

Look over screenshots and `--collect` output before posting: they can contain serial numbers and computer or
volume names you may want to blank out.

Security problems go through [SECURITY.md](SECURITY.md), not a public issue.

## Suggesting a feature

Open an issue with the *Feature request* template before writing a large change, so we can agree on the
approach first.

## Making a change

1. Fork the repository and create a branch from `main`.
2. Build and run it ([.NET 10 SDK](https://dotnet.microsoft.com/download), Windows 10 or 11):

   ```powershell
   dotnet build
   dotnet run
   ```

   Or open `TBT5Star.slnx` in Visual Studio and press F5.
3. Make your change, then check that `dotnet build` finishes with **no warnings**.
4. Open a pull request against `main`.

### Guidelines

- **No administrator rights.** Everything must keep working as a normal user. Open disks and devices with the
  least access that works (the existing code opens disks with no access rights at all) and never write to a
  device.
- **Treat device data as untrusted.** Names, IDs and event text come from hardware and drivers; never insert
  them into a page as raw HTML.
- **Keep the server local.** It must stay bound to `127.0.0.1` on a random port.
- **Match the existing style.** Nullable reference types are on; keep the `TBT5Star` namespace, the existing
  naming, and short comments that explain *why* rather than *what*.
- **No new dependencies** without discussing it in an issue first. Front-end libraries are vendored in
  `wwwroot/lib`, not loaded from a CDN.
- **Say what you tested on.** There are no automated tests that can stand in for real hardware, so list the
  controllers, docks and devices you tried in the pull request, and add before / after screenshots for anything
  visible.
- **Update the README** when you add a page, a command-line option, or a new source of information to the
  *How it works* table.

### Updating `usb.ids` / `pci.ids`

Replace the file in `Resources/` with the latest copy from the
[Linux USB ID repository](http://www.linux-usb.org/usb-ids.html) or the [PCI ID Project](https://pci-ids.ucw.cz/),
in its own pull request. To get a name fixed for everyone, submit it to those projects too.

## License

By contributing, you agree that your contributions are released under the [MIT License](LICENSE), like the
rest of the project.

# TBT5Star

A Windows desktop app that shows what is plugged into your PC's USB, USB4 and Thunderbolt ports, how fast
each link is, how much data is moving through it, and what goes wrong: storage resets, devices that fail
to start, drives that overheat or throttle.

It is built for docks and fast external storage (Thunderbolt 5 / USB4 enclosures in particular), where the
question is usually *"is this running as fast as it should, and if not, why?"*

![The device list: controllers, hubs, docks and devices, joined by arrows coloured by link speed](docs/screenshots/devices.png)

## Features

- **Devices**: every USB 1.x / 2.0 / 3.x controller and USB4 / Thunderbolt host router, and the tree of hubs,
  docks and devices behind each one, including PCIe devices tunneled over USB4 (an NVMe SSD in a Thunderbolt
  enclosure, a dock's own USB controller or network adapter). Devices that fail to start show Windows' problem
  code in plain words ("not recognized, code 43").
- **Topology**: a star diagram centred on the computer. Lines are coloured by negotiated link speed, from red
  (USB 1.x, 12 Mbit/s) to blue (above 20 Gbit/s); live read / write rates, drive temperature and throttling
  appear under each device. Cables Windows' USB4 driver identified are highlighted (amber when they hold the
  link back), Thunderbolt 3 devices included; hover one for what it is. A USB4 / Thunderbolt dock is one box:
  Windows lists its USB 3 hub under the xHCI that carries the USB4 port's USB 3 tunnels and the USB 2 half of that
  hub under the chipset's xHCI, so each of those is drawn as a wire inside the dock's cable, and everything plugged
  into the dock hangs off the box, however Windows reaches it. The xHCI that carries the USB 3 tunnels is labelled
  *USB 3.x controller (USB4 tunnels)* and sits beside the USB4 host router it belongs to. Drag to pan, scroll to zoom.
- **Throughput**: live charts (last minute or last 5 minutes) for every measurable storage device and network
  adapter, and summed per dock / hub / controller, against the link's theoretical maximum, with the drives'
  I/O operations per second (IOPS) on a second scale.
- **USB4 / Thunderbolt links**: the speed each dock or device actually negotiated (e.g. *40 Gbit/s, 2 × 20*,
  for a Thunderbolt 5 dock on a 40 Gbit/s port). Run as administrator, it also shows what both ends support
  and what is holding the link back, what the cable is (80 Gbit/s-capable or not, passive or with retimers),
  the link's error counters, and the dock's or device's firmware version. For Intel-based docks and devices it
  adds what their USB-C controller read from the cable: the **rated speed in the cable's e-marker** (e.g. *80
  Gbit/s, USB4 Gen 4*, or *40 Gbit/s, Thunderbolt 3*), active or passive, optical or copper, USB4 or Thunderbolt 3
  mode, and which way round the plug is.
- **Monitors on docks**: the monitors plugged into each USB4 / Thunderbolt dock, under that dock and in the
  topology, with their resolution, refresh rate and the DisplayPort tunnel bandwidth they reserve
  (administrator).
- **USB-C power (experimental)**: whether the PC is on external power and how fast its battery is charging. Run
  as administrator, each USB-C port as Windows' USB Connector Manager reports it: what is plugged in, everything
  the charger or dock offers through USB Power Delivery (e.g. *5 V · 3 A; 9 V · 3 A; 15 V · 3 A; 20 V · 3.25 A,
  up to 65 W*, PPS and EPR included), whether a contract was negotiated and its voltage and current, the charging
  state ("charging slowly" flagged), power and data roles, and alternate modes (DisplayPort, Thunderbolt).
  Windows only reports these when something changes, so they appear for chargers and devices plugged in while
  TBT5Star runs.
- **Drive temperature**: current temperature, coloured against the drive's own warning and critical limits.
- **Thermal throttling**: for NVMe drives Windows talks to directly (SSDs in USB4 / Thunderbolt enclosures),
  whether the drive is throttling right now, and its lifetime throttle counters.
- **Events**: storage resets ("Reset to device, \Device\RaidPort1, was issued"), retried I/O, surprise removals
  and other storage / USB warnings from the Windows System log (the last 7 days, then live), plus devices
  connecting, disconnecting and failing to start. Each event is matched to the drive and dock it concerns,
  raises a notice in the app, and is marked on that device's throughput chart at the moment it happened.
- **Live refresh**: pages update by themselves when a device is plugged in or removed.
- **Better names**: where Windows only says "Generic USB Hub" or "USB xHCI Compliant Host Controller", the
  chip or product is looked up in the public USB and PCI ID databases (e.g. *Intel JHL9580 Thunderbolt 5
  80/120G USB Controller [Barlow Ridge]*).
- **Light and dark**: follows the Windows setting, or pick one from the menu bar.

Everything works **without administrator rights**, except the USB4 cable and link details and the USB-C power
details, which Windows only gives an administrator. The shield menu in the menu bar can restart TBT5Star as
administrator, or always start it that way.

## What's new in 1.3.1

- **USB-C power (experimental)**: whether the PC is on external power and how fast its battery charges. Run as
  administrator, on PCs whose USB-C ports Windows manages itself (most laptops), each port's Power Delivery
  picture: what the charger or dock offers, the contract negotiated, the charging state ("charging slowly"
  flagged), power and data roles, and alternate modes. On PCs whose USB-C ports are run by firmware alone (many
  desktops), TBT5Star says Windows can't see it. `--pd` prints it to the console.
- **A dock is one box in the topology**: the USB 3 and USB 2 halves of a USB4 / Thunderbolt dock's hub, which
  Windows lists under two different controllers, are drawn as wires inside the dock's cable, and the xHCI that
  carries the USB4 port's USB 3 tunnels sits beside its USB4 host router.

## What's new in 1.3.0

- **Monitors on a dock**: run as administrator, each USB4 / Thunderbolt dock shows its DisplayPort tunnels and
  the bandwidth they reserve (e.g. *1 display · 13 Gbit/s reserved (up to 35.5)*), and the monitors plugged into
  it with their resolution and refresh rate; the topology draws them behind the dock. Without administrator
  rights, monitors Windows itself reports as tunneled are listed with the dock unknown.
- **Link-speed arrows on the device list**: rounded arrows run from each controller, hub and dock to the devices
  behind it, coloured by link speed with the same colours as the topology (dashed through a PCIe tunnel). Hover
  a device for its link.
- **Easier-to-read topology**: each level of the star is a shaded band with a clearer ring.
- **The app icon** in the menu bar.
- **Fixes**:
  - The throughput sampler no longer runs at start-up when no page needs it, and no longer holds the pages up
    while a slow drive answers.
  - Closing a page with live updates no longer causes an error.
  - A start-up failure shows an error dialog instead of closing silently.
  - Settings are saved so that a crash mid-save can't corrupt them.
  - `--usb4=trace.etl` with an unreadable file prints an error instead of crashing.
  - The "device supports …" note on a USB4 link now gives its unit (Gbit/s).
- **Unit tests**: 320 xUnit tests of the logic that needs no hardware (link speeds, the topology, cables and
  link verdicts, matching monitors to docks, device names). Run them with `dotnet test`.

## What's new in 1.2.0

- **The cable's rated speed, from its e-marker**: decoded from the driver's `CableInfo` value for Intel
  Thunderbolt docks and devices, along with active / passive, optical, USB4 or Thunderbolt 3 mode, plug
  orientation and cable generation. It replaces the old guess from asymmetric-link support where available.
- **Cables to Thunderbolt 3 devices** now appear in the topology (they report none of the USB4 cable fields).
- **Firmware version** of each dock or device, on its own line instead of with the cable's values.
- **App version** in the page footer, and a new icon: the end of a USB-C plug.

## Screenshots

### Topology

Lines coloured by link speed, on a shaded band per level. Dashed lines are tunnels over USB4 through a Thunderbolt 5
dock: PCIe to two NVMe SSDs, and DisplayPort to a monitor. The highlighted lines are cables Windows' USB4 driver
identified.

![USB topology: a star diagram centred on the computer](docs/screenshots/topology.png)

### Throughput

Two NVMe SSDs behind a Thunderbolt 5 dock, against their link maximum (PCIe 3.0 ×4, and a PCIe tunnel over the
dock's USB4 link), with IOPS, temperature and throttling state.

![Throughput charts of two SSDs in a Thunderbolt 5 dock](docs/screenshots/throughput.png)

### USB4 / Thunderbolt links

Run as administrator: what each link runs at and why, the cable's rated speed from its e-marker, link errors, the
monitor on the dock's DisplayPort tunnel and the bandwidth it reserves, and the firmware version.

![USB4 link details: link speed, cable, displays and firmware of a Thunderbolt 5 dock and a Thunderbolt 3 drive](docs/screenshots/usb4-links.png)

### Events

Surprise removals, duplicate disk identifiers and other storage / USB events, matched to the device and the path to it.

![The device events page](docs/screenshots/events.png)

## Download

Get the latest version from [Releases](https://github.com/lucduguaysita/TBT5Star/releases/latest): unzip
`TBT5Star-<version>-win-x64.zip` and start `TBT5Star.exe`. Keep it next to its `wwwroot` folder. No .NET
installation is needed.

## Requirements

- Windows 10 or 11, x64.
- The Microsoft Edge **WebView2 Runtime**, which is part of Windows 11 (the Edge browser itself is not needed).
  On a PC without it, install the Evergreen runtime, or put a *Fixed Version* runtime in a `WebView2Runtime`
  folder next to `TBT5Star.exe` and the app uses that instead.
- To build: the [.NET 10 SDK](https://dotnet.microsoft.com/download).

## Build and run

```powershell
git clone https://github.com/lucduguaysita/TBT5Star.git
cd TBT5Star
dotnet run
```

Or open `TBT5Star.slnx` in Visual Studio and press F5.

### Tests

```powershell
dotnet test tests/TBT5Star.Tests
```

The tests cover the logic that needs no hardware (link speeds, building the topology, naming devices); what
TBT5Star reads from real devices is checked by hand.

### A self-contained build

```powershell
dotnet publish TBT5Star.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o <output folder>
```

Copy the whole output folder: `TBT5Star.exe` needs the `wwwroot` folder next to it. No .NET installation is
needed on the target PC.

### Command line

| Option | What it does |
| --- | --- |
| `--page=/Topology` | Open on a given page (`/Topology`, `/Throughput`, `/Events`) instead of the device list. |
| `--collect` | Print the USB tree as text to the console and exit, without opening the window. |
| `--usb4` | Print each USB4 / Thunderbolt link with its cable details and errors (run from an elevated prompt). `--usb4=trace.etl` reads a saved trace instead. |
| `--pd` | Listen to the USB-C power events for 60 seconds (unplug and plug back a charger or dock meanwhile), then print each port's offers, contract and charging state, and every event received (run from an elevated prompt). `--pd=trace.etl` reads a saved trace instead. |
| `--admin` | Start with administrator rights (asks through the UAC prompt; if declined, starts normally). |

## How it works

TBT5Star is an ASP.NET Core Razor Pages app hosted inside a WinForms window: the web server listens only on a
random port on `127.0.0.1`, and a WebView2 control shows the pages. Nothing is reachable from the network.

| What | Where it comes from |
| --- | --- |
| Device tree, names, problem codes | Windows Configuration Manager (`CM_*` APIs, device properties) |
| USB link speed | The parent hub, as USBView asks it (`IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX(_V2)`) |
| PCIe link speed and width | Device properties `DEVPKEY_PciDevice_CurrentLinkSpeed` / `Width` |
| USB4 link speed and width | Properties the USB4 driver sets on each router (`{5DF7E321-1C1B-4CE2-B4FA-55F4A5BC2CB6}`, 20 and 21; undocumented) |
| USB4 cable, supported speeds, link errors (administrator) | The USB4 driver's trace events (`Microsoft.Windows.USB.USB4.DeviceRouter` / `.HostRouter`), read for under a second with [TraceEvent](https://www.nuget.org/packages/Microsoft.Diagnostics.Tracing.TraceEvent) |
| Cable e-marker speed, plug orientation (administrator, Intel chips) | The same events' `CableInfo` value: a raw register of the dock's or device's Thunderbolt chip, decoded as the status word its USB-C (PD) controller hands it (layout as in Linux `tps6598x.h`; undocumented by Microsoft) |
| USB-C attach, Power Delivery offers, contract, charging state (administrator) | The USB Connector Manager's trace events (`Microsoft.Windows.UCM.ClassExtension` `{11434984-9AB6-57F0-FC34-DF79EA15C255}` and `.PolicyManager` `{3BABE443-EBD4-4CCE-80D7-20F880C7550E}`, in `UcmCx.sys`; undocumented), listened to for as long as TBT5Star runs |
| On external power, battery charge rate | `CallNtPowerInformation(SystemBatteryState)` |
| Monitors and how they are connected | Windows' display configuration (`QueryDisplayConfig`), matched to docks through the USB4 driver's DisplayPort tunnels |
| Disk throughput | Disk performance counters (`IOCTL_DISK_PERFORMANCE`) |
| Network throughput | The adapter's statistics |
| Drive temperature | `IOCTL_STORAGE_QUERY_PROPERTY`, `StorageDeviceTemperatureProperty` |
| Thermal throttling | The NVMe SMART / Health log (log page 02h) through `StorageDeviceProtocolSpecificProperty` |
| Storage resets and errors | The Windows System log (`stornvme`, `storahci`, `disk`, `Ntfs`, USB drivers...) |
| Matching an event to a drive | Each disk's number and storage adapter (`IOCTL_STORAGE_GET_DEVICE_NUMBER`, `IOCTL_SCSI_GET_ADDRESS`, `ScsiN:` → `\Device\RaidPortN`) |
| Plug / unplug | `CM_Register_Notification` |
| Chip and product names | `usb.ids` and `pci.ids`, embedded in the app |

Disks are opened with no access rights, which is enough for every query above and never keeps a drive from
being safely removed.

### Limits

- A USB drive reports its temperature only when its enclosure's bridge chip passes it through; throttling is
  only visible for NVMe drives Windows talks to directly (USB4 / Thunderbolt enclosures, not 10 / 20 Gbit/s USB
  enclosures).
- Some System log events name neither a disk nor an adapter, or a disk that has since been unplugged, and are
  listed as *not matched*.
- "USB device not recognized" is not written to the System log; it is caught only while TBT5Star is running.
- The cable's e-marker speed is shown only for docks and devices with Intel Thunderbolt chips (Titan, Goshen and
  Barlow Ridge), the only ones the USB4 driver logs it for. Its decoding is inferred from a matching layout, not
  documented. The e-marker's own identity (vendor, product, 3 A / 5 A rating) isn't available at all: Windows
  never passes it to the USB4 driver.

- USB-C power details come only from ports Windows manages itself through its UCSI or TCPCI driver (most laptops;
  many desktops and Thunderbolt add-in cards have none; TBT5Star says so when Windows' USB Connector Manager isn't
  loaded), and only for changes made while TBT5Star runs: Windows can't be asked for the current
  state. The events are undocumented; the contract shown is the one the power policy hands to Windows' charging
  driver, in units inferred as millivolts and milliamperes, and only for ports the PC charges from. Each port is named
  by Windows' connector number, not matched to a physical port. The cable's own Power Delivery identity (e-marker
  3 A / 5 A rating, vendor) isn't logged by these drivers. The raw events are listed in the section, so a wrong
  reading can be checked.

## Project layout

| Path | Contents |
| --- | --- |
| `Program.cs`, `MainForm.cs` | Start-up, the in-process web server and the WebView2 window |
| `TBT5StarCollector.cs`, `UsbReport.cs` | Reads the device tree |
| `UsbTopology.cs`, `DeviceClassifier.cs` | Turns it into the picture shown (what to hide, what each device is) |
| `LinkSpeeds.cs` | Negotiated USB / PCIe / USB4 link speeds |
| `Usb4Diagnostics.cs` | USB4 link and cable details from the USB4 driver's trace events (administrator) |
| `Elevation.cs`, `AppSettings.cs` | Restarting as administrator, and the saved "always start as administrator" setting |
| `ThroughputProbes.cs`, `ThroughputMonitor.cs` | Throughput, temperature and throttling sampling |
| `DeviceWatcher.cs`, `DeviceLog.cs`, `LiveEvents.cs` | Plug / unplug detection, the event log, live updates to the pages |
| `PowerDelivery.cs` | USB-C power: Power Delivery offers and contracts from the USB Connector Manager's trace events (administrator), battery state |
| `Displays.cs` | Monitors, and which dock each is plugged into |
| `HardwareIds.cs`, `Resources/` | Name lookups in `usb.ids` / `pci.ids` |
| `Pages/`, `wwwroot/` | The pages, scripts and styles |
| `tests/TBT5Star.Tests/` | Unit tests (xUnit) |
| `docs/screenshots/` | The pictures in this README |

## Contributing

Bug reports from other docks and enclosures, and pull requests, are welcome: see [CONTRIBUTING.md](CONTRIBUTING.md).
To report a security problem privately, see [SECURITY.md](SECURITY.md).

## Privacy

TBT5Star respects your privacy.

For details, see our [Privacy Statement](PRIVACY.md).
## License

TBT5Star is released under the [MIT License](LICENSE). © 2026 LD

Third-party parts keep their own licenses:

- [`pci.ids`](https://pci-ids.ucw.cz/): the PCI ID Project, used under the 3-clause BSD license.
- [`usb.ids`](http://www.linux-usb.org/usb-ids.html): the Linux USB ID repository, maintained by Stephen J. Gowdy.
- [Bootstrap](https://getbootstrap.com/), [jQuery](https://jquery.com/) and jQuery Validation: MIT license
  (their license files are in `wwwroot/lib`).
- [WebView2](https://www.nuget.org/packages/Microsoft.Web.WebView2): Microsoft's WebView2 SDK license.
- [TraceEvent](https://www.nuget.org/packages/Microsoft.Diagnostics.Tracing.TraceEvent): MIT license.

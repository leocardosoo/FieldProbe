# FieldProbe

[Português](README.md) · **English**

**Communication testing for industrial devices, in a single tool.**
Connect, browse, monitor, write and diagnose PLCs, drives, gateways, OPC UA servers and MQTT brokers, with a traffic log, trends and CSV recording.

![FieldProbe](docs/images/en/01-janela-principal.png)

📖 **[User guide with screenshots](#user-guide)**

| Protocol | Browsing | Read / write | Monitoring | Diagnostics |
|---|---|---|---|---|
| **Modbus TCP** | suggested tree | ✔ all types, 4 byte orders | polling | FC 43 (identification), security |
| **Modbus RTU (serial)** | suggested tree | ✔ | polling | FC 43, CRC/line errors |
| **Modbus RTU over TCP** | suggested tree | ✔ | polling | FC 43 |
| **OPC UA** | ✔ real browse (on demand) | ✔ native type detected | **native subscription** | security policy, anonymous login, ServerStatus, clock |
| **MQTT 3.1.1** | ✔ discovered topics | ✔ publish, JSON fields | **native notification** | TLS, authentication, topics/retained |
| **Siemens S7** (200/300/400/1200/1500) | suggested DBs/M/I/Q | ✔ bits, INT, REAL, S7 STRING | polling | PUT/GET, PDU |
| **EtherNet/IP** (ControlLogix, CompactLogix, Micro800, MicroLogix, SLC, PLC-5, Omron NJ/NX) | ✔ controller and program tags (Logix) | ✔ | polling | ListIdentity (product, firmware, serial) |
| **Mitsubishi MC / SLMP** (Q, L, iQ-R, iQ-F/FX5) | suggested D/M/X/Y/W/B/R/T/C/SM/SD | ✔ bits, Int16/32, Real, String, word bit | polling | CPU model, RUN/STOP (SD203), last error (SD0) |
| **Omron FINS** TCP/UDP (CS1, CJ1/CJ2, CP1L-E/CP1H, NJ/NX) | suggested D/CIO/W/H/A/T/C/E | ✔ bits, INT/DINT, REAL, String | polling | model and version, RUN/MONITOR/PROGRAM, fatal and non-fatal errors |

It also includes:
- **OT network scanner** (Tools → Scanner): scans an IP range and identifies Modbus (FC 43), EtherNet/IP (ListIdentity), Siemens S7 (COTP), OPC UA (HEL/ACK), MQTT (tests anonymous access), DNP3, IEC 104, Omron (FINS/TCP handshake + CPU model), Mitsubishi (MC/SLMP on ports 5000/5001, confirmed by the CPU model; GX Works on 5007) and services such as Telnet, FTP, HTTP, SMB, RDP and VNC. It produces security findings and creates connections with one click.
- **OT security audit report** (Tools → Report): combines the scan and the connection diagnostics into an HTML file with an exposure score, prioritized recommendations, inventory and good practices. For PDF, use Ctrl+P → Save as PDF.
- **Item editing** (double-click or F2): friendly name, type, order, cycle, **scale, offset and unit**. Writing converts the engineering value back to the raw value.
- **Per-item alarms**: high/low limit (on the scaled value) and communication failure. The row turns red, and there is a history tab with acknowledgment, an optional sound and a counter in the status bar.
- **Multi-series trend**: check "Chart" on the items; each series gets a color. Time window (1 min to 1 h), independent scales, pause, alarm lines and PNG export.
- **Type detector (Modbus)**: reads the registers and shows every interpretation (UInt16, Int16, Int32, Float32, Float64, text, in every byte order), flagging the plausible ones.
- **Communication log** with raw hex traffic and decoded frames (MBAP/RTU, MQTT packets, ListIdentity) or each service's trace (OPC UA, S7, CIP). With filtering and export.
- **Test screen (HMI)** (Tools → Test screen, or the HMI button): build free-form screens with lamps, buttons (toggle, pulse, on, off, fixed value, go to screen, back), displays with alarms, setpoint fields, bars, texts and animated symbols (motor, pump, valve, tank, conveyor, stack light), linked to the variables of any connection. It also has pipes with animated flow, a state indicator, a needle gauge, a mini trend, panels and images. It accepts a background image (the machine's synoptic screen), a light or industrial style and full-screen mode (F11) for TV/andon. The editor has undo/redo, multi-select, copy/paste between screens, zoom and lock. In Run mode: alarm banner, faceplate on click, blinking on alarm and elements that appear according to a bit. In Run mode, values update live and buttons write to the device (with optional confirmation). Screens are saved in the `.fpx` project.
- **Packet decoder** (double-click a TX/RX line in the log): explains the packet field by field, with the bytes highlighted. Covers Modbus TCP/RTU (MBAP, functions, exceptions, CRC), Siemens S7 (TPKT, COTP, S7comm: Setup, Read/Write Var, SZL), EtherNet/IP (encapsulation, CPF, CIP, Unconnected Send, ListIdentity), MQTT 3.1.1, Mitsubishi MC 3E and Omron FINS (FINS/TCP, FINS header, memory area, CPU status and end codes).
- **Data Access View** with value, quality, timestamp, latency, cycle, counters and last error.
- **Trend chart** of the selected item.
- **CSV recording** of every reading (Ctrl+R), using `;` so it opens directly in Excel with European locales.
- **`.fpx` projects**. Passwords are encrypted with Windows DPAPI.
- **Confirmation before writing**, as process protection.
- **Automatic reconnection** in every protocol.
- **Portuguese and English** (View → Language), switched instantly; on first run it follows the Windows language.
- **Industrial dark theme** (default) or high-contrast light theme (View → Dark theme, Ctrl+Shift+T).
- Shortcuts: Ctrl+N (new connection), F9/F10 (connect/disconnect), F5 (refresh), Ctrl+S, Ctrl+O, Del, Ctrl+Enter (write).

---

## User guide

The images below were taken with the sample project `samples/demo-simuladores.fpx` and the 7 simulators from the `tools/` folder running. You can reproduce everything without any hardware.

### 1. The main window

![Main window](docs/images/en/01-janela-principal.png)

| Area | What it is |
|---|---|
| **Project** (left) | The project's connections, with each one's state (Connected, Reconnecting, Failed) and the device's variable tree. Double-click a variable to monitor it. |
| **Address** (top) | To monitor any address typed by hand: choose the type, the byte order (Modbus), the length (strings) and the cycle, then click **Monitor**. The help line below shows the formats accepted by the selected connection's protocol. |
| **Data Access View** | The monitored variables: value with unit, quality (Good/Uncertain/Bad), alarm, timestamp and last error. Right-click the header to choose columns (latency, reads, errors, type, scale...). |
| **Trend / Alarms / Write** | Chart of the selected item, alarm history and value writing. |
| **Communication log** | All traffic (TX/RX in hex and decoded), state changes and errors. With a filter, "Errors and warnings only" and export. |
| **Status bar** | Active alarms, recording in progress and how many connections are active. |

**Quick start:** start the simulators (`python tools/modbus_sim.py`, etc.), open `samples/demo-simuladores.fpx` with **File → Open project** and click **Connect all**.

### 2. Creating a connection

![New connection](docs/images/en/02-nova-conexao.png)

1. Click **New connection** (Ctrl+N).
2. Choose the **Protocol**. The form adapts to it: IP and port, COM port (Modbus RTU), endpoint URL (OPC UA), rack/slot (S7), Path (EtherNet/IP), CPU series (Mitsubishi), transport and nodes (Omron).
3. Use **Test network (ping + port)** to check that the device answers before saving. The test tells whether the port is open, closed (the device answered, but nothing listens on it) or not responding (firewall, route or wrong IP).
4. Click **Save** and then **Connect** (F9).

### 3. Adding variables

There are three ways:

- **From the tree:** expand the connection and double-click a variable. In OPC UA, MQTT and EtherNet/IP (ControlLogix/CompactLogix) the tree comes from the device itself.
- **From the Address field:** type the address (e.g. `HR:100`, `DB1.DBD4`, `D100`, `ns=2;s=Linha1.Temperatura`), choose the type and click **Monitor**.
- **With the "+" button on a tree folder:** creates a variable with name, type and byte order, saved in the project (useful for PLCs that do not report variable names, such as S7, Modbus, Mitsubishi and Omron).

Don't know which DBs or registers exist? Use **Connection → Find addresses**. The search reads in batches, writes nothing, and the tree then shows only what exists:

![Find addresses](docs/images/en/11-procurar-enderecos.png)

### 4. Item scaling, unit and alarms

![Edit item](docs/images/en/04-editar-item.png)

Double-click a row in the Data Access View (or press F2):

- **Identification:** friendly name (e.g. "Tank level" instead of `IR:1`).
- **Reading:** type, byte order, length and cycle. The **Detect type** button helps when the value looks wrong.
- **Scale and unit:** displayed value = raw value × scale + offset. E.g. register 724 with scale 0.1 → 72.4 °C. When writing, the value you type is converted back to raw.
- **Alarms:** high and low limits (on the scaled value) and an alarm for communication loss or device fault (e.g. CPU in STOP).

### 5. Trend and alarms

![Alarms](docs/images/en/05-alarmes.png)

- The **Trend** tab shows the selected item's chart, with time window, pause and the alarm limit lines.
- An item in alarm turns red in the Data Access View, and the status bar shows how many alarms are active.
- The **Alarms** tab keeps the history: new events stay red until acknowledged (**Acknowledge all**), and the return to normal shows in green.

### 6. Writing values

![Write](docs/images/en/06-escrita.png)

Select the item, open the **Write** tab, type the new value and click **Write** (Ctrl+Enter). With **Confirm before writing** on (default), FieldProbe shows the value, address and connection before sending. Bool accepts 1/0, true/false, on/off and yes/no; numbers accept a decimal comma or point.

### 7. Communication log and packet decoder

![Packet decoder](docs/images/en/07-decodificador.png)

Double-click a TX or RX line in the log. The decoder explains the packet field by field: click a field to highlight its bytes, or a byte to find its field. It works with Modbus TCP/RTU, Siemens S7, EtherNet/IP, MQTT, Mitsubishi MC 3E and Omron FINS. **Copy explanation** produces text ready to send to the vendor's support.

### 8. Device diagnostics

![Diagnostics](docs/images/en/08-diagnostico.png)

Select an open connection and click **Diagnostics**. The result depends on the protocol: identification (model, firmware, serial number), CPU state (RUN/STOP), S7 diagnostic buffer, last error, OPC UA security policy, session, communication statistics and security alerts. **Copy report** puts everything on the clipboard.

### 9. Type detector (Modbus)

![Detect type](docs/images/en/10-detectar-tipo.png)

With a Modbus connection open, type the register in the **Address** field (e.g. `IR:1`) and click **Detect type**. FieldProbe reads the registers and shows every possible interpretation (UInt16, Int16, Int32, Float32, Float64, text, in every byte order), flagging with ✔ the ones that give a plausible value. Compare with the expected value (machine panel, HMI, manual) and click **Use selected**.

### 10. OT network scanner and audit report

![OT network scanner](docs/images/en/09-scanner.png)

In **Scanner**, enter the IP range (e.g. `192.168.1.0/24`, `192.168.1.10-50`) and click **Start scan**. For each device found you get the protocols, the identification (model and firmware read from the device itself) and the security findings with recommendations. **Create connection** adds the device to the project with the right protocol.

> Only use on networks you are authorized to analyze. In production, prefer low parallelism.

Then **Audit** generates an HTML report with an exposure score, prioritized recommendations, asset inventory, the connection diagnostics and good practices. For PDF, open it in the browser and use Ctrl+P → Save as PDF.

### 11. Test screen (HMI)

![HMI editor](docs/images/en/12-ihm-editor.png)

Click **HMI** to build screens linked to the variables of any connection:

1. Click an element in the toolbox on the left (lamp, button, display, setpoint, bar, motor, pump, valve, tank, conveyor, stack light, pipe, states, gauge, trend, panel, image) to add it.
2. Drag to position it; the blue corner resizes it. Ctrl+Z undoes, Ctrl+C/V copies between screens, Ctrl+D duplicates.
3. In the panel on the right, choose the **Connection** and **Address** (or link to a Data Access View item, which brings its scaling, unit and alarm), the colors, the format and the limits.
4. In **Style**, choose Light, Industrial or High performance (ISA-101). You can use a background image (the machine's synoptic screen).

Click **Run** to operate:

![HMI running](docs/images/en/13-ihm-executando.png)

In Run mode values update live, symbols animate, alarms blink, the alarm banner shows what is active and buttons write to the device (with confirmation if **Confirm writes** is checked). Clicking an element with a faceplate opens the variable's details. **Full screen** (F11) is meant for a TV or andon. Screens are saved with the `.fpx` project.

### 12. Recording, projects and export

- **Record CSV** (Ctrl+R) records every reading of the monitored items until you click **Stop recording**. The file uses `;`, so it opens directly in Excel with European locales.
- **Monitoring → Export current values** saves one row per item, with value, quality and alarm.
- **File → Save project** (Ctrl+S) stores connections, items, scaling, alarms and HMI screens in an `.fpx` file. Passwords are encrypted with Windows DPAPI. The `.fpx` file opens with a double-click (association made by the installer).

### 13. Theme and language

![Light theme](docs/images/en/14-tema-claro.png)

- **View → Dark theme** (or Ctrl+Shift+T, or the ☼ button) switches between the industrial dark theme and the high-contrast light theme, which works better in sunlight.
- **View → Language** switches between Portuguese and English instantly, including the drivers' messages. On first run, FieldProbe follows the Windows language (or the one chosen in the installer).

### 14. Shortcuts

| Shortcut | Action |
|---|---|
| Ctrl+N | New connection |
| F9 / F10 | Connect / Disconnect |
| F5 | Refresh the tree |
| F2 | Edit the selected item |
| Del | Remove the selected item |
| Ctrl+Enter | Write the value |
| Ctrl+R | Record CSV / stop recording |
| Ctrl+S / Ctrl+O | Save / open project |
| Ctrl+Shift+T | Toggle dark/light theme |
| F11 (in the HMI) | Full screen |

---

## Build and run

**Requirements:** Windows 10/11 and Visual Studio 2022 17.8+ (".NET desktop development" workload), or the .NET 8 SDK.

1. Open `FieldProbe.sln` and press **F5**. Visual Studio restores the NuGet packages automatically.
   From the command line: `dotnet run --project src/FieldProbe.App`
2. To test without hardware, start one of the simulators in the `tools/` folder and create the matching connection.
3. Automated tests: `dotnet test` at the repository root.

## Simulators (`tools/` folder)

| Simulator | Command | Connection in FieldProbe |
|---|---|---|
| Modbus TCP | `python tools/modbus_sim.py` (no dependencies) | Modbus TCP · 127.0.0.1:502 |
| MQTT (broker + devices) | `python tools/mqtt_sim.py` (no dependencies) | MQTT · 127.0.0.1:1883 |
| OPC UA | `pip install asyncua`, then `python tools/opcua_sim.py` | OPC UA · `opc.tcp://127.0.0.1:4840/fieldprobe/` |
| Siemens S7 (CPU 1214C) | `python tools/s7_sim.py` (no dependencies) | Siemens S7 · 127.0.0.1:102 · rack 0 / slot 1 |
| Siemens S7 · assembly line (DB1 to DB20, ~200 variables) | `python tools/s7_linha_sim.py` (needs `s7_sim.py` in the same folder) | Siemens S7 · 127.0.0.1:102 · rack 0 / slot 1 |
| EtherNet/IP (CompactLogix) | `python tools/eip_sim.py` (no dependencies) | EtherNet/IP · 127.0.0.1 · ControlLogix · Path 1,0 |
| Mitsubishi (binary MC 3E) | `python tools/mc_sim.py` (no dependencies; `--serie iqf` for octal X/Y) | Mitsubishi MC (SLMP) · 127.0.0.1:5000 |
| Omron (FINS TCP and UDP) | `python tools/fins_sim.py` (no dependencies) | Omron FINS · 127.0.0.1:9600 · TCP or UDP |
| Ready-made project | open `samples/demo-simuladores.fpx` and click **Connect all** | all 7 simulators, one variable each (start the simulators you want to use) |
| Quick CLI | `python tools/fieldprobe_cli.py modbus 127.0.0.1 r HR:0` | (terminal) |

The simulators print their messages in English when the system language is not Portuguese; set `FIELDPROBE_LANG=en` or `FIELDPROBE_LANG=pt` to force one.

For Siemens S7 without a PLC, use PLCSIM Advanced or a bench S7-1200. For EtherNet/IP, use a CompactLogix or Studio 5000 Logix Emulate.

`modbus_sim.py` simulates faults: `--delay 300` (latency), `--drop 20` (20% timeouts) and `--unit 5` (tests a wrong Unit ID).
With `--mapa-real`, `modbus_sim.py` only has a few ranges (HR:0-19, HR:100-149, IR:0-9, CO:0-15, DI:0-7), like a real device: good for testing **Find addresses**.
`mqtt_sim.py` accepts `--user/--password` to test authentication.
`s7_sim.py` accepts the `stop`, `run` and `erro` commands in the terminal (CPU mode and diagnostic buffer).
To test **Find DBs**: `python tools/s7_sim.py --dbs 1,10,100,999 --otimizado 10` (DB10 exists but is optimized).
`mc_sim.py` simulates a machine (counter in D0, Float32 temperature in D10, motor M0/Y0) and accepts `stop`, `run` and `erro` in the terminal.
`fins_sim.py` simulates a CJ2M (counter in D0, REAL temperature in D10, motor at W0.00/100.00) and accepts `program`, `monitor`, `run` and `erro` in the terminal.
`eip_sim.py` returns real CIP errors to test their explanation: tag `Inexistente`, `Valores[50]` or a wrong Path.

### Mitsubishi: configuring the CPU

MC Protocol needs a port opened on the CPU. In GX Works, in the CPU (or Ethernet module) Ethernet settings, add an **MC Protocol** connection (on iQ-F: **SLMP**), **TCP** protocol, on a free port (e.g. 5000), and leave the communication data code as **Binary**. To write with the CPU in RUN, enable writing in RUN on the same screen. Write the parameters and restart the CPU. In the FieldProbe connection, use the same IP and port and choose the series (Q/L, iQ-R or iQ-F).

### Omron: configuring the CPU

FINS is enabled by default on the Ethernet port of Omron CPUs (port 9600). For FINS/TCP, check in the Ethernet port settings (CX-Programmer → Unit Setup) that FINS/TCP is enabled and that no IP protection blocks the PC. Some CP1L-E/CP1H only accept FINS/UDP: in that case, choose the UDP transport in the connection (the PLC node is, by default, the last number of its IP). On NJ/NX, use variables with an AT address in memory (e.g. D) to read them over FINS.

## Address formats

| Protocol | Examples |
|---|---|
| Modbus | `HR:0`, `IR:10`, `CO:3`, `DI:7` (0-based) or `40001`, `30011` (1-based). For Float32 choose the type, and if the value looks wrong, change the order (ABCD/CDAB...). |
| OPC UA | `ns=2;s=Linha1.Temperatura`, `ns=3;i=1001` (or browse and double-click) |
| MQTT | `fabrica/linha1/temperatura`, JSON field `fabrica/linha2/dados\|motor.rpm`, wildcard monitoring `fabrica/+/status` |
| Siemens S7 | `DB1.DBW0` (INT), `DB1.DBD4` (REAL), `DB1.DBX0.0`, `MW10`, `M0.1`, `I0.0`, `QW2` |
| EtherNet/IP | `MyTag`, `Program:MainProgram.Counter`, `Array[3]`, `UDT.Member`; SLC/MicroLogix: `N7:0`, `F8:1` |
| Omron | `D100` (INT), `D200` + Float32 (uses D200 and D201), `D100.05` (bit), `0.00` / `100.00` (CIO), `CIO100`, `W10.03`, `H5`, `A100`, `T0`, `C0`, `E0_100` |
| Mitsubishi | `D100` (Int16), `D200` + Float32 (uses D200 and D201), `M10`, `X1F`, `Y20`, `W1A`, `R0`, `TN0`, `CN0`, `SM400`, `SD203`, `D100.5` (word bit). X/Y/W/B in hexadecimal; on iQ-F, X/Y in octal. |

**`Auto` type:** in OPC UA it uses the node's native type; in MQTT it detects number, boolean or text; in S7 it infers from the size (X→Bool, B→Byte, W→INT, D→REAL); in EtherNet/IP it infers from the tag size; in Mitsubishi and Omron it uses Bool for bits and Int16 for words.

## Architecture

```
FieldProbe.sln
├── src/FieldProbe.Core                 contracts and shared logic (no UI)
│   ├── IProtocolDriver / DriverBase    read, write, browse, subscription, reconnection, statistics
│   ├── DriverInfo / DriverRegistry     protocol metadata → connection form generated automatically
│   └── Codec/ValueCodec                type conversion, big-endian, registers and byte order
├── src/FieldProbe.Drivers.Modbus       TCP, serial RTU, RTU over TCP (own implementation) + FC 43
├── src/FieldProbe.Drivers.OpcUa        Workstation.UaClient (MIT): browse, subscriptions, security diagnostics
├── src/FieldProbe.Drivers.Mqtt         own MQTT 3.1.1 (TLS, QoS 0/1, topic discovery, JSON)
├── src/FieldProbe.Drivers.Siemens      S7netplus (MIT)
├── src/FieldProbe.Drivers.EtherNetIP   libplctag (MPL-2.0) + own ListIdentity + Logix tag listing
├── src/FieldProbe.Drivers.Mitsubishi   MC Protocol / SLMP binary 3E frame (own implementation)
├── src/FieldProbe.Drivers.Omron        FINS over TCP and UDP (own implementation)
├── src/FieldProbe.App                  WPF (MVVM without frameworks), own theme, trend, CSV recording
├── tests/FieldProbe.Tests              xUnit tests (codec, addresses, languages, translation consistency)
├── samples/                            sample project with the 7 simulators
├── tools/                              Modbus/MQTT/OPC UA/S7/EtherNet/IP/Mitsubishi/Omron simulators and CLI in Python
├── build/                              publish.ps1 (self-contained) and installer.iss (Inno Setup)
```

### Adding a protocol

1. Create `src/FieldProbe.Drivers.Xxx` (net8.0) referencing `FieldProbe.Core`.
2. Inherit from `DriverBase` and implement `OpenAsync`, `CloseAsync`, `BrowseAsync`, `ReadCoreAsync` and `WriteCoreAsync`. If the protocol has native notifications, also override `Subscribe`. For diagnostics, implement `IDiagnosticsProvider`.
3. Expose a `DriverInfo` with the options (`DriverOption`). The connection dialog is generated from them.
4. Register it in `App.xaml.cs → RegisterDrivers()` and add the reference in `FieldProbe.App.csproj`.
5. User-facing texts go in the driver project's `Strings.resx` (Portuguese) and `Strings.en.resx` (English), read with `R.T("Key")` / `R.F("Key", args)` (copy `R.cs` from another driver). `dotnet test` checks that both files have the same keys and the same `{0}` placeholders.

## Distribution

```powershell
.\build\publish.ps1 -Version 1.0.0          # creates artifacts\publish (no .NET needed on the customer's machine)
iscc build\installer.iss /DAppVersion=1.0.0 # creates artifacts\installer\FieldProbe-Setup-1.0.0.exe
```

The installer offers Portuguese and English; the language chosen there becomes the app's initial language.
